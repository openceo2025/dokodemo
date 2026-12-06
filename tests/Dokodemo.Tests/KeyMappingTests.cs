using Dokodemo;

namespace Dokodemo.Tests;

public class KeyMappingTests
{
    [Fact]
    public void 右Shiftは拡張キーの印を外して送る()
    {
        // フックが拡張キーとして報告しても、相手には通常の右 Shift として送る
        Assert.Equal(new RemoteKey(0xA1, 0x36, false, false), KeyMapping.ForRemote(0xA1, 0x36, extended: true));
        Assert.Equal(new RemoteKey(0xA1, 0x36, false, false), KeyMapping.ForRemote(0xA1, 0x36, extended: false));
        Assert.Equal(new RemoteKey(0xA0, 0x2A, false, false), KeyMapping.ForRemote(0xA0, 0x2A, extended: false));
    }

    [Theory]
    [InlineData(0x61, 0x4F, 0x61)] // NumLock オン: テンキー1
    [InlineData(0x23, 0x4F, 0x61)] // NumLock オフ: テンキー1 が End になっていても 1 として送る
    [InlineData(0x26, 0x48, 0x68)] // テンキー8 (↑)
    [InlineData(0x0C, 0x4C, 0x65)] // テンキー5 (Clear)
    [InlineData(0x2D, 0x52, 0x60)] // テンキー0 (Ins)
    [InlineData(0x2E, 0x53, 0x6E)] // テンキー. (Del)
    public void テンキーの数字は常に数字キーとして仮想キーで送る(int vk, int scan, int expectedVk)
    {
        var key = KeyMapping.ForRemote(vk, scan, extended: false);
        Assert.Equal(new RemoteKey((ushort)expectedVk, (ushort)scan, false, true), key);
    }

    [Theory]
    [InlineData(0x26, 0x48)] // ↑
    [InlineData(0x23, 0x4F)] // End
    [InlineData(0x2E, 0x53)] // Delete
    public void 専用の矢印キーなどはそのまま送る(int vk, int scan)
    {
        Assert.Equal(new RemoteKey((ushort)vk, (ushort)scan, true, false), KeyMapping.ForRemote(vk, scan, extended: true));
    }

    [Fact]
    public void テンキーの記号キーとEnterはそのまま送る()
    {
        Assert.Equal(new RemoteKey(0x6A, 0x37, false, false), KeyMapping.ForRemote(0x6A, 0x37, false)); // *
        Assert.Equal(new RemoteKey(0x6D, 0x4A, false, false), KeyMapping.ForRemote(0x6D, 0x4A, false)); // -
        Assert.Equal(new RemoteKey(0x6B, 0x4E, false, false), KeyMapping.ForRemote(0x6B, 0x4E, false)); // +
        Assert.Equal(new RemoteKey(0x6F, 0x35, true, false), KeyMapping.ForRemote(0x6F, 0x35, true));   // /
        Assert.Equal(new RemoteKey(0x0D, 0x1C, true, false), KeyMapping.ForRemote(0x0D, 0x1C, true));   // テンキー Enter
    }

    [Fact]
    public void NumLockは送らない()
    {
        Assert.Null(KeyMapping.ForRemote(0x90, 0x45, extended: true));
        Assert.Null(KeyMapping.ForRemote(0x90, 0x45, extended: false));
    }

    [Fact]
    public void 普通の文字キーはスキャンコードで送る()
    {
        Assert.Equal(new RemoteKey(0x41, 0x1E, false, false), KeyMapping.ForRemote(0x41, 0x1E, false));
    }
}
