using System.Net.NetworkInformation;
using System.Net.Sockets;
using Microsoft.Win32;

namespace Dokodemo;

internal sealed class SettingsForm : Form
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string RunValue = "Dokodemo";

    readonly TextBox _peer = new() { Width = 220, PlaceholderText = "例: 192.168.1.20" };
    readonly NumericUpDown _port = new() { Minimum = 1024, Maximum = 65535, Width = 90 };
    readonly TextBox _password = new() { Width = 220, UseSystemPasswordChar = true, PlaceholderText = "両方のPCで同じものを入力" };
    readonly ComboBox _side = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 120 };
    readonly CheckBox _text = new() { Text = "テキスト", AutoSize = true };
    readonly CheckBox _image = new() { Text = "画像 (スクショ)", AutoSize = true };
    readonly CheckBox _files = new() { Text = "ファイル", AutoSize = true };
    readonly NumericUpDown _maxMb = new() { Minimum = 1, Maximum = 100_000, Width = 90 };
    readonly CheckBox _autostart = new() { Text = "Windows の起動時に自動で起動する", AutoSize = true };
    readonly EdgeEditor _editor = new() { Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top, Height = 230 };

    static readonly (EdgeSide side, string label)[] Sides =
    [
        (EdgeSide.Left, "左"),
        (EdgeSide.Right, "右"),
        (EdgeSide.Top, "上"),
        (EdgeSide.Bottom, "下"),
    ];

    public AppSettings Result { get; }

    public SettingsForm(AppSettings current, string status)
    {
        Result = current.Clone();
        Text = "Dokodemo の設定";
        Icon = TrayIcons.Connected;
        Font = new Font("Yu Gothic UI", 9.5f);
        // 大きさは 100% (96dpi) のときの値で書き、画面の拡大率 (125%、150% など) に合わせて拡大させる
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(480, 400);
        Size = new Size(640, 860);
        MaximizeBox = false;

        foreach (var (_, label) in Sides)
            _side.Items.Add(label);

        _peer.Text = current.PeerAddress;
        _port.Value = current.Port;
        _password.Text = current.Password;
        _side.SelectedIndex = Array.FindIndex(Sides, s => s.side == current.Side);
        _text.Checked = current.SyncText;
        _image.Checked = current.SyncImage;
        _files.Checked = current.SyncFiles;
        _maxMb.Value = Math.Clamp(current.MaxFileTransferMB, 1, 100_000);
        _autostart.Checked = IsAutostartEnabled();
        _editor.Side = current.Side;
        _editor.SetRange(current.RangeStart, current.RangeEnd);
        _side.SelectedIndexChanged += (_, _) => _editor.Side = Sides[_side.SelectedIndex].side;

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            Padding = new Padding(14),
            // 画面が小さくて収まらないときはスクロールできるようにする
            AutoScroll = true,
        };
        _root = root;
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.SizeChanged += (_, _) => UpdateWrapping();
        // どの欄も中身の高さどおりに並べ、窓に入りきらなければスクロールで見せる
        for (int i = 0; i < 4; i++)
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        root.Controls.Add(Group("接続", ConnectionGrid(status)));
        root.Controls.Add(Group("クリップボード共有", ClipboardGrid()));

        root.Controls.Add(Group("画面の端", EdgePanel()));

        var reclaimNote = Hint($"操作が戻らなくなったときは、どちらのPCのキーボードでも {ReclaimHotkey.Text} を押すと操作している側のPCに戻ります。");
        reclaimNote.Margin = new Padding(3, 6, 3, 6);
        root.Controls.Add(reclaimNote);

        var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, AutoSize = true, MinimumSize = new Size(90, 0) };
        var cancel = new Button { Text = "キャンセル", DialogResult = DialogResult.Cancel, AutoSize = true, MinimumSize = new Size(90, 0) };
        // ボタンはスクロールしても隠れないよう、窓の下に固定する
        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(10, 6, 10, 10) };
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(ok);
        buttons.Controls.Add(_autostart);
        _autostart.Margin = new Padding(3, 8, 20, 3);

        AcceptButton = ok;
        CancelButton = cancel;
        Controls.Add(root);
        Controls.Add(buttons);
        root.BringToFront();
        ok.Click += (_, _) => Commit();
    }

    static GroupBox Group(string title, Control content)
    {
        var box = new GroupBox { Text = title, Dock = DockStyle.Fill, AutoSize = true, Padding = new Padding(10, 6, 10, 8) };
        content.Dock = DockStyle.Fill;
        box.Controls.Add(content);
        return box;
    }

    Control ConnectionGrid(string status)
    {
        var grid = NewGrid();
        AddRow(grid, "相手PCのIPアドレス", _peer, Hint("入れたPCが操作する側になります。空欄なら操作される側専用"));
        AddRow(grid, "ポート", _port, Hint("両方のPCで同じ番号にします"));
        AddRow(grid, "パスワード", _password, Hint("空欄でも可"));
        AddRow(grid, "このPCのIP", new Label { AutoSize = true, Text = LocalAddresses(), Margin = new Padding(3, 6, 3, 3) }, null);
        AddRow(grid, "状態", new Label { AutoSize = true, Text = status, Margin = new Padding(3, 6, 3, 3) }, null);
        return grid;
    }

    Control ClipboardGrid()
    {
        var grid = NewGrid();
        var kinds = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
        kinds.Controls.AddRange([_text, _image, _files]);
        AddRow(grid, "共有するもの", kinds, null);
        AddRow(grid, "ファイルの上限", _maxMb, Hint("MB (これより大きいコピーは送りません)"));
        var note = Hint("マウスが相手PCへ移った瞬間に、このPCでコピーした内容が送られます。スクショ (Win+Shift+S / PrtSc) を撮ってマウスを持っていけば、そのまま貼り付けできます。");
        grid.Controls.Add(note);
        grid.SetColumnSpan(note, 2);
        return grid;
    }

    Control EdgePanel()
    {
        var panel = new TableLayoutPanel { ColumnCount = 1, RowCount = 3, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < 3; i++)
            panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var sideRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        sideRow.Controls.Add(new Label { Text = "相手PCはこのPCの", AutoSize = true, Margin = new Padding(3, 7, 3, 3) });
        sideRow.Controls.Add(_side);
        sideRow.Controls.Add(new Label { Text = "にある", AutoSize = true, Margin = new Padding(3, 7, 3, 3) });
        panel.Controls.Add(sideRow);

        var hint = Hint("青い部分だけ相手PCへ抜けられます。両端の丸をドラッグして範囲を調整し、範囲の中をつかむと位置ごと動かせます。灰色の部分 (角のあたり) ではカーソルが止まります。相手PCでは反対側の辺の同じ範囲から出入りします (相手PC側でこの設定を合わせる必要はありません)。");
        panel.Controls.Add(hint);
        panel.Controls.Add(_editor);
        return panel;
    }

    static TableLayoutPanel NewGrid()
    {
        var grid = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        return grid;
    }

    void AddRow(TableLayoutPanel grid, string label, Control input, Control? hint)
    {
        grid.Controls.Add(new Label { Text = label, AutoSize = true, Margin = new Padding(3, 7, 10, 3) });
        grid.Controls.Add(input);
        if (hint == null)
            return;
        // 説明は入力欄の下に置く (横に並べると狭い画面ではみ出すため)
        hint.Margin = new Padding(3, 0, 3, 6);
        grid.Controls.Add(new Label { AutoSize = true, Margin = Padding.Empty });
        grid.Controls.Add(hint);
    }

    /// <summary>説明文。画面の幅に合わせて折り返す (長い1行で画面が横にはみ出さないように)。</summary>
    Label Hint(string text)
    {
        var label = new Label
        {
            Text = text,
            AutoSize = true,
            ForeColor = Color.DimGray,
            Margin = new Padding(3, 7, 3, 3),
        };
        _wrapped.Add(label);
        return label;
    }

    readonly List<Label> _wrapped = new();
    TableLayoutPanel? _root;
    bool _wrapping;

    void UpdateWrapping()
    {
        if (_root == null || _wrapping || !IsHandleCreated)
            return;
        _wrapping = true;
        try
        {
            // 縦のスクロールバーが出ても切れないよう、その幅を最初から空けておく
            int right = _root.Width - SystemInformation.VerticalScrollBarWidth - _root.Padding.Right - LogicalToDeviceUnits(8);
            foreach (var label in _wrapped)
            {
                if (label.Parent == null)
                    continue;
                int left = _root.PointToClient(label.Parent.PointToScreen(label.Location)).X;
                int width = Math.Max(LogicalToDeviceUnits(120), right - left);
                if (label.MaximumSize.Width != width)
                    label.MaximumSize = new Size(width, 0);
            }
        }
        finally
        {
            _wrapping = false;
        }
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        // 画面 (作業領域) より大きければ収まるように縮める。中身はスクロールで見られる
        var area = Screen.FromControl(this).WorkingArea;
        Size = new Size(Math.Min(Width, area.Width), Math.Min(Height, area.Height));
        Location = new Point(
            area.Left + Math.Max(0, (area.Width - Width) / 2),
            area.Top + Math.Max(0, (area.Height - Height) / 2));
        UpdateWrapping();
        // 折り返しで列の幅が変わることがあるので、もう一度合わせる
        UpdateWrapping();
    }

    static string LocalAddresses()
    {
        try
        {
            var addrs = NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                .SelectMany(n => n.GetIPProperties().UnicastAddresses)
                .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork)
                .Select(a => a.Address.ToString())
                .Distinct()
                .ToArray();
            return addrs.Length > 0 ? string.Join("  /  ", addrs) : "(見つかりません)";
        }
        catch (NetworkInformationException)
        {
            return "(取得できません)";
        }
    }

    void Commit()
    {
        Result.PeerAddress = _peer.Text.Trim();
        Result.Port = (int)_port.Value;
        Result.Password = _password.Text;
        Result.Side = Sides[_side.SelectedIndex].side;
        Result.RangeStart = _editor.RangeStart;
        Result.RangeEnd = _editor.RangeEnd;
        Result.SyncText = _text.Checked;
        Result.SyncImage = _image.Checked;
        Result.SyncFiles = _files.Checked;
        Result.MaxFileTransferMB = (int)_maxMb.Value;
        SetAutostart(_autostart.Checked);
    }

    static bool IsAutostartEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(RunValue) is string;
    }

    static void SetAutostart(bool enabled)
    {
        if (enabled == IsAutostartEnabled())
            return;
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled)
            key.SetValue(RunValue, $"\"{Environment.ProcessPath}\"");
        else
            key.DeleteValue(RunValue, throwOnMissingValue: false);
    }
}
