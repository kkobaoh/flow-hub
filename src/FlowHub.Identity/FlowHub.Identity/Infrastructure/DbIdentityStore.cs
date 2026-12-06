using FlowHub.Identity.Application;
using FlowHub.Identity.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace FlowHub.Identity.Infrastructure;

internal sealed class UserRow
{
    public required string Id { get; init; }
    public required string RoleId { get; init; }
    public string PasswordHash { get; set; } = string.Empty;
    public bool MustChangePassword { get; set; }
    public long? LastLoginTicks { get; set; }
    public int Failures { get; set; }
    public long LockedUntilTicks { get; set; }
    public long LockGeneration { get; set; }
    public long Version { get; set; }
}

/// <summary>サーバーに残したログイン。</summary>
internal sealed class SessionRow
{
    public required string Id { get; init; }
    public required string UserId { get; init; }
    public long LastSeenTicks { get; set; }
}

internal sealed class RoleRow
{
    public required string Id { get; init; }
    public required string Name { get; set; }
    public bool IsDefault { get; set; }
    public bool IdleTimeoutInitialized { get; set; }
    public long IdleTimeoutTicks { get; set; }
    public List<RolePermissionRow> Permissions { get; } = [];
}

internal sealed class RolePermissionRow
{
    public required string RoleId { get; init; }
    public required string Permission { get; init; }
}

