using FlowHub.Identity.Contracts;
using FlowHub.Identity.Domain;

namespace FlowHub.Identity.Application;

/// <summary>
/// 最初の管理者を作るときの決まりごと（初期設定のログインの失敗の数え方と、最初の管理者の作成）。
/// </summary>
internal sealed class FirstAdministratorService(IIdentityStore store) : IFirstAdministrator
{
    public async Task<SetupLoginResult> CheckLoginAsync(bool matches, DateTimeOffset now, int failureLimit,
        TimeSpan lockDuration, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(failureLimit);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(lockDuration, TimeSpan.Zero);
        while (true)
        {
            if (await store.IsSetupCompleteAsync(cancellationToken).ConfigureAwait(false))
            {
                return SetupLoginResult.Completed;
            }

            var stored = await store.ReadSetupLoginAsync(cancellationToken).ConfigureAwait(false);
            var (result, next) = stored.State.Check(matches, now, failureLimit, lockDuration);
            if (next == stored.State || await store.TrySaveSetupLoginAsync(next, stored.Version, cancellationToken).ConfigureAwait(false))
            {
                return result;
            }

            // 同時に届いた試行を取りこぼさず、新しい失敗回数と期限で判断し直す
        }
    }

    public Task<bool> IsSetupCompleteAsync(CancellationToken cancellationToken) => store.IsSetupCompleteAsync(cancellationToken);

    /// <exception cref="ArgumentException">ID が空か、初期設定専用の setup のとき。</exception>
    public async Task<FirstAdministratorResult> CreateAsync(string userId, CancellationToken cancellationToken)
    {
        var id = new UserId(userId);
        if (await store.IsSetupCompleteAsync(cancellationToken).ConfigureAwait(false))
        {
            return new FirstAdministratorResult.AlreadyCompleted();
        }

        var (password, administrator) = UserLoginService.WithTemporaryPassword(UserLoginService.NewUser(id.Value, InitialRoles.Administrator.Id));
        return await store.TryCompleteSetupAsync(administrator, cancellationToken).ConfigureAwait(false)
            ? new FirstAdministratorResult.Created(password)
            : new FirstAdministratorResult.AlreadyCompleted();
    }
}

/// <summary>ロールの一覧（管理者のロールは、固定のロールとして出す）。</summary>
internal sealed class RoleDirectoryService(IIdentityStore store) : IRoleDirectory
{
    public async Task<IReadOnlyList<RoleDetails>> ListAsync(CancellationToken token)
    {
        var roles = await store.ListRolesAsync(token).ConfigureAwait(false);
        return [.. roles.Select(role => new RoleDetails(role.Id, role.Name, role.Id == InitialRoles.Administrator.Id,
            role.IsDefault, TimeSpan.FromTicks(role.IdleTimeoutTicks), role.Permissions))];
    }
}
