using System.Globalization;
using System.Security.Cryptography;
using FlowHub.Identity.Contracts;
using FlowHub.Identity.Domain;
using Microsoft.AspNetCore.Identity;

namespace FlowHub.Identity.Application;

/// <summary>
/// 利用者のログインと、利用者とロールの管理の決まりごと。DB とのやり取りは <see cref="IIdentityRepository"/> を通す。
/// </summary>
/// <remarks>
/// 管理の操作は、管理者のロールを押さえた作業（1つのトランザクション）の中で、管理者か確かめてから行う。
/// 利用者を書き換えるときに、読んだあとにほかで書き換わっていたら（ログインの失敗の数え直しなど）、操作をはじめからやり直す。
/// </remarks>
internal sealed class UserLoginService(IIdentityRepository repository) : IUserLogins
{
    private readonly PasswordHasher<StoredUser> _hasher = new();

    public async Task<CurrentAccount?> GetCurrentAccountAsync(UserSession session, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(session);
        var account = await repository.FindAccountAsync(session.UserId, token).ConfigureAwait(false);
        return account is not null && !account.User.MustChangePassword && SessionOf(account.User) == session
            ? new CurrentAccount(session.UserId, account.RoleName, account.Permissions)
            : null;
    }

    public async Task<TimeSpan> GetIdleTimeoutAsync(string userId, CancellationToken token) =>
        TimeSpan.FromTicks(await repository.IdleTimeoutTicksAsync(userId, token).ConfigureAwait(false));

