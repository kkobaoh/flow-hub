using System.Security.Cryptography;
using FlowHub.Identity.Contracts;

namespace FlowHub.Identity.Domain;

/// <summary>
/// サーバーに残すログイン（セッション）の決まり（docs/screens.md「パスワードとログインの決まり」のログアウト、セッションの片付け）。
/// </summary>
internal static class LoginSessions
{
    /// <summary>最後に使った時刻を書き直す間隔（毎回は書かない）。</summary>
    public static readonly TimeSpan TouchInterval = TimeSpan.FromMinutes(1);

    /// <summary>新しいセッションの番号（推し量れない乱数）。</summary>
    public static LoginSessionId NewId() => new(RandomNumberGenerator.GetHexString(32, lowercase: true));

    /// <summary>最後に使った時刻を書き直すか。</summary>
    public static bool ShouldTouch(long lastSeenTicks, DateTimeOffset now) => now.UtcTicks - lastSeenTicks >= TouchInterval.Ticks;

    /// <summary>
    /// ログインしたままの時間を過ぎたか（片付けてよいか）。最後に使った時刻は1分ごとにしか書かないので、そのぶん待ってから片付ける。
    /// </summary>
    public static bool IsExpired(long lastSeenTicks, long idleTimeoutTicks, DateTimeOffset now) =>
        now.UtcTicks - lastSeenTicks >= idleTimeoutTicks + TouchInterval.Ticks;
}
