using System.Drawing.Drawing2D;
using Microsoft.Win32;

namespace Dokodemo;

/// <summary>タスクトレイに常駐し、各部品をつなぐ。</summary>
internal sealed class TrayApp : ApplicationContext
{
    readonly HostWindow _host = new();
    readonly NotifyIcon _tray = new();
    readonly CursorHider _hider = new();
    readonly ToolStripMenuItem _statusItem = new() { Enabled = false };
    readonly Thread _watchdog;
    readonly Thread _pump;
    readonly HookGuard _hookGuard = new();
    readonly ManualResetEventSlim _stopping = new();
    readonly NoticeThrottle _notices = new();
    readonly PeerLink _link;
    readonly ClipboardSync _clip;
    readonly Switcher _switcher;
    readonly InputHooks _hooks;
    AppSettings _settings;
    SettingsForm? _settingsForm;

    public TrayApp()
    {
        bool firstRun = !AppSettings.Exists;
        _settings = AppSettings.Load();
        ClipboardSync.CleanupOldReceived();
        try
        {
            Autostart.Repair();
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            // 直せなくても動作には関係しない
        }

        _link = new PeerLink(_settings);
        _clip = new ClipboardSync(_host, _link, () => _settings, Notify);
        _switcher = new Switcher(_link, _clip, _host, _hider, EdgeGeometry.FromScreens(_settings));
        _switcher.CanControl = _settings.PeerAddress.Length > 0;
        _hooks = new InputHooks(_switcher.OnMouse, _switcher.OnKey);

        _host.ClipboardUpdated += _clip.OnClipboardUpdate;
        _link.DataHandler = _clip.ReceiveAsync;
        _link.MessageReceived += _switcher.OnMessage;
        _link.Connected += () =>
        {
            _switcher.OnConnected();
            UpdateStatusAsync();
        };
        _link.Disconnected += () =>
        {
            _switcher.OnDisconnected();
            UpdateStatusAsync();
        };
        _link.Log += message =>
        {
            DiagLog.Write(message);
            Notify(message);
        };
        _switcher.ModeChanged += UpdateStatusAsync;
        _switcher.PeerStateChanged += UpdateStatusAsync;
        _switcher.Notice += Notify;
        _host.DisplayStateChanged += _switcher.SetDisplayOn;
        _host.SessionLockChanged += locked =>
        {
            _switcher.SetLocked(locked);
            if (!locked)
                _hooks.Refresh(); // ロック中にフックが外されていても、戻ったらすぐ使えるように
        };
        _host.SuspendChanged += suspending =>
        {
            _switcher.SetSuspending(suspending);
            if (!suspending)
                _hooks.Refresh();
        };
        SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
        _watchdog = new Thread(WatchdogLoop) { IsBackground = true, Name = "Watchdog", Priority = ThreadPriority.AboveNormal };
        _pump = new Thread(PumpLoop) { IsBackground = true, Name = "Pump", Priority = ThreadPriority.AboveNormal };

        var menu = new ContextMenuStrip();
        menu.Items.Add(_statusItem);
        menu.Items.Add(new ToolStripMenuItem($"戻れなくなったら: {ReclaimHotkey.Text}") { Enabled = false });
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("設定...", null, (_, _) => ShowSettings());
        menu.Items.Add("動作の記録 (ログ) のフォルダーを開く", null, (_, _) => OpenLogFolder());
        if (!IsElevated)
            menu.Items.Add("管理者として実行し直す (タスク マネージャーなども操作できるようにする)", null, (_, _) => RestartElevated());
        menu.Items.Add("終了", null, (_, _) => ExitThread());
        _tray.ContextMenuStrip = menu;
        _tray.DoubleClick += (_, _) => ShowSettings();
        _tray.Visible = true;

        _hooks.Start();
        _link.Start();
        _watchdog.Start();
        _pump.Start();
        UpdateStatus();

        if (firstRun)
            _host.BeginInvoke(ShowSettings);
    }

