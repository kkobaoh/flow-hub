using FlowHub.Notifications.Contracts;
using Microsoft.Extensions.Logging;

namespace FlowHub.Api.Composition;

/// <summary>
/// 後始末（イベントを届ける、画面へ様子を送る）の失敗を、ログと画面で知らせる（基本の原則5。docs/domain.md「応答時間」）。
/// 画面の操作は結果を先に返すので、ここで知らせないと、続きの処理の失敗がログにしか残らない。
/// </summary>
internal static partial class AfterWorkFailures
{
    /// <summary>
    /// 後始末を行い、失敗したら、ログに残して画面で知らせる（例外は外へ出さない）。失敗したところまでの状態は戻さない
    /// （届け終えたイベントの結果はそのまま。失敗した処理は、次の判断のやり直しでもう一度試される）。止めるように頼まれたときは、外へ出す。
    /// </summary>
    public static async Task RunAsync(Func<CancellationToken, Task> afterWork, INoticeBoard notices, ILogger logger, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(afterWork);
        ArgumentNullException.ThrowIfNull(notices);
        ArgumentNullException.ThrowIfNull(logger);
        try
        {
            await afterWork(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            LogFailed(logger, exception);
            await notices.PostAsync(
                "操作のあとの処理に失敗しました",
                "操作や知らせは受け付けましたが、そのあとの処理（搬送を頼む、画面を新しくする、など）の途中で失敗しました。搬送の一覧と画面の様子を確かめてください。くわしくはログを見てください。",
                NoticeAudience.WithPermission("viewTransports"),
                CancellationToken.None).ConfigureAwait(false);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "操作のあとの処理（イベントを届ける、画面へ様子を送る）に失敗しました。")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}
