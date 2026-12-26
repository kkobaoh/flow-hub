using FlowHub.Identity.Contracts;
using FlowHub.Identity.Domain;
using static FlowHub.Identity.Application.Credentials;

namespace FlowHub.Identity.Application;

/// <summary>
/// ログインと、ログインしたあとのセッション（本人の確かめ、ログインしておける時間、端末ごとのセッションの始まりと終わり）。
/// 利用者を書き換えるときに、読んだあとにほかで書き換わっていたら、はじめから判断し直す。
/// </summary>
internal sealed class UserAuthentication(IIdentityRepository repository)
{
    public async Task<CurrentAccount?> GetCurrentAccountAsync(UserSession session, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(session);
        var account = await repository.FindAccountAsync(session.UserId, token).ConfigureAwait(false);
        return account is not null && !account.User.MustChangePassword && SessionOf(account.User) == session
            ? new CurrentAccount(session.UserId, account.RoleName, account.Permissions, account.User.Language)
            : null;
    }

    public async Task<ChooseLanguageResult> ChooseLanguageAsync(UserSession session, DisplayLanguage language, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(session);
        while (true)
        {
            var user = await repository.FindUserAsync(session.UserId, token).ConfigureAwait(false);
            if (user is null || SessionOf(user) != session) return ChooseLanguageResult.Expired;
            if (user.Language == language || await repository.TryUpdateUserAsync(user with { Language = language }, token).ConfigureAwait(false))
                return ChooseLanguageResult.Chosen;
        }
    }

    public async Task<TimeSpan> GetIdleTimeoutAsync(string userId, CancellationToken token) =>
        TimeSpan.FromTicks(await repository.IdleTimeoutTicksAsync(userId, token).ConfigureAwait(false));

    public async Task<UserLoginResult> LoginAsync(string userId, string password, DateTimeOffset now, int limit,
        TimeSpan lockDuration, CancellationToken token)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(lockDuration, TimeSpan.Zero);
        if (!UserId.TryCreate(userId, out var id)) return new UserLoginResult.Denied();

        while (true)
        {
            var user = await repository.FindUserAsync(id.Value, token).ConfigureAwait(false);
            if (user is null || password is null) return new UserLoginResult.Denied();
            if (now.UtcTicks < user.LockedUntilTicks) return new UserLoginResult.Locked();
            var matches = Verify(user, password);
            var state = new LoginAttempts(user.Failures, user.LockedUntilTicks);
            var (result, next) = state.Check(matches, now, limit, lockDuration);
            var recordLogin = matches && (user.LastLoginTicks is null || user.LastLoginTicks < now.UtcTicks);
            if (recordLogin || state != next)
            {
                var updated = WithLoginState(user, next, result) with { LastLoginTicks = recordLogin ? now.UtcTicks : user.LastLoginTicks };
                if (!await repository.TryUpdateUserAsync(updated, token).ConfigureAwait(false)) continue; // 同時に届いた試行を取りこぼさず、判断し直す
            }

            return result switch
            {
                LoginAttemptResult.Allowed => new UserLoginResult.Accepted(SessionOf(user)),
                LoginAttemptResult.Locked => new UserLoginResult.Locked(),
                LoginAttemptResult.Denied => new UserLoginResult.Denied(),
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
}
