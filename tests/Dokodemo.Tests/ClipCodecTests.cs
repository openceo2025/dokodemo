using System.Text;
using Dokodemo;

namespace Dokodemo.Tests;

public sealed class ClipCodecTests : IDisposable
{
    readonly string _work = Path.Combine(Path.GetTempPath(), "DokodemoTests", Guid.NewGuid().ToString("N"));

    public ClipCodecTests() => Directory.CreateDirectory(_work);

    public void Dispose() => Directory.Delete(_work, recursive: true);

    static ClipPayload RoundTrip(ClipPayload p, string dest, long max = long.MaxValue)
    {
        var ms = new MemoryStream();
        ClipCodec.Write(ms, p, max);
        ms.Position = 0;
        return ClipCodec.Read(ms, dest);
    }

    [Fact]
    public void 複数の形式を順番と名前つきで往復できる()
    {
        var formats = new List<ClipFormat>
        {
            new(0, "Biff12", Enumerable.Range(0, 5000).Select(i => (byte)i).ToArray()),
            new(0, "HTML Format", Encoding.UTF8.GetBytes("<table><tr><td>1</td></tr></table>")),
            new(13, null, Encoding.Unicode.GetBytes("こんにちは world" + (char)9 + (char)0)),
            new(0, "Empty", []),
        };
        var r = Assert.IsType<FormatsClip>(RoundTrip(new FormatsClip(formats), _work));
        Assert.Equal(formats.Count, r.Formats.Count);
        for (int i = 0; i < formats.Count; i++)
        {
            Assert.Equal(formats[i].Id, r.Formats[i].Id);
            Assert.Equal(formats[i].Name, r.Formats[i].Name);
            Assert.Equal(formats[i].Data, r.Formats[i].Data);
        }
    }

    [Fact]
    public void ファイルとフォルダを往復できる()
    {
        var src = Path.Combine(_work, "src");
        Directory.CreateDirectory(Path.Combine(src, "folder", "sub"));
        Directory.CreateDirectory(Path.Combine(src, "folder", "empty"));
        File.WriteAllText(Path.Combine(src, "a.txt"), "AAA");
        File.WriteAllText(Path.Combine(src, "folder", "sub", "b.txt"), "BBBB", Encoding.UTF8);

        var dest = Path.Combine(_work, "dest");
        var r = Assert.IsType<FilesClip>(RoundTrip(
            new FilesClip([Path.Combine(src, "a.txt"), Path.Combine(src, "folder")]), dest));

        Assert.Equal(2, r.Paths.Count);
        Assert.Equal("AAA", File.ReadAllText(Path.Combine(dest, "a.txt")));
        Assert.Equal("BBBB", File.ReadAllText(Path.Combine(dest, "folder", "sub", "b.txt")));
        Assert.True(Directory.Exists(Path.Combine(dest, "folder", "empty")));
    }

    [Fact]
    public void 上限を超えるファイルは送らない()
    {
        var f = Path.Combine(_work, "big.bin");
        File.WriteAllBytes(f, new byte[2000]);
        Assert.Throws<ClipCodec.TooLarge>(() => ClipCodec.Write(new MemoryStream(), new FilesClip([f]), 1000));
    }

    [Fact]
    public void 受信フォルダの外を指すパスは拒否する()
    {
        var ms = new MemoryStream();
        using (var w = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true))
        {
            w.Write((byte)3);
            w.Write(1);
            w.Write("../evil.txt");
            w.Write(false);
            w.Write(0L);
        }
        ms.Position = 0;
        Assert.Throws<InvalidDataException>(() => ClipCodec.Read(ms, Path.Combine(_work, "dest")));
    }
}
