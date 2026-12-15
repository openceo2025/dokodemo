using Dokodemo;

namespace Dokodemo.Tests;

/// <summary>「Windows の起動時に自動で起動する」の判定 (レジストリには触らない部分)。</summary>
public class AutostartTests
{
    [Theory]
    [InlineData("\"C:\\Tools\\Dokodemo.exe\"", "C:\\Tools\\Dokodemo.exe")]
    [InlineData("C:\\Tools\\Dokodemo.exe", "C:\\Tools\\Dokodemo.exe")]
    [InlineData("  \"c:\\tools\\DOKODEMO.EXE\"  ", "C:\\Tools\\Dokodemo.exe")]
    [InlineData("\"C:\\My Tools\\Dokodemo.exe\"", "C:\\My Tools\\Dokodemo.exe")]
    public void 登録された場所が今のexeと同じなら直さない(string registered, string exe)
    {
        Assert.True(Autostart.PointsTo(registered, exe));
    }

    [Theory]
    [InlineData("\"C:\\Users\\a\\Downloads\\Dokodemo.exe\"", "C:\\Tools\\Dokodemo.exe")] // exe を移した
    [InlineData("\"C:\\Users\\a\\Downloads\\Dokodemo.exe\"", "C:\\Users\\a\\Downloads\\Dokodemo (1).exe")] // 新しい版を別の名前で保存した
    [InlineData("", "C:\\Tools\\Dokodemo.exe")]
    public void 登録された場所が違えば今のexeに合わせる(string registered, string exe)
    {
        Assert.False(Autostart.PointsTo(registered, exe));
    }

    [Fact]
    public void Runに書く値は引用符で囲む()
    {
        Assert.Equal("\"C:\\My Tools\\Dokodemo.exe\"", Autostart.Command("C:\\My Tools\\Dokodemo.exe"));
        Assert.True(Autostart.PointsTo(Autostart.Command("C:\\My Tools\\Dokodemo.exe"), "C:\\My Tools\\Dokodemo.exe"));
    }

    [Fact]
    public void タスクマネージャーで無効にされていれば自動起動はオフと見る()
    {
        Assert.True(Autostart.IsApproved(null)); // 値がない (一度もタスク マネージャーで触っていない)
        Assert.True(Autostart.IsApproved([]));
        Assert.True(Autostart.IsApproved([2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0])); // 有効
        Assert.True(Autostart.IsApproved([6, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0]));
        Assert.False(Autostart.IsApproved([3, 0, 0, 0, 0xF5, 0x24, 0x5A, 0xD5, 0xBC, 0xFB, 0xDC, 0x01])); // 無効 (無効にした日時付き)
        Assert.False(Autostart.IsApproved([3, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0]));
        Assert.False(Autostart.IsApproved([7, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0]));
    }

    [Theory]
    [InlineData("C:\\Users\\a\\AppData\\Local\\Temp\\Temp1_Dokodemo-win-x64.zip\\Dokodemo.exe", true)]
    [InlineData("c:\\users\\a\\appdata\\local\\temp\\x\\Dokodemo.exe", true)]
    [InlineData("C:\\Users\\a\\Downloads\\Dokodemo.exe", false)]
    [InlineData("C:\\Users\\a\\AppData\\Local\\TempTools\\Dokodemo.exe", false)]
    public void 一時フォルダーのexeは自動起動に登録し直さない(string exe, bool expected)
    {
        Assert.Equal(expected, Autostart.IsTemporary(exe, "C:\\Users\\a\\AppData\\Local\\Temp\\"));
    }
}
