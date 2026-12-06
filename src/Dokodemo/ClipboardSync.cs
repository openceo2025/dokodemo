using System.Collections.Specialized;

namespace Dokodemo;

/// <summary>
/// クリップボードの共有。
///
/// コピーしただけではまだ送らず、マウスがこのPCから出ていく瞬間にまとめて相手へ送る。
/// こうすると、スクショ (Win+Shift+S / PrtSc) を撮ってマウスを相手PCへ持っていけば
/// そのまま貼り付けられる。カーソルがすでに相手側にあるときにコピーされた場合
/// (スクショの範囲選択が終わる前に移動した、など) はその場で送る。
/// </summary>
internal sealed class ClipboardSync
{
    readonly Control _ui;
    readonly PeerLink _link;
    readonly Func<AppSettings> _settings;
    readonly Action<string> _notify;
    readonly SemaphoreSlim _sendLock = new(1, 1);

    // 以下は UI スレッドだけで触る
    bool _pending;
    bool _cursorHere = true;
    uint _ownSequence;

    public static string ReceiveRoot => Path.Combine(Path.GetTempPath(), "Dokodemo", "clip");

    public ClipboardSync(Control ui, PeerLink link, Func<AppSettings> settings, Action<string> notify)
    {
        _ui = ui;
        _link = link;
        _settings = settings;
        _notify = notify;
    }

    /// <summary>WM_CLIPBOARDUPDATE を受けたとき (UI スレッド)。</summary>
    public void OnClipboardUpdate()
    {
        if (Native.GetClipboardSequenceNumber() == _ownSequence)
            return; // 相手から受け取って自分で書き込んだもの
        _pending = true;
        if (!_cursorHere)
            PushNow();
    }

    public void OnCursorLeft() => _ui.BeginInvoke(() =>
    {
        _cursorHere = false;
        if (_pending)
            PushNow();
    });

    public void OnCursorArrived() => _ui.BeginInvoke(() => _cursorHere = true);

    void PushNow()
    {
        if (!_link.IsConnected)
            return;
        var payload = Capture(_settings());
        _pending = false;
        if (payload != null)
            _ = Task.Run(() => SendAsync(payload));
    }

    ClipPayload? Capture(AppSettings s)
    {
        try
        {
            if (s.SyncFiles && Native.IsClipboardFormatAvailable(15 /* CF_HDROP */))
            {
                for (int attempt = 0; attempt < 5; attempt++)
                {
                    try
                    {
                        return new FilesClip(Clipboard.GetFileDropList().Cast<string>().ToArray());
                    }
                    catch (System.Runtime.InteropServices.ExternalException)
                    {
                        Thread.Sleep(50); // ほかのアプリがクリップボードを開いている
                    }
                }
                return null;
            }
            long maxBytes = (long)s.MaxFileTransferMB * 1024 * 1024;
            var formats = RawClipboard.Read(_ui.Handle, s.SyncText, s.SyncImage, maxBytes);
            return formats != null ? new FormatsClip(formats) : null;
        }
        catch (ClipCodec.TooLarge ex)
        {
            _notify($"コピーした内容が大きすぎるため送りませんでした ({ex.Bytes / 1024 / 1024} MB)。上限は設定で変えられます。");
        }
        catch (Exception ex)
        {
            _notify($"クリップボードを読めませんでした: {ex.Message}");
        }
        return null;
    }

    async Task SendAsync(ClipPayload payload)
    {
        await _sendLock.WaitAsync();
        try
        {
            using var client = await _link.OpenDataAsync(CancellationToken.None);
            // 相手が受け取らなくなった (スリープ・固まったなど) ときに、送信が止まったままにならないように
            client.SendTimeout = 15_000;
            using var stream = new BufferedStream(client.GetStream(), 256 * 1024);
            long maxBytes = (long)_settings().MaxFileTransferMB * 1024 * 1024;
            await Task.Run(() => ClipCodec.Write(stream, payload, maxBytes));
            // 相手が読み終わるまで待つ (1 バイトの受領通知)
            var ack = new byte[1];
            using var ackTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await client.GetStream().ReadExactlyAsync(ack, ackTimeout.Token);
        }
        catch (ClipCodec.TooLarge ex)
        {
            _notify($"コピーした内容が大きすぎるため送りませんでした ({ex.Bytes / 1024 / 1024} MB)。上限は設定で変えられます。");
        }
        catch (Exception ex)
        {
            _notify($"クリップボードを送れませんでした: {ex.Message}");
        }
        finally
        {
            _sendLock.Release();
        }
    }

    /// <summary>相手からデータ用接続が来たとき (ネットワークのスレッド)。</summary>
    public async Task ReceiveAsync(Stream stream, CancellationToken ct)
    {
        var dest = Path.Combine(ReceiveRoot, DateTime.Now.ToString("yyyyMMdd_HHmmss_fff"));
        ClipPayload payload;
        try
        {
            using var buffered = new BufferedStream(stream, 256 * 1024);
            payload = await Task.Run(() => ClipCodec.Read(buffered, dest), ct);
            await stream.WriteAsync(new byte[] { 1 }, ct);
        }
        catch (Exception ex)
        {
            _notify($"クリップボードの受信に失敗しました: {ex.Message}");
            return;
        }

        _ui.BeginInvoke(() => Apply(payload));
        if (payload is FilesClip f)
            _notify($"ファイル {f.Paths.Count} 件を受け取りました。貼り付けできます。");
    }

    void Apply(ClipPayload payload)
    {
        try
        {
            switch (payload)
            {
                case FormatsClip fc:
                    RawClipboard.Write(_ui.Handle, fc.Formats);
                    break;
                case FilesClip f:
                    var data = new DataObject();
                    var list = new StringCollection();
                    list.AddRange(f.Paths.ToArray());
                    data.SetFileDropList(list);
                    Clipboard.SetDataObject(data, copy: true, retryTimes: 10, retryDelay: 100);
                    break;
            }
            _ownSequence = Native.GetClipboardSequenceNumber();
            _pending = false;
        }
        catch (Exception ex)
        {
            _notify($"クリップボードに書き込めませんでした: {ex.Message}");
        }
    }

    /// <summary>前回までに受け取ったファイルのうち1日以上前のものを消す。</summary>
    public static void CleanupOldReceived()
    {
        try
        {
            if (!Directory.Exists(ReceiveRoot))
                return;
            foreach (var dir in Directory.EnumerateDirectories(ReceiveRoot))
            {
                if (Directory.GetCreationTime(dir) < DateTime.Now.AddDays(-1))
                    Directory.Delete(dir, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
