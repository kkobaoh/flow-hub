using FlowHub.Dispatching.Application;
using FlowHub.Identity.Contracts;
using FlowHub.Notifications.Contracts;
using Microsoft.Extensions.Logging;

namespace FlowHub.Api.Composition;

/// <summary>
/// 起動したときにスタートする設定（<c>System:StartOnLaunch</c>）で、運転状態をスタートにする。
/// マップが公開されていなくて断られたら、スタートせず、そのことをログと画面で知らせる（基本の原則5。docs/domain/system.md「外部とのやり取りと、再起動の決まり」）。
/// </summary>
internal static partial class LaunchStart
{
    public static async Task StartAsync(DispatchingService dispatching, INoticeBoard notices, ILogger logger, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(dispatching);
        ArgumentNullException.ThrowIfNull(notices);
        switch (await dispatching.StartAsync(cancellationToken).ConfigureAwait(false))
        {
            case OperationStartResult.Accepted:
                break;
            case OperationStartResult.MapNeedsRepublish:
                break; // 今の版が今の決まりに合わないことは、起動のときに OutdatedMapWarning が知らせている
            case OperationStartResult.MapNotPublished:
                LogMapNotPublished(logger);
                await notices.PostAsync(
                    new("マップを公開してください", "Publish a map"),
                    new("起動したときにスタートする設定ですが、マップがまだ公開されていないので、スタートしていません。マップの編集で公開してからスタートしてください。", "The system is set to start when launched, but no map has been published yet, so it was not started. Publish a map in map editing, then start the system."),
                    NoticeAudience.WithPermission(PermissionName.ViewMap), cancellationToken).ConfigureAwait(false);
                break;
            case OperationStartResult.MapPublishing:
                throw new InvalidOperationException("起動の途中に、マップの公開が始まっています。");
            default:
                throw new InvalidOperationException("未対応の運転開始結果です。");
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "起動したときにスタートする設定ですが、マップがまだ公開されていないので、スタートしていません（停止のまま）。")]
    private static partial void LogMapNotPublished(ILogger logger);
}
