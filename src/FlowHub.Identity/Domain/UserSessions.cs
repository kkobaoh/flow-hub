using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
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

/// <summary>パーミッションの名前（画面とやり取りする名前）。</summary>
internal static class PermissionNames
{
    /// <summary>ロールに付け外しできるパーミッション（利用者の管理は、管理者のロールだけが持つ）。</summary>
    internal static readonly IReadOnlySet<string> Editable = Enum.GetValues<Permission>()
        .Where(p => p != Permission.UserAdmin).Select(Name).ToHashSet(StringComparer.Ordinal);

    internal static string Name(Permission permission) => JsonNamingPolicy.CamelCase.ConvertName(permission.ToString());
}
