using System.Globalization;
using FlowHub.Identity.Contracts;
using FlowHub.Identity.Domain;
using static FlowHub.Identity.Application.Administration;

namespace FlowHub.Identity.Application;

/// <summary>
/// 利用者の管理（加える、ロールを変える、仮パスワードにする、一覧、ロックを解く）。
/// 書き換えは、管理者のロールを押さえた作業（1つのトランザクション）の中で、管理者か確かめてから行う。
/// 読んだあとにほかで書き換わっていたら（ログインの失敗の数え直しなど）、操作をはじめからやり直す。
/// </summary>
internal sealed class UserAdministration(IIdentityRepository repository)
{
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
        var (password, user) = Credentials.WithTemporaryPassword(Credentials.NewUser(id.Value, roleId));
        if (!await work.TryAddUserAsync(user, token).ConfigureAwait(false)) return new AddUserResult.Duplicate();
        await work.CommitAsync(token).ConfigureAwait(false);
        return new AddUserResult.Created(password);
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
            var (password, reset) = Credentials.WithTemporaryPassword(target);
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
}
