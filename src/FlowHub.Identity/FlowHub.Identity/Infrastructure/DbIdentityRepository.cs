using FlowHub.Identity.Application;
using FlowHub.Identity.Contracts;
using FlowHub.Identity.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace FlowHub.Identity.Infrastructure;

/// <summary>
/// 利用者とロールのコンテキストの DB の入り口。DbContext は外に出さず、DB の設定を受け取って窓口を開く。
/// </summary>
public static class IdentityDatabase
{
    /// <summary>利用者とロールのコンテキストのスキーマ名（SQLite ではファイル名）。</summary>
    public const string Schema = "identity";

    /// <summary>
    /// DB の作り（マイグレーションを当てたか）だけを見る・当てるために開く。中の記録は読まない。使い終えたら Dispose する。
    /// </summary>
    /// <param name="configure">DB の設定（PostgreSQL か SQLite か、つなぎ先）。</param>
    public static DbContext OpenSchema(Action<DbContextOptionsBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        var builder = new DbContextOptionsBuilder<IdentityDbContext>();
        configure(builder);
        return new IdentityDbContext(builder.Options);
    }

    /// <summary>
    /// ログインと、利用者とロールの管理の窓口を開く。DB は、先に <see cref="OpenAsync(Action{DbContextOptionsBuilder}, Func{DbContext, CancellationToken, Task}, CancellationToken)"/> で使える状態にしておく。
    /// </summary>
    /// <param name="configure">DB の設定（PostgreSQL か SQLite か、つなぎ先）。</param>
    public static IUserLogins OpenUserLogins(Action<DbContextOptionsBuilder> configure) =>
        new UserLoginService(new DbIdentityRepository(Options(configure)));

    /// <summary>ロールの一覧の窓口を開く。DB は、先に OpenAsync で使える状態にしておく。</summary>
    /// <param name="configure">DB の設定（PostgreSQL か SQLite か、つなぎ先）。</param>
    public static IRoleDirectory OpenRoles(Action<DbContextOptionsBuilder> configure) =>
        new RoleDirectoryService(new DbIdentityRepository(Options(configure)));

    /// <summary>画面の操作の記録を開く。DB は、先に OpenAsync で使える状態にしておく。</summary>
    /// <param name="configure">DB の設定（PostgreSQL か SQLite か、つなぎ先）。</param>
    public static IOperationLog OpenOperationLog(Action<DbContextOptionsBuilder> configure) => new DbOperationLog(Options(configure));

    /// <summary>
    /// 最初の管理者の窓口を開く。DB を使える状態にし、ロールがまだなければ初期のロールを入れる。
    /// 管理者のロールの「操作がないままログインしておける時間」は、初期のロールの値にする。
    /// </summary>
    /// <param name="configure">DB の設定（PostgreSQL か SQLite か、つなぎ先）。</param>
    /// <param name="initialize">DB を使える状態にする（マイグレーションを当てる、テーブルを作る）。</param>
    public static Task<IFirstAdministrator> OpenAsync(
        Action<DbContextOptionsBuilder> configure,
        Func<DbContext, CancellationToken, Task> initialize,
        CancellationToken cancellationToken) =>
        OpenAsync(configure, initialize, null, cancellationToken);

    /// <summary>
    /// 最初の管理者の窓口を開く。DB を使える状態にし、ロールがまだなければ初期のロールを入れる。
    /// </summary>
    /// <param name="configure">DB の設定（PostgreSQL か SQLite か、つなぎ先）。</param>
    /// <param name="initialize">DB を使える状態にする（マイグレーションを当てる、テーブルを作る）。</param>
    /// <param name="administratorIdleTimeout">
    /// 管理者のロールの「操作がないままログインしておける時間」の最初の値。null なら、初期のロールの値。入れるのは、まだ入れていないときの1回だけ。
    /// </param>
    public static async Task<IFirstAdministrator> OpenAsync(
        Action<DbContextOptionsBuilder> configure,
        Func<DbContext, CancellationToken, Task> initialize,
        TimeSpan? administratorIdleTimeout,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(configure);
        ArgumentNullException.ThrowIfNull(initialize);

        var options = Options(configure);
        await using var context = new IdentityDbContext(options);
        await initialize(context, cancellationToken).ConfigureAwait(false);
        await InitializeRolesAsync(context, cancellationToken).ConfigureAwait(false);
        var adminId = InitialRoles.Administrator.Id;
        var initialTimeout = administratorIdleTimeout ?? InitialRoles.Administrator.IdleTimeout;
        await context.Roles.Where(r => r.Id == adminId && !r.IdleTimeoutInitialized).ExecuteUpdateAsync(update =>
            update.SetProperty(r => r.IdleTimeoutInitialized, true).SetProperty(r => r.IdleTimeoutTicks, initialTimeout.Ticks), cancellationToken).ConfigureAwait(false);
        return new FirstAdministratorService(new DbIdentityRepository(options));
    }

