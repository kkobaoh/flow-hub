using System.Security.Cryptography;
using FlowHub.Identity.Contracts;
using FlowHub.Identity.Domain;
using Microsoft.AspNetCore.Identity;

namespace FlowHub.Identity.Application;

/// <summary>
/// パスワードとセッションの扱いの、窓口に共通の小道具（照合、ハッシュ、セッションの番号、ログインの失敗の数え方の移し方、仮パスワード）。
/// </summary>
internal static class Credentials
{
    private static readonly PasswordHasher<StoredUser> Hasher = new();

    /// <summary>その利用者の今のセッション（パスワードを変えると変わる）。</summary>
    public static UserSession SessionOf(StoredUser user) => UserSessions.Of(user.Id, user.PasswordHash, user.MustChangePassword);

    public static bool Verify(StoredUser user, string password) =>
        Hasher.VerifyHashedPassword(user, user.PasswordHash, password) != PasswordVerificationResult.Failed;

    public static string Hash(StoredUser user, string password) => Hasher.HashPassword(user, password);

    /// <summary>ログインの失敗の数え方を移す。ロックがかかったら、ロックの世代を進める（画面で見たロックと見分けるため）。</summary>
    public static StoredUser WithLoginState(StoredUser user, LoginAttempts next, LoginAttemptResult result) =>
        user with
        {
            Failures = next.Failures,
            LockedUntilTicks = next.LockedUntilTicks,
            LockGeneration = result == LoginAttemptResult.Locked ? user.LockGeneration + 1 : user.LockGeneration,
        };

    /// <summary>新しい利用者（パスワードはまだない。<see cref="WithTemporaryPassword"/> で仮パスワードにする）。</summary>
    public static StoredUser NewUser(string id, string roleId) =>
        new(id, roleId, PasswordHash: string.Empty, MustChangePassword: true, LastLoginTicks: null, Failures: 0, LockedUntilTicks: 0, LockGeneration: 0, Version: 0);

    /// <summary>仮パスワードを作り、その利用者を仮パスワード（次のログインで変えてもらう）にする。</summary>
    public static (string Password, StoredUser User) WithTemporaryPassword(StoredUser user)
    {
        var password = Convert.ToBase64String(RandomNumberGenerator.GetBytes(24));
        return (password, user with { PasswordHash = new PasswordHasher<StoredUser>().HashPassword(user, password), MustChangePassword = true });
    }
}
