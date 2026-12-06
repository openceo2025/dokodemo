namespace Dokodemo;

/// <summary>
/// 通知を出しすぎないための間引き。相手が古い版のまま接続を繰り返す場合などに、
/// 同じ通知が何秒おきにも出てタスクバーが使えなくなるのを防ぐ。
///   ・同じ内容の通知は 10 分に 1 回まで
///   ・内容が違っても、前の通知から 10 秒は出さない
/// </summary>
internal sealed class NoticeThrottle
{
    public const long SameMessageMs = 10 * 60_000;
    public const long AnyMessageMs = 10_000;

    readonly Dictionary<string, long> _lastShown = new();
    long _lastAny = long.MinValue;

    public bool ShouldShow(string message, long now)
    {
        if (_lastAny != long.MinValue && now - _lastAny < AnyMessageMs)
            return false;
        if (_lastShown.TryGetValue(message, out var last) && now - last < SameMessageMs)
            return false;
        _lastShown[message] = now;
        _lastAny = now;
        return true;
    }
}
