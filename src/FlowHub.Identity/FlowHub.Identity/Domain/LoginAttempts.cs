using FlowHub.Identity.Contracts;

namespace FlowHub.Identity.Domain;

/// <summary>
/// ログインの続けての失敗の数と、締め出す期限（初期設定のログインと、利用者のログインで使う）。
/// 決めた回数だけ続けて失敗したら、決めた時間だけ締め出す。
/// </summary>
internal sealed record LoginAttempts(int Failures, long LockedUntilTicks)
{
    internal (SetupLoginResult Result, LoginAttempts Next) Check(bool matches, DateTimeOffset now, int limit, TimeSpan lockDuration)
    {
        if (now.UtcTicks < LockedUntilTicks)
        {
            return (SetupLoginResult.Locked, this);
        }

        if (matches)
        {
            return (SetupLoginResult.Allowed, new(0, 0));
        }

        var failures = Failures + 1;
        return failures >= limit
            ? (SetupLoginResult.Locked, new(0, now.Add(lockDuration).UtcTicks))
            : (SetupLoginResult.Denied, new(failures, 0));
    }
}