/// <summary>利用者とロールの保存先（DB）。決まりごとは持たず、読み書きだけをする。</summary>
internal sealed class DbIdentityStore(DbContextOptions<IdentityDbContext> options) : IIdentityStore
{
    public async Task<IIdentityWork> BeginAdministrationAsync(CancellationToken token)
    {
        var db = new IdentityDbContext(options);
        IDbContextTransaction? transaction = null;
        try
        {
            transaction = await db.Database.BeginTransactionAsync(token).ConfigureAwait(false);

            // 管理者のロールの行を先にロックし、管理の作業を直列にする
            await db.Roles.Where(r => r.Id == InitialRoles.Administrator.Id)
                .ExecuteUpdateAsync(change => change.SetProperty(r => r.Name, r => r.Name), token).ConfigureAwait(false);
            return new DbIdentityWork(db, transaction);
        }
        catch
        {
            // 作業を渡せなかったので、開いたものを閉じてから知らせる（何も書いていない）
            if (transaction is not null) await transaction.DisposeAsync().ConfigureAwait(false);
            await db.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public async Task<StoredUser?> FindUserAsync(string userId, CancellationToken token)
    {
        await using var db = new IdentityDbContext(options);
        return await FindUserAsync(db, userId, token).ConfigureAwait(false);
    }

    public async Task<StoredAccount?> FindAccountAsync(string userId, CancellationToken token)
    {
        await using var db = new IdentityDbContext(options);
        var account = await (from user in db.Users.AsNoTracking()
                             join role in db.Roles on user.RoleId equals role.Id
                             where user.Id == userId
                             select new { User = user, RoleName = role.Name, Permissions = role.Permissions.Select(p => p.Permission).ToList() })
            .SingleOrDefaultAsync(token).ConfigureAwait(false);
        return account is null ? null : new StoredAccount(ToStored(account.User), account.RoleName, account.Permissions);
    }

    public async Task<long> IdleTimeoutTicksAsync(string userId, CancellationToken token)
    {
        await using var db = new IdentityDbContext(options);
        return await (from user in db.Users
                      join role in db.Roles on user.RoleId equals role.Id
                      where user.Id == userId
                      select role.IdleTimeoutTicks).SingleAsync(token).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<StoredUser>> ListUsersAsync(CancellationToken token)
    {
        await using var db = new IdentityDbContext(options);
        var rows = await db.Users.AsNoTracking().ToListAsync(token).ConfigureAwait(false);
        return [.. rows.Select(ToStored)];
    }

    public async Task<IReadOnlyList<StoredRole>> ListRolesAsync(CancellationToken token)
    {
        await using var db = new IdentityDbContext(options);
        var rows = await db.Roles.AsNoTracking().Include(r => r.Permissions).ToListAsync(token).ConfigureAwait(false);
        return [.. rows.Select(ToStored)];
    }

    public async Task<bool> TryUpdateUserAsync(StoredUser next, CancellationToken token)
    {
        await using var db = new IdentityDbContext(options);
        return await UpdateUserAsync(db, next, token).ConfigureAwait(false);
    }

    public async Task AddSessionAsync(StoredSession session, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(session);
        await using var db = new IdentityDbContext(options);
        db.Sessions.Add(new SessionRow { Id = session.Id, UserId = session.UserId, LastSeenTicks = session.LastSeenTicks });
        await db.SaveChangesAsync(token).ConfigureAwait(false);
    }

    public async Task<StoredSession?> FindSessionAsync(string id, CancellationToken token)
    {
        await using var db = new IdentityDbContext(options);
        var row = await db.Sessions.AsNoTracking().SingleOrDefaultAsync(s => s.Id == id, token).ConfigureAwait(false);
        return row is null ? null : new StoredSession(row.Id, row.UserId, row.LastSeenTicks);
    }

    public async Task TouchSessionAsync(string id, long lastSeenTicks, CancellationToken token)
    {
        await using var db = new IdentityDbContext(options);
        if (await db.Sessions.SingleOrDefaultAsync(s => s.Id == id, token).ConfigureAwait(false) is { } row)
        {
            row.LastSeenTicks = lastSeenTicks;
            await db.SaveChangesAsync(token).ConfigureAwait(false);
        }
    }

    public async Task<IReadOnlyList<StoredSessionExpiry>> ListSessionExpiriesAsync(CancellationToken token)
    {
        await using var db = new IdentityDbContext(options);
        var sessions = await db.Sessions.AsNoTracking().ToListAsync(token).ConfigureAwait(false);
        var idle = await (from user in db.Users
                          join role in db.Roles on user.RoleId equals role.Id
                          select new { user.Id, role.IdleTimeoutTicks }).ToDictionaryAsync(x => x.Id, x => x.IdleTimeoutTicks, token).ConfigureAwait(false);
        return [.. sessions.Select(s => new StoredSessionExpiry(s.Id, s.LastSeenTicks, idle.GetValueOrDefault(s.UserId)))];
    }

    public async Task DeleteSessionsAsync(IReadOnlyCollection<string> ids, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(ids);
        if (ids.Count == 0)
        {
            return;
        }

        await using var db = new IdentityDbContext(options);
        var rows = await db.Sessions.Where(s => ids.Contains(s.Id)).ToListAsync(token).ConfigureAwait(false);
        db.Sessions.RemoveRange(rows);
        await db.SaveChangesAsync(token).ConfigureAwait(false);
    }

    public async Task<bool> IsSetupCompleteAsync(CancellationToken token)
    {
        await using var db = new IdentityDbContext(options);
        return await db.SetupCompletions.AnyAsync(token).ConfigureAwait(false);
    }

    public async Task<StoredSetupLogin> ReadSetupLoginAsync(CancellationToken token)
    {
        await using var db = new IdentityDbContext(options);
        var row = await db.SetupLogin.AsNoTracking().SingleAsync(token).ConfigureAwait(false);
        return new StoredSetupLogin(new SetupLoginState(row.Failures, row.LockedUntilTicks), row.Version);
    }

    public async Task<bool> TrySaveSetupLoginAsync(SetupLoginState next, long expectedVersion, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(next);
        await using var db = new IdentityDbContext(options);
        var updated = await db.SetupLogin.Where(row => row.Version == expectedVersion)
            .ExecuteUpdateAsync(change => change
                .SetProperty(row => row.Failures, next.Failures)
                .SetProperty(row => row.LockedUntilTicks, next.LockedUntilTicks)
                .SetProperty(row => row.Version, expectedVersion + 1), token).ConfigureAwait(false);
        return updated == 1;
    }

    public async Task<bool> TryCompleteSetupAsync(StoredUser administrator, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(administrator);
        await using var db = new IdentityDbContext(options);
        db.Users.Add(ToRow(administrator));

        // 固定の主キーで競合を検出する。2行は SaveChanges の同じトランザクションで保存する
        db.SetupCompletions.Add(new SetupCompletion { Id = 1 });
        try
        {
            await db.SaveChangesAsync(token).ConfigureAwait(false);
            return true;
        }
        catch (DbUpdateException)
        {
            // 先に初期設定を終えた人がいれば、何も残さずに断る。それ以外の失敗は、そのまま知らせる
            if (await db.SetupCompletions.AnyAsync(token).ConfigureAwait(false)) return false;
            throw;
        }
    }

    internal static async Task<StoredUser?> FindUserAsync(IdentityDbContext db, string userId, CancellationToken token)
    {
        var row = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == userId, token).ConfigureAwait(false);
        return row is null ? null : ToStored(row);
    }

    /// <summary>読んだときの版のままなら書き換えて、版を1つ進める。</summary>
    internal static async Task<bool> UpdateUserAsync(IdentityDbContext db, StoredUser next, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(next);
        var updated = await db.Users.Where(u => u.Id == next.Id && u.Version == next.Version)
            .ExecuteUpdateAsync(change => change
                .SetProperty(u => u.RoleId, next.RoleId)
                .SetProperty(u => u.PasswordHash, next.PasswordHash)
                .SetProperty(u => u.MustChangePassword, next.MustChangePassword)
                .SetProperty(u => u.LastLoginTicks, next.LastLoginTicks)
                .SetProperty(u => u.Failures, next.Failures)
                .SetProperty(u => u.LockedUntilTicks, next.LockedUntilTicks)
                .SetProperty(u => u.LockGeneration, next.LockGeneration)
                .SetProperty(u => u.Version, next.Version + 1), token).ConfigureAwait(false);
        return updated == 1;
    }

    internal static StoredUser ToStored(UserRow row) =>
        new(row.Id, row.RoleId, row.PasswordHash, row.MustChangePassword, row.LastLoginTicks, row.Failures, row.LockedUntilTicks, row.LockGeneration, row.Version);

    internal static UserRow ToRow(StoredUser user) =>
        new()
        {
            Id = user.Id,
            RoleId = user.RoleId,
            PasswordHash = user.PasswordHash,
            MustChangePassword = user.MustChangePassword,
            LastLoginTicks = user.LastLoginTicks,
            Failures = user.Failures,
            LockedUntilTicks = user.LockedUntilTicks,
            LockGeneration = user.LockGeneration,
            Version = user.Version,
        };

    internal static StoredRole ToStored(RoleRow row) =>
        new(row.Id, row.Name, row.IsDefault, row.IdleTimeoutTicks, [.. row.Permissions.Select(p => p.Permission)]);
}

/// <summary>利用者とロールの管理の作業（1つのトランザクション）。</summary>
internal sealed class DbIdentityWork(IdentityDbContext db, IDbContextTransaction transaction) : IIdentityWork
{
    public Task<StoredUser?> FindUserAsync(string userId, CancellationToken token) => DbIdentityStore.FindUserAsync(db, userId, token);

    public async Task<StoredRole?> FindRoleAsync(string roleId, CancellationToken token)
    {
        var row = await db.Roles.AsNoTracking().Include(r => r.Permissions).SingleOrDefaultAsync(r => r.Id == roleId, token).ConfigureAwait(false);
        return row is null ? null : DbIdentityStore.ToStored(row);
    }

    public async Task<IReadOnlyList<StoredRole>> FindRolesAsync(IReadOnlyCollection<string> roleIds, CancellationToken token)
    {
        var ids = roleIds.ToArray();
        var rows = await db.Roles.AsNoTracking().Include(r => r.Permissions).Where(r => ids.Contains(r.Id)).ToListAsync(token).ConfigureAwait(false);
        return [.. rows.Select(DbIdentityStore.ToStored)];
    }

    public Task<bool> RoleNameTakenAsync(string name, string exceptRoleId, CancellationToken token) =>
        db.Roles.AnyAsync(r => r.Name == name && r.Id != exceptRoleId, token);

    public async Task<IReadOnlyList<string>> DefaultRoleIdsAsync(CancellationToken token) =>
        await db.Roles.Where(r => r.IsDefault).Select(r => r.Id).ToListAsync(token).ConfigureAwait(false);

    public Task<bool> AnyUserWithRoleAsync(string roleId, string? exceptUserId, CancellationToken token) =>
        db.Users.AnyAsync(u => u.RoleId == roleId && u.Id != exceptUserId, token);

    public async Task<bool> TryAddUserAsync(StoredUser user, CancellationToken token)
    {
        db.Users.Add(DbIdentityStore.ToRow(user));
        try
        {
            await db.SaveChangesAsync(token).ConfigureAwait(false);
            return true;
        }
        catch (DbUpdateException)
        {
            // 同じ ID の利用者が先に加わっていれば、加えずに断る。それ以外の失敗は、そのまま知らせる
            if (await db.Users.AnyAsync(u => u.Id == user.Id, token).ConfigureAwait(false)) return false;
            throw;
        }
    }

    public async Task AddRoleAsync(StoredRole role, CancellationToken token)
    {
        var row = new RoleRow { Id = role.Id, Name = role.Name, IsDefault = role.IsDefault, IdleTimeoutTicks = role.IdleTimeoutTicks, IdleTimeoutInitialized = true };
        row.Permissions.AddRange(role.Permissions.Select(p => new RolePermissionRow { RoleId = role.Id, Permission = p }));
        db.Roles.Add(row);
        await db.SaveChangesAsync(token).ConfigureAwait(false);
    }

    public Task UpdateRoleAsync(string roleId, string name, long idleTimeoutTicks, CancellationToken token) =>
        db.Roles.Where(r => r.Id == roleId).ExecuteUpdateAsync(change => change
            .SetProperty(r => r.Name, name)
            .SetProperty(r => r.IdleTimeoutTicks, idleTimeoutTicks)
            .SetProperty(r => r.IdleTimeoutInitialized, true), token);

    public async Task SetPermissionsAsync(string roleId, IReadOnlyCollection<string> permissions, CancellationToken token)
    {
        var rows = await db.Set<RolePermissionRow>().Where(p => p.RoleId == roleId).ToListAsync(token).ConfigureAwait(false);
        db.RemoveRange(rows.Where(p => !permissions.Contains(p.Permission)));
        db.AddRange(permissions.Where(p => rows.All(r => r.Permission != p)).Select(p => new RolePermissionRow { RoleId = roleId, Permission = p }));
        await db.SaveChangesAsync(token).ConfigureAwait(false);
    }

    public Task DeleteRoleAsync(string roleId, CancellationToken token) =>
        db.Roles.Where(r => r.Id == roleId).ExecuteDeleteAsync(token);

    public Task SetDefaultRoleAsync(string roleId, CancellationToken token) =>
        db.Roles.Where(r => r.IsDefault || r.Id == roleId).ExecuteUpdateAsync(change => change.SetProperty(r => r.IsDefault, r => r.Id == roleId), token);

    public Task<bool> TryUpdateUserAsync(StoredUser next, CancellationToken token) => DbIdentityStore.UpdateUserAsync(db, next, token);

    public Task CommitAsync(CancellationToken token) => transaction.CommitAsync(token);

    public async ValueTask DisposeAsync()
    {
        await transaction.DisposeAsync().ConfigureAwait(false);
        await db.DisposeAsync().ConfigureAwait(false);
    }
}
