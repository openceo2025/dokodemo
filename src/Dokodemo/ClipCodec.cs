using System.Text;

namespace Dokodemo;

public abstract record ClipPayload;
/// <summary>クリップボードの形式をまるごと (テキスト・Excel のセル・画像など)。</summary>
public sealed record FormatsClip(IReadOnlyList<ClipFormat> Formats) : ClipPayload;
/// <summary>送る側ではコピーされたパスの一覧、受けた側では一時フォルダに書き出した上位項目のパス。</summary>
public sealed record FilesClip(IReadOnlyList<string> Paths) : ClipPayload;

/// <summary>データ用接続で送るクリップボードの中身の読み書き。</summary>
public static class ClipCodec
{
    const byte KindFiles = 3;
    const byte KindFormats = 4;

    public sealed class TooLarge(long bytes) : Exception
    {
        public long Bytes { get; } = bytes;
    }

    sealed record Entry(string FullPath, string RelPath, bool IsDir, long Length);

    /// <summary>コピーされたファイル・フォルダを中身ごと列挙する。</summary>
    static List<Entry> Enumerate(IEnumerable<string> paths)
    {
        var list = new List<Entry>();
        foreach (var path in paths)
        {
            var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
            if (Directory.Exists(path))
            {
                list.Add(new Entry(path, name, true, 0));
                foreach (var dir in Directory.EnumerateDirectories(path, "*", SearchOption.AllDirectories))
                    list.Add(new Entry(dir, Path.Combine(name, Path.GetRelativePath(path, dir)), true, 0));
                foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
                    list.Add(new Entry(file, Path.Combine(name, Path.GetRelativePath(path, file)), false, new FileInfo(file).Length));
            }
            else if (File.Exists(path))
            {
                list.Add(new Entry(path, name, false, new FileInfo(path).Length));
            }
        }
        return list;
    }

    public static void Write(Stream stream, ClipPayload payload, long maxFileBytes)
    {
        using var w = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        switch (payload)
        {
            case FormatsClip fc:
                w.Write(KindFormats);
                w.Write(fc.Formats.Count);
                foreach (var f in fc.Formats)
                {
                    w.Write(f.Id);
                    w.Write(f.Name ?? "");
                    w.Write(f.Data.Length);
                    w.Write(f.Data);
                }
                break;
            case FilesClip f:
                var entries = Enumerate(f.Paths);
                long total = entries.Sum(e => e.Length);
                if (total > maxFileBytes)
                    throw new TooLarge(total);
                w.Write(KindFiles);
                w.Write(entries.Count);
                var buffer = new byte[81920];
                foreach (var e in entries)
                {
                    w.Write(e.RelPath.Replace('\\', '/'));
                    w.Write(e.IsDir);
                    w.Write(e.Length);
                    if (!e.IsDir)
                        CopyExactly(e.FullPath, e.Length, w, buffer);
                }
                break;
        }
        w.Flush();
    }

    /// <summary>列挙したときのサイズちょうどを送る (途中でファイルが変わっても形式を崩さない)。</summary>
    static void CopyExactly(string path, long length, BinaryWriter w, byte[] buffer)
    {
        long remaining = length;
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            while (remaining > 0)
            {
                int n = fs.Read(buffer, 0, (int)Math.Min(buffer.Length, remaining));
                if (n == 0)
                    break;
                w.Write(buffer, 0, n);
                remaining -= n;
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
        Array.Clear(buffer);
        while (remaining > 0)
        {
            int n = (int)Math.Min(buffer.Length, remaining);
            w.Write(buffer, 0, n);
            remaining -= n;
        }
    }

    /// <summary>受信する。ファイルは destRoot の下に書き出す。</summary>
    public static ClipPayload Read(Stream stream, string destRoot)
    {
        using var r = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
        byte kind = r.ReadByte();
        switch (kind)
        {
            case KindFormats:
                int count = r.ReadInt32();
                if (count is < 0 or > 1000)
                    throw new InvalidDataException("形式の数が不正です");
                var formats = new List<ClipFormat>(count);
                for (int i = 0; i < count; i++)
                {
                    uint id = r.ReadUInt32();
                    var name = r.ReadString();
                    int len = r.ReadInt32();
                    if (len is < 0 or > 1024 * 1024 * 1024)
                        throw new InvalidDataException("データが大きすぎます");
                    var data = r.ReadBytes(len);
                    if (data.Length != len)
                        throw new EndOfStreamException();
                    formats.Add(new ClipFormat(id, name.Length > 0 ? name : null, data));
                }
                return new FormatsClip(formats);
            case KindFiles:
                return ReadFiles(r, destRoot);
            default:
                throw new InvalidDataException($"不明なデータ種別: {kind}");
        }
    }

    static FilesClip ReadFiles(BinaryReader r, string destRoot)
    {
        var root = Path.GetFullPath(destRoot);
        Directory.CreateDirectory(root);
        int count = r.ReadInt32();
        var tops = new List<string>();
        var buffer = new byte[81920];
        for (int i = 0; i < count; i++)
        {
            var rel = r.ReadString();
            bool isDir = r.ReadBoolean();
            long length = r.ReadInt64();
            var full = SafeCombine(root, rel);

            var top = Path.Combine(root, rel.Split('/')[0]);
            if (!tops.Contains(top, StringComparer.OrdinalIgnoreCase))
                tops.Add(top);

            if (isDir)
            {
                Directory.CreateDirectory(full);
                continue;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            using var fs = new FileStream(full, FileMode.Create, FileAccess.Write);
            long remaining = length;
            while (remaining > 0)
            {
                int n = r.Read(buffer, 0, (int)Math.Min(buffer.Length, remaining));
                if (n == 0)
                    throw new EndOfStreamException();
                fs.Write(buffer, 0, n);
                remaining -= n;
            }
        }
        return new FilesClip(tops);
    }

    /// <summary>相手から来たパスが受信フォルダの外を指していないか確かめる。</summary>
    static string SafeCombine(string root, string rel)
    {
        if (rel.Length == 0 || Path.IsPathRooted(rel) || rel.Split('/').Any(seg => seg is "" or "." or ".."))
            throw new InvalidDataException($"不正なパス: {rel}");
        var full = Path.GetFullPath(Path.Combine(root, rel));
        if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"不正なパス: {rel}");
        return full;
    }
}
