using FlowHub.Identity.Contracts;
using FlowHub.Identity.Domain;
using static FlowHub.Identity.Application.Administration;

namespace FlowHub.Identity.Application;

/// <summary>
/// ロールの管理（作る・変える、パーミッションを付け外しする、消す、デフォルトにする）。
/// どれも、管理者のロールを押さえた作業（1つのトランザクション）の中で、管理者か確かめてから行う。
/// </summary>
internal sealed class RoleAdministration(IIdentityRepository repository)
{
    public async Task<SaveRoleResult> SaveRoleAsync(UserSession actor, RoleSaveTarget target, string name, string minutes, PermissionSelection permissions, DateTimeOffset now, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(permissions);
        await using var work = await repository.BeginAdministrationAsync(token).ConfigureAwait(false);
        if (!await IsAdministratorAsync(work, actor, token).ConfigureAwait(false)) return SaveRoleResult.Forbidden;
        name = name.Trim();
        if (name.Length == 0) return SaveRoleResult.InvalidName;
        if (!RoleRules.TryGetIdleTimeout(minutes, now, out var timeout)) return SaveRoleResult.InvalidTimeout;

        StoredRole? existing = null;
        if (target is ExistingRole { RoleId: var roleId })
        {
            existing = await work.FindRoleAsync(roleId, token).ConfigureAwait(false);
            if (existing is null) return SaveRoleResult.NotFound;
        }

        var id = existing?.Id ?? Guid.NewGuid().ToString("N");
        if (id == InitialRoles.Administrator.Id && existing!.Name != name) return SaveRoleResult.InvalidName;
        if (await work.RoleNameTakenAsync(name, id, token).ConfigureAwait(false)) return SaveRoleResult.Duplicate;
        var given = permissions switch
        {
            PermissionsGiven selection => selection.Permissions,
            PermissionsNotGiven => null,
            _ => throw new ArgumentOutOfRangeException(nameof(permissions), permissions, "知らないパーミッションの指定です。"),
        };
        if (given is not null && (target is ExistingRole || given.Any(p => !AssignablePermissions.All.Contains(p))))
            return SaveRoleResult.InvalidPermissions;

        if (existing is null)
        {
            var granted = (given ?? []).Distinct(StringComparer.Ordinal).ToArray();
            await work.AddRoleAsync(new StoredRole(id, name, IsDefault: false, timeout.Ticks, granted), token).ConfigureAwait(false);
        }
        else
        {
            await work.UpdateRoleAsync(id, name, timeout.Ticks, token).ConfigureAwait(false);
        }

        await work.CommitAsync(token).ConfigureAwait(false);
        return SaveRoleResult.Saved;
    }

    public async Task<SavePermissionsResult> SavePermissionsAsync(UserSession actor, IReadOnlyList<PermissionChange> changes, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(changes);
        await using var work = await repository.BeginAdministrationAsync(token).ConfigureAwait(false);
        if (!await IsAdministratorAsync(work, actor, token).ConfigureAwait(false)) return SavePermissionsResult.Forbidden;
        var cells = new HashSet<(string, string)>();
        foreach (var change in changes)
        {
            if (change is null || string.IsNullOrEmpty(change.RoleId) || change.RoleId == InitialRoles.Administrator.Id
                || !AssignablePermissions.All.Contains(change.Permission) || !cells.Add((change.RoleId, change.Permission)))
                return SavePermissionsResult.Invalid;
        }

        var ids = changes.Select(change => change.RoleId).Distinct().ToArray();
        var roles = await work.FindRolesAsync(ids, token).ConfigureAwait(false);
        if (roles.Count != ids.Length) return SavePermissionsResult.NotFound;
        foreach (var role in roles)
        {
            var granted = role.Permissions.ToHashSet(StringComparer.Ordinal);
            foreach (var change in changes.Where(c => c.RoleId == role.Id))
            {
                if (change.Enabled) granted.Add(change.Permission);
                else granted.Remove(change.Permission);
            }

            await work.SetPermissionsAsync(role.Id, granted, token).ConfigureAwait(false);
        }

        await work.CommitAsync(token).ConfigureAwait(false);
        return SavePermissionsResult.Saved;
    }

    public async Task<DeleteRoleResult> DeleteRoleAsync(UserSession actor, string roleId, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(actor);
        await using var work = await repository.BeginAdministrationAsync(token).ConfigureAwait(false);
        if (!await IsAdministratorAsync(work, actor, token).ConfigureAwait(false)) return DeleteRoleResult.Forbidden;
        var role = await work.FindRoleAsync(roleId, token).ConfigureAwait(false);
        if (role is null) return DeleteRoleResult.NotFound;

        // 管理者のロール、デフォルトのロール、利用者がいるロールは消さない
        if (role.Id == InitialRoles.Administrator.Id || role.IsDefault || await work.AnyUserWithRoleAsync(role.Id, exceptUserId: null, token).ConfigureAwait(false))
            return DeleteRoleResult.Protected;
        await work.DeleteRoleAsync(role.Id, token).ConfigureAwait(false);
        await work.CommitAsync(token).ConfigureAwait(false);
        return DeleteRoleResult.Deleted;
    }

    public async Task<DefaultRoleResult> SetDefaultRoleAsync(UserSession actor, string roleId, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(actor);
        await using var work = await repository.BeginAdministrationAsync(token).ConfigureAwait(false);
        if (!await IsAdministratorAsync(work, actor, token).ConfigureAwait(false)) return DefaultRoleResult.Forbidden;
        if (!RoleRules.CanBeDefault(KindOf(roleId))) return DefaultRoleResult.Administrator;
        if (await work.FindRoleAsync(roleId, token).ConfigureAwait(false) is null) return DefaultRoleResult.NotFound;
        await work.SetDefaultRoleAsync(roleId, token).ConfigureAwait(false);
        await work.CommitAsync(token).ConfigureAwait(false);
        return DefaultRoleResult.Changed;
    }
}
