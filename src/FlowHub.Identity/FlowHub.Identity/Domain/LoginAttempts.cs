namespace FlowHub.Identity.Domain;

/// <summary>パスワードを確かめた結果（初期設定のログイン、利用者のログイン、自分のパスワードの変更で使う）。</summary>
internal enum LoginAttemptResult
{
    /// <summary>パスワードが合った。</summary>
    Allowed,

    /// <summary>パスワードが違う。</summary>
    Denied,

    /// <summary>続けて失敗したので、締め出している。</summary>
    Locked,
}

/// <summary>
/// ログインの続けての失敗の数と、締め出す期限（初期設定のログインと、利用者のログインで使う）。
/// 決めた回数だけ続けて失敗したら、決めた時間だけ締め出す。
/// </summary>
internal sealed record LoginAttempts(int Failures, long LockedUntilTicks)
{
    internal (LoginAttemptResult Result, LoginAttempts Next) Check(bool matches, DateTimeOffset now, int limit, TimeSpan lockDuration)
    {
        if (now.UtcTicks < LockedUntilTicks)
        {
            return (LoginAttemptResult.Locked, this);
        }

        if (matches)
        {
            return (LoginAttemptResult.Allowed, new(0, 0));
        }

        var failures = Failures + 1;
        return failures >= limit
            ? (LoginAttemptResult.Locked, new(0, now.Add(lockDuration).UtcTicks))
            : (LoginAttemptResult.Denied, new(failures, 0));
    }
}