    /// <summary>
    /// ロールがまだなければ、初期のロールを入れる。もうあれば、管理者のロールに足りないパーミッションを足す
    /// （管理者のロールは、パーミッションが固定で画面から変えられないので、あとから足したパーミッションをここで付ける。
    /// ほかのロールは、管理者が画面で決めるので変えない。docs/screens.md「9 ユーザーとロールの管理」）。
    /// </summary>
    internal static async Task InitializeRolesAsync(IdentityDbContext db, CancellationToken token)
    {
        if (await db.Roles.AnyAsync(token).ConfigureAwait(false))
        {
            var adminId = InitialRoles.Administrator.Id;
            var held = await db.Set<RolePermissionRow>().Where(p => p.RoleId == adminId).Select(p => p.Permission).ToListAsync(token).ConfigureAwait(false);
            var missing = InitialRoles.Administrator.Permissions.Except(held, StringComparer.Ordinal).ToArray();
            if (missing.Length > 0 && await db.Roles.AnyAsync(r => r.Id == adminId, token).ConfigureAwait(false))
            {
                db.AddRange(missing.Select(permission => new RolePermissionRow { RoleId = adminId, Permission = permission }));
                await db.SaveChangesAsync(token).ConfigureAwait(false);
            }

            return;
        }

        foreach (var role in new[] { InitialRoles.Viewer, InitialRoles.Operator, InitialRoles.Maintainer, InitialRoles.Administrator })
        {
            var row = new RoleRow { Id = role.Id, Name = role.Name, IsDefault = role.IsDefault, IdleTimeoutTicks = role.IdleTimeout.Ticks };
            foreach (var permission in role.Permissions)
            {
                row.Permissions.Add(new RolePermissionRow { RoleId = role.Id, Permission = permission });
            }

            db.Roles.Add(row);
        }

        try
        {
            await db.SaveChangesAsync(token).ConfigureAwait(false);
        }
        catch (DbUpdateException)
        {
            // 別プロセスが先に初期化をコミットした場合だけ、その状態を使う
            if (!await db.Roles.AnyAsync(r => r.Id == InitialRoles.Administrator.Id, token).ConfigureAwait(false))
            {
                throw;
            }
        }
    }

    private static DbContextOptions<IdentityDbContext> Options(Action<DbContextOptionsBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        var builder = new DbContextOptionsBuilder<IdentityDbContext>();
        configure(builder);
        return builder.Options;
    }
}

/// <summary>利用者とロールの保存先（DB）。決まりごとは持たず、読み書きだけをする。</summary>
internal sealed class DbIdentityRepository(DbContextOptions<IdentityDbContext> options) : IIdentityRepository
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
        return new StoredSetupLogin(new LoginAttempts(row.Failures, row.LockedUntilTicks), row.Version);
    }

    public async Task<bool> TrySaveSetupLoginAsync(LoginAttempts next, long expectedVersion, CancellationToken token)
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
                .SetProperty(u => u.Language, next.Language)
                .SetProperty(u => u.Version, next.Version + 1), token).ConfigureAwait(false);
        return updated == 1;
    }

    internal static StoredUser ToStored(UserRow row) =>
        new(row.Id, row.RoleId, row.PasswordHash, row.MustChangePassword, row.LastLoginTicks, row.Failures, row.LockedUntilTicks, row.LockGeneration, row.Version) { Language = row.Language };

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
            Language = user.Language,
            Version = user.Version,
        };

    internal static StoredRole ToStored(RoleRow row) =>
        new(row.Id, row.Name, row.IsDefault, row.IdleTimeoutTicks, [.. row.Permissions.Select(p => p.Permission)]);
}

/// <summary>利用者とロールの管理の作業（1つのトランザクション）。</summary>
internal sealed class DbIdentityWork(IdentityDbContext db, IDbContextTransaction transaction) : IIdentityWork
{
    public Task<StoredUser?> FindUserAsync(string userId, CancellationToken token) => DbIdentityRepository.FindUserAsync(db, userId, token);

    public async Task<StoredRole?> FindRoleAsync(string roleId, CancellationToken token)
    {
        var row = await db.Roles.AsNoTracking().Include(r => r.Permissions).SingleOrDefaultAsync(r => r.Id == roleId, token).ConfigureAwait(false);
        return row is null ? null : DbIdentityRepository.ToStored(row);
    }

    public async Task<IReadOnlyList<StoredRole>> FindRolesAsync(IReadOnlyCollection<string> roleIds, CancellationToken token)
    {
        var ids = roleIds.ToArray();
        var rows = await db.Roles.AsNoTracking().Include(r => r.Permissions).Where(r => ids.Contains(r.Id)).ToListAsync(token).ConfigureAwait(false);
        return [.. rows.Select(DbIdentityRepository.ToStored)];
    }

    public Task<bool> RoleNameTakenAsync(string name, string exceptRoleId, CancellationToken token) =>
        db.Roles.AnyAsync(r => r.Name == name && r.Id != exceptRoleId, token);

    public async Task<IReadOnlyList<string>> DefaultRoleIdsAsync(CancellationToken token) =>
        await db.Roles.Where(r => r.IsDefault).Select(r => r.Id).ToListAsync(token).ConfigureAwait(false);

    public Task<bool> AnyUserWithRoleAsync(string roleId, string? exceptUserId, CancellationToken token) =>
        db.Users.AnyAsync(u => u.RoleId == roleId && u.Id != exceptUserId, token);

    public async Task<bool> TryAddUserAsync(StoredUser user, CancellationToken token)
    {
        db.Users.Add(DbIdentityRepository.ToRow(user));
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

    public Task<bool> TryUpdateUserAsync(StoredUser next, CancellationToken token) => DbIdentityRepository.UpdateUserAsync(db, next, token);

    public Task CommitAsync(CancellationToken token) => transaction.CommitAsync(token);

    public async ValueTask DisposeAsync()
    {
        await transaction.DisposeAsync().ConfigureAwait(false);
        await db.DisposeAsync().ConfigureAwait(false);
    }
}
