using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Identity.Contracts;
using FlowHub.BuildingBlocks;
using FlowHub.Notifications.Contracts;
using Microsoft.Extensions.Logging;

namespace FlowHub.Api.Composition;

/// <summary>
/// 後始末（イベントを届ける、画面へ様子を送る）の失敗を、ログと画面で知らせる（基本の原則5。docs/domain/system.md「応答時間」）。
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
        catch (Exception exception) when (FindDeliveryFailure(exception) is { } delivery)
        {
            // イベントを受けた処理の失敗：どの流れの、どの処理かを1つずつ知らせる。自動ではやり直さない（人が確かめて直す。基本の原則2・5）
            foreach (var failure in delivery.Failures)
            {
                LogHandlingFailed(logger, failure.Exception, failure.EventName, failure.HandlerName, failure.CorrelationId);
                await notices.PostAsync(
                    new("知らせを受けた処理に失敗しました", "Processing after a report failed"),
                    new($"流れ「{failure.CorrelationId}」で、知らせ（{failure.EventName}）を受けた処理（{failure.HandlerName}）に失敗しました。自動ではやり直しません。搬送の一覧と、消耗品やワークの所在を確かめて、直してください。くわしくはログを見てください。", $"In flow \"{failure.CorrelationId}\", the processing ({failure.HandlerName}) that received a report ({failure.EventName}) failed. It will not be retried automatically. Check the transport list and the locations of consumables and workpieces, and correct them. See the server log for details."),
                    NoticeAudience.Administrators,
                    CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch (Exception exception)
        {
            LogFailed(logger, exception);
            await notices.PostAsync(
                new("操作のあとの処理に失敗しました", "Processing after an operation failed"),
                new("操作や知らせは受け付けましたが、そのあとの処理（搬送を頼む、画面を新しくする、など）の途中で失敗しました。搬送の一覧と画面の様子を確かめてください。くわしくはログを見てください。", "The operation or report was accepted, but the processing after it (requesting a transport, updating the screen, and so on) failed partway. Check the transport list and the screens. See the server log for details."),
                NoticeAudience.Administrators,
                CancellationToken.None).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// タイマーの処理（交通整理の緊急停止・充電・待ちの輪の見張り、配車の受け渡しが終わらないかの確かめ）の失敗を、ログに残して画面で知らせる。
    /// イベントを受けた処理の失敗と同じに扱う：自動ではやり直さず、どの処理が失敗したかを知らせて、人が確かめて直す（基本の原則2・5）。
    /// 失敗したところまでの状態は戻さない。
    /// </summary>
    /// <param name="work">どの処理か（タイマーをかけたコンテキストが決めた、人が読む名前。流れの ID を含むことがある）。</param>
    public static async Task ReportTimerFailureAsync(string work, Exception exception, INoticeBoard notices, ILogger logger)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(work);
        ArgumentNullException.ThrowIfNull(exception);
        ArgumentNullException.ThrowIfNull(notices);
        ArgumentNullException.ThrowIfNull(logger);
        LogTimerFailed(logger, exception, work);
        await notices.PostAsync(
            new("タイマーの処理に失敗しました", "Timed processing failed"),
            new($"時間で動く処理（{work}）に失敗しました。自動ではやり直しません。搬送の一覧と、AGV の様子を確かめて、直してください。くわしくはログを見てください。", "Processing that runs on a timer failed. It will not be retried automatically. Check the transport list and the AGVs, and correct them. See the server log for details."),
            NoticeAudience.Administrators,
            CancellationToken.None).ConfigureAwait(false);
    }

    /// <summary>
    /// 配車が搬送を受け付けた（待ち行列に入れた）あとの、AGV の割り当ての失敗を、ログに残して画面（管理者）で知らせる。
    /// 受け付けたことは、頼んだ側へ成功として返している（同じものを2回頼ませないため。基本の原則3）。失敗したところまでの状態は戻さない。
    /// </summary>
    /// <param name="work">どの処理か（配車が決めた、人が読む名前。搬送の番号を含む）。</param>
    public static async Task ReportAssignmentFailureAsync(string work, Exception exception, INoticeBoard notices, ILogger logger)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(work);
        ArgumentNullException.ThrowIfNull(exception);
        ArgumentNullException.ThrowIfNull(notices);
        ArgumentNullException.ThrowIfNull(logger);
        LogAssignmentFailed(logger, exception, work);
        await notices.PostAsync(
            new("搬送の割り当てに失敗しました", "Transport assignment failed"),
            new($"{work}に失敗しました。搬送は受け付けてあり、割り当て待ちのままなら、AGV が空いたときなどに割り当てます。搬送の一覧と、AGV の様子を確かめてください。くわしくはログを見てください。", "Assigning an AGV to a transport failed. The transport was accepted; if it is still waiting for assignment, it will be assigned when, for example, an AGV becomes free. Check the transport list and the AGVs. See the server log for details."),
            NoticeAudience.Administrators,
            CancellationToken.None).ConfigureAwait(false);
    }

    /// <summary>イベントを届けたときの失敗を探す（ほかの失敗とまとめて包まれていても）。なければ null。</summary>
    private static EventDeliveryException? FindDeliveryFailure(Exception exception) =>
        exception switch
        {
            EventDeliveryException delivery when delivery.Failures.Count > 0 => delivery,
            AggregateException aggregate => aggregate.InnerExceptions.Select(FindDeliveryFailure).FirstOrDefault(found => found is not null),
            _ => null,
        };

    [LoggerMessage(Level = LogLevel.Error, Message = "操作のあとの処理（イベントを届ける、画面へ様子を送る）に失敗しました。")]
    private static partial void LogFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "知らせ {EventName} を受けた処理 {HandlerName} に失敗しました。自動ではやり直しません。CorrelationId={CorrelationId}")]
    private static partial void LogHandlingFailed(ILogger logger, Exception exception, string eventName, string handlerName, string correlationId);

    [LoggerMessage(Level = LogLevel.Error, Message = "タイマーの処理 {Work} に失敗しました。自動ではやり直しません。")]
    private static partial void LogTimerFailed(ILogger logger, Exception exception, string work);

    [LoggerMessage(Level = LogLevel.Error, Message = "{Work} に失敗しました。搬送は受け付けてあります。")]
    private static partial void LogAssignmentFailed(ILogger logger, Exception exception, string work);
}