    /// <summary>
    /// 見張り。UI スレッドとは別の専用スレッドで回すので、UI が固まっていても (クリップボードの読み取りで
    /// 待たされているなど) 通信の途切れや相手の状態の変化でカーソルを戻せる。
    /// </summary>
    void WatchdogLoop()
    {
        while (!_stopping.Wait(200))
        {
            try
            {
                _switcher.Tick(_link.SilenceMs);

                // 入力がフックを通らずに届いていたら、Windows にフックを外されている。付け直す。
                // 操作中は、キーボードのフックだけが外れて強制復帰キーが効かなくなるのを防ぐため、定期的にも付け直す。
                // 付け直しても入力がフックを通らないときは、キーボードが相手に届かないので手元に戻す (HookGuard)
                bool missed = _hooks.MissedInput();
                bool controlling = _switcher.Mode == Mode.Controlling;
                switch (_hookGuard.Next(Environment.TickCount64, missed, controlling))
                {
                    case HookAction.Refresh:
                        if (missed)
                            DiagLog.WriteThrottled("missed", $"入力がフックを通らなかったので付け直す ({(controlling ? "操作中" : "操作中でない")}、{Native.ForegroundDescription()})", 5000);
                        _hooks.Refresh();
                        break;
                    case HookAction.Reclaim:
                        _switcher.ReclaimInputLost();
                        _hooks.Refresh();
                        break;
                }
            }
            catch (Exception ex)
            {
                // 見張りは止めない
                DiagLog.WriteThrottled("watchdog", $"見張りで例外: {ex.GetType().Name} {ex.Message}");
            }
        }
    }

    /// <summary>
    /// 速い見張り。操作中は短い間隔で回し、まとめて送るマウスの動きの残りを送り、
    /// 入力フックを使わずに強制復帰キーを見つける。操作中でなければゆっくり回る。
    /// </summary>
    void PumpLoop()
    {
        while (!_stopping.Wait(_switcher.Mode == Mode.Controlling ? 4 : 100))
        {
            try
            {
                _switcher.Pump();
            }
            catch (Exception ex)
            {
                DiagLog.WriteThrottled("pump", $"速い見張りで例外: {ex.GetType().Name} {ex.Message}");
            }
        }
    }