    public async Task<AddUserResult> AddAsync(UserSession actor, string userId, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(actor);
        await using var work = await repository.BeginAdministrationAsync(token).ConfigureAwait(false);
        if (!await IsAdministratorAsync(work, actor, token).ConfigureAwait(false)) return new AddUserResult.Forbidden();

        UserId id;
        try { id = new UserId(userId); }
        catch (ArgumentException) { return new AddUserResult.InvalidId(); }
        if (await work.FindUserAsync(id.Value, token).ConfigureAwait(false) is not null) return new AddUserResult.Duplicate();
        // 新しい利用者には、デフォルトのロールを付ける（管理者のロールは、デフォルトにできない）
        var roleId = (await work.DefaultRoleIdsAsync(token).ConfigureAwait(false)).Single(role => role != InitialRoles.Administrator.Id);
        var (password, user) = WithTemporaryPassword(NewUser(id.Value, roleId));
        if (!await work.TryAddUserAsync(user, token).ConfigureAwait(false)) return new AddUserResult.Duplicate();
        await work.CommitAsync(token).ConfigureAwait(false);
        return new AddUserResult.Created(password);
    }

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
        if (given is not null && (target is ExistingRole || given.Any(p => !PermissionNames.Editable.Contains(p))))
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
                || !PermissionNames.Editable.Contains(change.Permission) || !cells.Add((change.RoleId, change.Permission)))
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

    public async Task<RoleChangeResult> ChangeRoleAsync(UserSession actor, string userId, string roleId, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(actor);
        while (true)
        {
            await using var work = await repository.BeginAdministrationAsync(token).ConfigureAwait(false);
            if (!await IsAdministratorAsync(work, actor, token).ConfigureAwait(false)) return RoleChangeResult.Forbidden;
            var user = await work.FindUserAsync(userId, token).ConfigureAwait(false);
            if (user is null || await work.FindRoleAsync(roleId, token).ConfigureAwait(false) is null) return RoleChangeResult.NotFound;
            var other = await work.AnyUserWithRoleAsync(InitialRoles.Administrator.Id, exceptUserId: userId, token).ConfigureAwait(false);
            if (!RoleRules.CanReassign(KindOf(user.RoleId), KindOf(roleId), other)) return RoleChangeResult.LastAdministrator;
            if (!await work.TryUpdateUserAsync(user with { RoleId = roleId }, token).ConfigureAwait(false)) continue;
            await work.CommitAsync(token).ConfigureAwait(false);
            return RoleChangeResult.Changed;
        }
    }

    public async Task<PasswordResetResult> ResetPasswordAsync(UserSession actor, string userId, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(actor);
        while (true)
        {
            await using var work = await repository.BeginAdministrationAsync(token).ConfigureAwait(false);
            if (!await IsAdministratorAsync(work, actor, token).ConfigureAwait(false) || actor.UserId == userId)
                return new PasswordResetResult.Forbidden();
            var target = await work.FindUserAsync(userId, token).ConfigureAwait(false);
            if (target is null) return new PasswordResetResult.NotFound();

            // 失敗回数とロックはそのままにし、仮パスワードにする（それまでのセッションは使えなくなる）
            var (password, reset) = WithTemporaryPassword(target);
            if (!await work.TryUpdateUserAsync(reset, token).ConfigureAwait(false)) continue;
            await work.CommitAsync(token).ConfigureAwait(false);
            return new PasswordResetResult.Issued(password);
        }
    }

    public async Task<IReadOnlyList<UserDetails>> ListAsync(DateTimeOffset now, CancellationToken token)
    {
        var users = await repository.ListUsersAsync(token).ConfigureAwait(false);
        return [.. users.Select(user =>
        {
            UserLock userLock = user.LockedUntilTicks > now.UtcTicks
                ? new LockedUntil(new DateTimeOffset(user.LockedUntilTicks, TimeSpan.Zero), user.LockGeneration.ToString(CultureInfo.InvariantCulture))
                : UserLock.None;
            var lastLogin = user.LastLoginTicks is long ticks ? new LoggedInAt(new DateTimeOffset(ticks, TimeSpan.Zero)) : LastLogin.Never;
            return new UserDetails(user.Id, user.RoleId, user.MustChangePassword, userLock, lastLogin);
        })];
    }

    public async Task<UnlockResult> UnlockAsync(UserSession actor, string userId, string lockToken, DateTimeOffset now, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(actor);
        while (true)
        {
            await using var work = await repository.BeginAdministrationAsync(token).ConfigureAwait(false);
            if (!await IsAdministratorAsync(work, actor, token).ConfigureAwait(false)) return UnlockResult.Forbidden;
            var user = await work.FindUserAsync(userId, token).ConfigureAwait(false);
            if (user is null) return UnlockResult.NotFound;

            // 画面で見たロック（世代）がまだ続いているときだけ解く。そのあとにかかった新しいロックは解かない
            var sameLock = long.TryParse(lockToken, NumberStyles.None, CultureInfo.InvariantCulture, out var generation)
                && user.LockGeneration == generation && user.LockedUntilTicks > now.UtcTicks;
            if (sameLock)
            {
                if (!await work.TryUpdateUserAsync(user with { LockedUntilTicks = 0 }, token).ConfigureAwait(false)) continue;
                await work.CommitAsync(token).ConfigureAwait(false);
                return UnlockResult.Unlocked;
            }

            return user.LockedUntilTicks > now.UtcTicks ? UnlockResult.LockChanged : UnlockResult.Unlocked;
        }
    }

    public async Task<UserLoginResult> LoginAsync(string userId, string password, DateTimeOffset now, int limit,
        TimeSpan lockDuration, CancellationToken token)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(lockDuration, TimeSpan.Zero);
        UserId id;
        try { id = new UserId(userId); }
        catch (ArgumentException) { return new UserLoginResult.Denied(); }

        while (true)
        {
            var user = await repository.FindUserAsync(id.Value, token).ConfigureAwait(false);
            if (user is null || password is null) return new UserLoginResult.Denied();
            if (now.UtcTicks < user.LockedUntilTicks) return new UserLoginResult.Locked();
            var matches = Verify(user, password);
            var state = new SetupLoginState(user.Failures, user.LockedUntilTicks);
            var (result, next) = state.Check(matches, now, limit, lockDuration);
            var recordLogin = matches && (user.LastLoginTicks is null || user.LastLoginTicks < now.UtcTicks);
            if (recordLogin || state != next)
            {
                var updated = WithLoginState(user, next, result) with { LastLoginTicks = recordLogin ? now.UtcTicks : user.LastLoginTicks };
                if (!await repository.TryUpdateUserAsync(updated, token).ConfigureAwait(false)) continue; // 同時に届いた試行を取りこぼさず、判断し直す
            }

            return result switch
            {
                SetupLoginResult.Allowed => new UserLoginResult.Accepted(SessionOf(user)),
                SetupLoginResult.Locked => new UserLoginResult.Locked(),
                SetupLoginResult.Denied => new UserLoginResult.Denied(),
                _ => throw new InvalidOperationException("未対応のログイン結果です。"),
            };
        }
    }

    public async Task<LoginSessionId> StartSessionAsync(string userId, DateTimeOffset now, CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);

        // ログアウトせずに閉じた端末のぶんを、ログインのたびにまとめて片付ける
        var expired = (await repository.ListSessionExpiriesAsync(token).ConfigureAwait(false))
            .Where(s => LoginSessions.IsExpired(s.LastSeenTicks, s.IdleTimeoutTicks, now))
            .Select(s => s.Id)
            .ToArray();
        await repository.DeleteSessionsAsync(expired, token).ConfigureAwait(false);

        var id = LoginSessions.NewId();
        await repository.AddSessionAsync(new StoredSession(id.Value, userId, now.UtcTicks), token).ConfigureAwait(false);
        return id;
    }

    public async Task<bool> IsSessionActiveAsync(LoginSessionId session, string userId, DateTimeOffset now, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(userId);
        var stored = await repository.FindSessionAsync(session.Value, token).ConfigureAwait(false);
        if (stored is null || stored.UserId != userId)
        {
            return false; // ログアウトした、片付けた、ほかの利用者のもの
        }

        if (LoginSessions.ShouldTouch(stored.LastSeenTicks, now))
        {
            await repository.TouchSessionAsync(stored.Id, now.UtcTicks, token).ConfigureAwait(false);
        }

        return true;
    }

    public Task EndSessionAsync(LoginSessionId session, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(session);
        return repository.DeleteSessionsAsync([session.Value], token);
    }

    public async Task<bool> IsCurrentAsync(UserSession session, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(session);
        var user = await repository.FindUserAsync(session.UserId, token).ConfigureAwait(false);
        return user is not null && SessionOf(user) == session;
    }

    public async Task<PasswordChangeResult> ChangeOwnPasswordAsync(UserSession session, string current, string password,
        int minimumLength, DateTimeOffset now, int limit, TimeSpan lockDuration, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(password);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(minimumLength);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(lockDuration, TimeSpan.Zero);
        while (true)
        {
            var user = await repository.FindUserAsync(session.UserId, token).ConfigureAwait(false);
            if (user is null || user.MustChangePassword || SessionOf(user) != session) return new PasswordChangeResult.Expired();
            if (now.UtcTicks < user.LockedUntilTicks) return new PasswordChangeResult.Locked();
            var (result, next) = new SetupLoginState(user.Failures, user.LockedUntilTicks).Check(Verify(user, current), now, limit, lockDuration);
            var updated = WithLoginState(user, next, result);
            PasswordChangeResult outcome;
            switch (result)
            {
                case SetupLoginResult.Locked: outcome = new PasswordChangeResult.Locked(); break;
                case SetupLoginResult.Denied: outcome = new PasswordChangeResult.Incorrect(); break;
                case SetupLoginResult.Allowed:
                    if (current == password) outcome = new PasswordChangeResult.Unchanged();
                    else if (new StringInfo(password).LengthInTextElements < minimumLength) outcome = new PasswordChangeResult.TooShort();
                    else
                    {
                        updated = updated with { PasswordHash = _hasher.HashPassword(user, password) };
                        outcome = new PasswordChangeResult.Changed(SessionOf(updated));
                    }

                    break;
                default: throw new InvalidOperationException("未対応のパスワード照合結果です。");
            }

            if (!await repository.TryUpdateUserAsync(updated, token).ConfigureAwait(false)) continue;
            return outcome;
        }
    }

    public async Task<PasswordChangeResult> ChangeInitialPasswordAsync(UserSession session, string password, int minimumLength, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(password);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(minimumLength);
        if (new StringInfo(password).LengthInTextElements < minimumLength) return new PasswordChangeResult.TooShort();
        while (true)
        {
            var user = await repository.FindUserAsync(session.UserId, token).ConfigureAwait(false);
            if (user is null || !user.MustChangePassword || SessionOf(user) != session) return new PasswordChangeResult.Expired();
            if (Verify(user, password)) return new PasswordChangeResult.Unchanged();

            var updated = user with { PasswordHash = _hasher.HashPassword(user, password), MustChangePassword = false };
            if (!await repository.TryUpdateUserAsync(updated, token).ConfigureAwait(false)) continue; // 読み直して、まだ同じ仮パスワードなら変える
            return new PasswordChangeResult.Changed(SessionOf(updated));
        }
    }

    /// <summary>セッションの持ち主が、今も管理者のロールを持ち、そのセッションが今も使えるか。</summary>
    private static async Task<bool> IsAdministratorAsync(IIdentityWork work, UserSession actor, CancellationToken token)
    {
        if (actor.MustChangePassword) return false;
        var caller = await work.FindUserAsync(actor.UserId, token).ConfigureAwait(false);
        return caller is not null && SessionOf(caller) == actor && RoleRules.CanManageUsers(KindOf(caller.RoleId));
    }

    private static RoleKind KindOf(string roleId) => roleId == InitialRoles.Administrator.Id ? RoleKind.Administrator : RoleKind.Editable;

    private static UserSession SessionOf(StoredUser user) => UserSessions.Of(user.Id, user.PasswordHash, user.MustChangePassword);

    private bool Verify(StoredUser user, string password) =>
        _hasher.VerifyHashedPassword(user, user.PasswordHash, password) != PasswordVerificationResult.Failed;

    /// <summary>ログインの失敗の数え方を移す。ロックがかかったら、ロックの世代を進める（画面で見たロックと見分けるため）。</summary>
    private static StoredUser WithLoginState(StoredUser user, SetupLoginState next, SetupLoginResult result) =>
        user with
        {
            Failures = next.Failures,
            LockedUntilTicks = next.LockedUntilTicks,
            LockGeneration = result == SetupLoginResult.Locked ? user.LockGeneration + 1 : user.LockGeneration,
        };

    /// <summary>新しい利用者（パスワードはまだない。<see cref="WithTemporaryPassword"/> で仮パスワードにする）。</summary>
    internal static StoredUser NewUser(string id, string roleId) =>
        new(id, roleId, PasswordHash: string.Empty, MustChangePassword: true, LastLoginTicks: null, Failures: 0, LockedUntilTicks: 0, LockGeneration: 0, Version: 0);

    /// <summary>仮パスワードを作り、その利用者を仮パスワード（次のログインで変えてもらう）にする。</summary>
    internal static (string Password, StoredUser User) WithTemporaryPassword(StoredUser user)
    {
        var password = Convert.ToBase64String(RandomNumberGenerator.GetBytes(24));
        return (password, user with { PasswordHash = new PasswordHasher<StoredUser>().HashPassword(user, password), MustChangePassword = true });
    }
}
