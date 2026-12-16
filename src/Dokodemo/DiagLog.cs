using System.Collections.Concurrent;

namespace Dokodemo;

/// <summary>
/// 不具合を追うための記録 (%APPDATA%\Dokodemo\logs\dokodemo.log)。
/// 入力フックの付け直し、自動で戻した理由、通信の詰まりなどを残す。キー入力の中身は記録しない。
/// 書き込みは専用のスレッドで行い、呼んだスレッド (入力フックなど) を待たせない。
/// 1 MB を超えたら dokodemo.old.log に移して書き直す。
/// </summary>
internal static class DiagLog
{
    const long MaxBytes = 1024 * 1024;
    const int MaxQueued = 5000;

    static readonly ConcurrentQueue<string> Queue = new();
    static readonly ConcurrentDictionary<string, long> LastByKey = new();
    static readonly AutoResetEvent Signal = new(false);
    static volatile string? _path;

    public static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Dokodemo", "logs");

    public static void Start()
    {
        try
        {
            Directory.CreateDirectory(Folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return;
        }
        _path = Path.Combine(Folder, "dokodemo.log");
        new Thread(Loop) { IsBackground = true, Name = "DiagLog", Priority = ThreadPriority.BelowNormal }.Start();
    }

    public static void Write(string message)
    {
        if (_path == null || Queue.Count > MaxQueued)
            return;
        Queue.Enqueue($"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{Environment.CurrentManagedThreadId}] {message}");
        Signal.Set();
    }

    /// <summary>同じ key の記録は intervalMs に 1 回だけ残す (何度も起きることで記録があふれないように)。</summary>
    public static void WriteThrottled(string key, string message, long intervalMs = 10_000)
    {
        long now = Environment.TickCount64;
        if (LastByKey.TryGetValue(key, out long last) && now - last < intervalMs)
            return;
        LastByKey[key] = now;
        Write(message);
    }

    /// <summary>終了するときに、たまっている分を書き出す。</summary>
    public static void Flush() => WriteQueued();

    static void Loop()
    {
        while (true)
        {
            Signal.WaitOne(2000);
            WriteQueued();
        }
    }

    static readonly object FileGate = new();

    static void WriteQueued()
    {
        var path = _path;
        if (path == null || Queue.IsEmpty)
            return;
        lock (FileGate)
        {
            try
            {
                var info = new FileInfo(path);
                if (info.Exists && info.Length > MaxBytes)
                    File.Move(path, Path.Combine(Folder, "dokodemo.old.log"), overwrite: true);
                using var w = new StreamWriter(path, append: true);
                while (Queue.TryDequeue(out var line))
                    w.WriteLine(line);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 記録できなくても動作には関係しない
            }
        }
    }
}
