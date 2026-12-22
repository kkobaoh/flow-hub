using System.Globalization;
using FlowHub.Identity.Contracts;
using FlowHub.Identity.Domain;
using static FlowHub.Identity.Application.Credentials;

namespace FlowHub.Identity.Application;

/// <summary>
/// 本人がパスワードを変える（ログインしたあとに変える、仮パスワードから変える）。
/// 利用者を書き換えるときに、読んだあとにほかで書き換わっていたら、読み直して判断し直す。
/// </summary>
internal sealed class PasswordChanges(IIdentityRepository repository)
{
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
            var (result, next) = new LoginAttempts(user.Failures, user.LockedUntilTicks).Check(Verify(user, current), now, limit, lockDuration);
            var updated = WithLoginState(user, next, result);
            PasswordChangeResult outcome;
            switch (result)
            {
                case LoginAttemptResult.Locked: outcome = new PasswordChangeResult.Locked(); break;
                case LoginAttemptResult.Denied: outcome = new PasswordChangeResult.Incorrect(); break;
                case LoginAttemptResult.Allowed:
                    if (current == password) outcome = new PasswordChangeResult.Unchanged();
                    else if (new StringInfo(password).LengthInTextElements < minimumLength) outcome = new PasswordChangeResult.TooShort();
                    else
                    {
                        updated = updated with { PasswordHash = Hash(user, password) };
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

            var updated = user with { PasswordHash = Hash(user, password), MustChangePassword = false };
            if (!await repository.TryUpdateUserAsync(updated, token).ConfigureAwait(false)) continue; // 読み直して、まだ同じ仮パスワードなら変える
            return new PasswordChangeResult.Changed(SessionOf(updated));
        }
    }
}
