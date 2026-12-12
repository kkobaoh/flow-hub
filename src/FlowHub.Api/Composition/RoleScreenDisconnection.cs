using FlowHub.Api.Composition.Screens;
using FlowHub.Identity.Contracts;
using FlowHub.Notifications.Contracts;
using Microsoft.Extensions.Logging;

namespace FlowHub.Api.Composition;

/// <summary>
/// ロールを保存したあとに、そのロールを持つ利用者の画面とのつながりを切る。画面はつなぎ直して、パーミッションを読み直す
/// （古い様子を「今」として出し続けないため。docs/screens.md「共通の認可規則」）。
/// </summary>
internal static partial class RoleScreenDisconnection
{
    /// <param name="listUsers">利用者の一覧を読む（だれがそのロールを持つかを決めるため）。</param>
    public static async Task DisconnectRolesAsync(
        Func<CancellationToken, Task<IReadOnlyList<UserDetails>>> listUsers,
        ScreenConnections screens,
        IReadOnlyCollection<string> roleIds,
        INoticeBoard notices,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(listUsers);
        ArgumentNullException.ThrowIfNull(screens);
        ArgumentNullException.ThrowIfNull(roleIds);
        ArgumentNullException.ThrowIfNull(notices);
        ArgumentNullException.ThrowIfNull(logger);
        IReadOnlyList<UserDetails> users;
        try
        {
            users = await listUsers(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is InvalidOperationException or System.Data.Common.DbException or Microsoft.EntityFrameworkCore.DbUpdateException)
        {
            // 保存は済んでいるので、保存した結果は変えない（戻さない）。つながりは切らないまま、ログと画面で知らせる（基本の原則5。2026-12-12 に決定）
            var roles = string.Join("、", roleIds);
            LogDisconnectFailed(logger, exception, roles);
            await notices.PostAsync(
                "画面とのつながりを切れませんでした",
                $"ロール（{roles}）の保存は済みましたが、利用者の一覧を読めなかったので、そのロールを持つ人の画面とのつながりを切れませんでした。その人の画面は、つなぎ直すまで前のパーミッションのままです。画面を開き直してもらってください。続くときは、DB の様子とログを確かめてください。",
                NoticeAudience.Administrators,
                CancellationToken.None).ConfigureAwait(false);
            return;
        }

        screens.Disconnect(users.Where(u => roleIds.Contains(u.Role)).Select(u => u.Id).ToHashSet(StringComparer.Ordinal));
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "ロール {Roles} の保存は済みましたが、利用者の一覧を読めなかったので、そのロールを持つ人の画面とのつながりを切れませんでした。")]
    private static partial void LogDisconnectFailed(ILogger logger, Exception exception, string roles);
}