    static void OpenLogFolder()
    {
        try
        {
            Directory.CreateDirectory(DiagLog.Folder);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{DiagLog.Folder}\"") { UseShellExecute = true });
        }
        catch (Exception)
        {
        }
    }

    string StatusText()
    {
        if (!_link.IsConnected)
            return _settings.PeerAddress.Length > 0
                ? $"{_settings.PeerAddress} に接続しようとしています..."
                : $"操作される側として、相手PCからの接続を待っています (ポート {_settings.Port})";
        var where = _switcher.Mode switch
        {
            Mode.Controlling => " - 相手PCを操作中",
            Mode.Controlled => " - 相手PCから操作中",
            _ => PcStates.Describe(_switcher.PeerState) is { } peer ? $" (相手PCは{peer})" : "",
        };
        return $"{_link.PeerAddress} と接続中{where}";
    }

    void UpdateStatusAsync() => _host.BeginInvoke(UpdateStatus);

    void UpdateStatus()
    {
        var text = StatusText();
        _statusItem.Text = text;
        var tip = "Dokodemo - " + text;
        _tray.Text = tip.Length > 127 ? tip[..127] : tip;
        _tray.Icon = _link.IsConnected ? TrayIcons.Connected : TrayIcons.Disconnected;
    }

    static bool IsElevated
    {
        get
        {
            using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
            return new System.Security.Principal.WindowsPrincipal(identity).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
        }
    }

    /// <summary>
    /// 管理者として起動し直す。管理者として動いている画面 (タスク マネージャーなど) は、
    /// Windows の仕組み上、管理者として動いているアプリからしか操作できないため。
    /// </summary>
    void RestartElevated()
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!, Program.RestartedArg)
            {
                UseShellExecute = true,
                Verb = "runas",
            });
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return; // UAC の確認で「いいえ」が選ばれた
        }
        ExitThread();
    }

    void Notify(string message) => _host.BeginInvoke(() =>
    {
        if (_notices.ShouldShow(message, Environment.TickCount64))
            _tray.ShowBalloonTip(4000, "Dokodemo", message, ToolTipIcon.Info);
    });

    void OnDisplayChanged(object? sender, EventArgs e)
    {
        _switcher.Geometry = EdgeGeometry.FromScreens(_settings);
        _switcher.OnLocalLayoutChanged();
    }

    void ShowSettings()
    {
        if (_settingsForm != null)
        {
            _settingsForm.Activate();
            return;
        }
        using var form = new SettingsForm(_settings, StatusText());
        _settingsForm = form;
        try
        {
            if (form.ShowDialog() != DialogResult.OK)
                return;
            var old = _settings;
            _settings = form.Result;
            _settings.Save();
            _switcher.Geometry = EdgeGeometry.FromScreens(_settings);
            _switcher.CanControl = _settings.PeerAddress.Length > 0;
            if (_settings.NetworkDiffers(old))
                _link.Restart(_settings);
            UpdateStatus();
        }
        finally
        {
            _settingsForm = null;
        }
    }

    protected override void ExitThreadCore()
    {
        SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
        _stopping.Set();
        _watchdog.Join(1000);
        _pump.Join(1000);
        _hooks.Dispose();
        _link.Dispose();
        _tray.Visible = false;
        _tray.Dispose();
        _hider.Dispose();
        _host.Dispose();
        DiagLog.Write("終了");
        DiagLog.Flush();
        base.ExitThreadCore();
    }

    /// <summary>
    /// 画面に出さないウィンドウ。UI スレッドへの受け渡しと、クリップボード・画面の点灯・ロック・スリープの監視に使う。
    /// </summary>
    internal sealed class HostWindow : Form
    {
        readonly nint _displayNotification;

        public event Action? ClipboardUpdated;
        /// <summary>画面が点いた (true)・消えた (false)。</summary>
        public event Action<bool>? DisplayStateChanged;
        /// <summary>ロックされた (true)・ロックが解除された (false)。</summary>
        public event Action<bool>? SessionLockChanged;
        /// <summary>スリープに入る (true)・スリープから戻った (false)。</summary>
        public event Action<bool>? SuspendChanged;

        public HostWindow()
        {
            ShowInTaskbar = false;
            // Show() はせず、ハンドルだけ作る
            Native.AddClipboardFormatListener(Handle);
            _displayNotification = Native.RegisterDisplayStateNotification(Handle);
            Native.RegisterSessionNotification(Handle);
        }

        protected override void WndProc(ref Message m)
        {
            switch (m.Msg)
            {
                case Native.WM_CLIPBOARDUPDATE:
                    ClipboardUpdated?.Invoke();
                    break;
                case Native.WM_WTSSESSION_CHANGE:
                    if ((int)m.WParam == Native.WTS_SESSION_LOCK)
                        SessionLockChanged?.Invoke(true);
                    else if ((int)m.WParam == Native.WTS_SESSION_UNLOCK)
                        SessionLockChanged?.Invoke(false);
                    break;
                case Native.WM_POWERBROADCAST:
                    OnPowerBroadcast((int)m.WParam, m.LParam);
                    break;
            }
            base.WndProc(ref m);
        }

        void OnPowerBroadcast(int ev, nint data)
        {
            switch (ev)
            {
                case Native.PBT_APMSUSPEND:
                    SuspendChanged?.Invoke(true);
                    break;
                case Native.PBT_APMRESUMESUSPEND or Native.PBT_APMRESUMEAUTOMATIC:
                    SuspendChanged?.Invoke(false);
                    break;
                case Native.PBT_POWERSETTINGCHANGE when data != 0:
                    // POWERBROADCAST_SETTING: GUID (16 バイト)、データ長 (4 バイト)、データ
                    var guid = System.Runtime.InteropServices.Marshal.PtrToStructure<Guid>(data);
                    if (guid == Native.GUID_CONSOLE_DISPLAY_STATE)
                        DisplayStateChanged?.Invoke(System.Runtime.InteropServices.Marshal.ReadInt32(data, 20) != 0); // 0=オフ、1=オン、2=減光
                    break;
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (IsHandleCreated)
            {
                Native.RemoveClipboardFormatListener(Handle);
                Native.WTSUnRegisterSessionNotification(Handle);
            }
            if (_displayNotification != 0)
                Native.UnregisterPowerSettingNotification(_displayNotification);
            base.Dispose(disposing);
        }
    }
}

/// <summary>トレイと設定画面のアイコン (2枚の画面を矢印でつないだ絵) をコードで描く。</summary>
internal static class TrayIcons
{
    public static readonly Icon Connected = Draw(Color.FromArgb(37, 99, 235));
    public static readonly Icon Disconnected = Draw(Color.FromArgb(140, 145, 155));

    static Icon Draw(Color color)
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var pen = new Pen(color, 2.5f);
            using var fill = new SolidBrush(Color.FromArgb(60, color));
            g.FillRectangle(fill, 2, 7, 12, 10);
            g.DrawRectangle(pen, 2, 7, 12, 10);
            g.FillRectangle(fill, 18, 7, 12, 10);
            g.DrawRectangle(pen, 18, 7, 12, 10);
            g.DrawLine(pen, 8, 21, 8, 25);
            g.DrawLine(pen, 24, 21, 24, 25);
            g.DrawLine(pen, 5, 26, 11, 26);
            g.DrawLine(pen, 21, 26, 27, 26);
            using var arrow = new Pen(color, 2.5f) { EndCap = LineCap.ArrowAnchor };
            g.DrawLine(arrow, 10, 12, 22, 12);
        }
        var handle = bmp.GetHicon();
        var icon = (Icon)Icon.FromHandle(handle).Clone();
        Native.DestroyIcon(handle);
        return icon;
    }
}
