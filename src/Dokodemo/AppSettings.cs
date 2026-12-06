using System.Text.Json;
using System.Text.Json.Serialization;

namespace Dokodemo;

/// <summary>相手PCがこのPCのどの辺の向こうにあるか。</summary>
public enum EdgeSide
{
    Left,
    Top,
    Right,
    Bottom,
}

public sealed class AppSettings
{
    public const int DefaultPort = 24850;

    /// <summary>相手PCのIPアドレスまたはホスト名。空なら相手からの接続を待つだけ。</summary>
    public string PeerAddress { get; set; } = "";

    /// <summary>待ち受け・接続ともにこのポートを使う(両PCで同じ値にする)。</summary>
    public int Port { get; set; } = DefaultPort;

    /// <summary>接続時の照合に使う合言葉。両PCで同じ値にする。</summary>
    public string Password { get; set; } = "";

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public EdgeSide Side { get; set; } = EdgeSide.Right;

    /// <summary>辺のうち通り抜けられる範囲の開始位置(0〜1、左端/上端が0)。</summary>
    public double RangeStart { get; set; } = 0.2;

    /// <summary>辺のうち通り抜けられる範囲の終了位置(0〜1)。</summary>
    public double RangeEnd { get; set; } = 0.8;

    public bool SyncText { get; set; } = true;
    public bool SyncImage { get; set; } = true;
    public bool SyncFiles { get; set; } = true;

    /// <summary>ファイル共有で一度に送る合計サイズの上限(MB)。</summary>
    public int MaxFileTransferMB { get; set; } = 1024;

    public static string Directory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Dokodemo");

    public static string FilePath => Path.Combine(Directory, "settings.json");

    public static bool Exists => File.Exists(FilePath);

    static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return (JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), JsonOptions) ?? new()).Normalized();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // 壊れた設定は既定値で上書きされる
        }
        return new AppSettings();
    }

    public void Save()
    {
        System.IO.Directory.CreateDirectory(Directory);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(Normalized(), JsonOptions));
    }

    public AppSettings Clone() => (AppSettings)MemberwiseClone();

    AppSettings Normalized()
    {
        RangeStart = Math.Clamp(RangeStart, 0, 1);
        RangeEnd = Math.Clamp(RangeEnd, 0, 1);
        if (RangeEnd < RangeStart)
            (RangeStart, RangeEnd) = (RangeEnd, RangeStart);
        if (Port is < 1 or > 65535)
            Port = DefaultPort;
        if (MaxFileTransferMB < 1)
            MaxFileTransferMB = 1;
        PeerAddress = PeerAddress.Trim();
        return this;
    }

    /// <summary>接続に関わる設定が変わったか。</summary>
    public bool NetworkDiffers(AppSettings other) =>
        PeerAddress != other.PeerAddress || Port != other.Port || Password != other.Password;
}
