using FlowHub.Identity.Contracts;

namespace FlowHub.Identity.Domain;

/// <summary>パーミッションの付け外しの決まり（名前の一覧は <see cref="PermissionName"/>）。</summary>
internal static class AssignablePermissions
{
    /// <summary>ロールに付け外しできるパーミッション（利用者の管理は、管理者のロールだけが持つ）。</summary>
    internal static readonly IReadOnlySet<string> All = PermissionName.All.Where(p => p != PermissionName.UserAdmin).ToHashSet(StringComparer.Ordinal);
}
