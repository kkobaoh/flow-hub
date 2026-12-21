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

/// <summary>パーミッションの付け外しの決まり（名前の一覧は <see cref="PermissionName"/>）。</summary>
internal static class PermissionNames
{
    /// <summary>ロールに付け外しできるパーミッション（利用者の管理は、管理者のロールだけが持つ）。</summary>
    internal static readonly IReadOnlySet<string> Editable = PermissionName.All.Where(p => p != PermissionName.UserAdmin).ToHashSet(StringComparer.Ordinal);
}
