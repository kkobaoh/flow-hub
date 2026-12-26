using FlowHub.Identity.Contracts;
using FlowHub.Map.Contracts;
using FlowHub.Notifications.Contracts;
using Microsoft.Extensions.Logging;

namespace FlowHub.Api.Composition;

/// <summary>
/// 起動のときに読み直した版のマップが、今の検証の決まりに合わないことを、ログと画面で知らせる（基本の原則5）。
/// 合わないあいだ、配車は運転をスタートさせない。マップの編集で直して公開し直すと、スタートできる（docs/domain/traffic.md「パネルとマップ」。2026-12-09 に決定）。
/// </summary>
internal static partial class OutdatedMapWarning
{
    /// <param name="version">今の版の番号。</param>
    /// <param name="problems">今の検証の決まりに合わないところ（なければ、何も知らせない）。</param>
    public static async Task WarnAsync(int version, IReadOnlyList<MapValidationError> problems, INoticeBoard notices, ILogger logger, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(problems);
        ArgumentNullException.ThrowIfNull(notices);
        if (problems.Count == 0)
        {
            return;
        }

        var joined = string.Join(" / ", problems.Select(p => p.Message));
        LogOutdated(logger, version, joined);
        await notices.PostAsync(
            new("公開中のマップが、今の決まりに合いません", "The published map does not meet the current rules"),
            new($"マップの版 {version} に、今の検証の決まりに合わないところがあります（{joined}）。運転はスタートできません。マップの編集で直して、公開し直してください。", $"Map version {version} does not meet the current validation rules ({string.Join(" / ", problems.Select(p => p.EnglishMessage))}). Operation cannot be started. Correct it in map editing and publish it again."),
            NoticeAudience.WithPermission(PermissionName.ViewMap), cancellationToken).ConfigureAwait(false);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "マップの版 {Version} が、今の検証の決まりに合いません（{Problems}）。直して公開し直すまで、運転をスタートさせません。")]
    private static partial void LogOutdated(ILogger logger, int version, string problems);
}
