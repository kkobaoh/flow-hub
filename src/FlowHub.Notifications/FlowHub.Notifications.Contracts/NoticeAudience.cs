using System.Diagnostics.CodeAnalysis;

namespace FlowHub.Notifications.Contracts;

/// <summary>
/// メッセージをだれに見せるか。
/// </summary>
public abstract record NoticeAudience
{
    /// <summary>利用者を管理できる人（管理者）だけ。見せる相手を決めていない知らせ。</summary>
    public static NoticeAudience Administrators { get; } = new AdministratorsAudience();

    /// <summary>そのパーミッションを持つ人。</summary>
    public static NoticeAudience WithPermission(string permission) => new PermissionAudience(permission);

    /// <summary>見るのに要るパーミッション。管理者だけに見せるなら false。</summary>
    public bool TryGetPermission([NotNullWhen(true)] out string? permission)
    {
        permission = this switch
        {
            PermissionAudience { Permission: var name } => name,
            AdministratorsAudience => null,
            _ => throw new InvalidOperationException($"知らない見せる相手です（{this}）。"),
        };
        return permission is not null;
    }
}

/// <summary>利用者を管理できる人（管理者）だけに見せる。</summary>
public sealed record AdministratorsAudience : NoticeAudience;

/// <summary>そのパーミッションを持つ人に見せる。</summary>
public sealed record PermissionAudience : NoticeAudience
{
    public PermissionAudience(string Permission)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(Permission);
        this.Permission = Permission;
    }

    public string Permission { get; }
}
