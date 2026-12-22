using FlowHub.Identity.Contracts;
using FlowHub.Identity.Domain;

namespace FlowHub.Identity.Application;

/// <summary>管理の操作（利用者の管理、ロールの管理）に共通の確かめ。</summary>
internal static class Administration
{
    /// <summary>セッションの持ち主が、今も管理者のロールを持ち、そのセッションが今も使えるか。</summary>
    public static async Task<bool> IsAdministratorAsync(IIdentityWork work, UserSession actor, CancellationToken token)
    {
        if (actor.MustChangePassword) return false;
        var caller = await work.FindUserAsync(actor.UserId, token).ConfigureAwait(false);
        return caller is not null && Credentials.SessionOf(caller) == actor && RoleRules.CanManageUsers(KindOf(caller.RoleId));
    }

    public static RoleKind KindOf(string roleId) => roleId == InitialRoles.Administrator.Id ? RoleKind.Administrator : RoleKind.Editable;
}
