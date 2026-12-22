using System.Security.Cryptography;
using System.Text;
using FlowHub.Identity.Contracts;

namespace FlowHub.Identity.Domain;

/// <summary>
/// ログインの続き（セッション）。パスワードを変えたら、それより前のセッションは使えなくなる。
/// </summary>
internal static class UserSessions
{
    /// <summary>その利用者の、今のセッション。パスワードのハッシュから印を作る。</summary>
    internal static UserSession Of(string userId, string passwordHash, bool mustChangePassword) =>
        new(userId, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(passwordHash))), mustChangePassword);
}
