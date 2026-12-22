using FlowHub.Consumables.Application;
using FlowHub.Dispatching.Application;
using FlowHub.Notifications.Contracts;
using FlowHub.Traffic.Application;
using Microsoft.Extensions.Logging;

namespace FlowHub.Api.Composition;

/// <summary>
/// 頼まれずに裏で動く処理（タイマー、上位への報告、仮の上位の頼み、受け付けたあとの割り当て）に、組み立てがあとからつなぐもの。
/// 裏で動く部品が増えたら、<see cref="AttachTo"/> に足す（つなぎ忘れると、イベントが届かず、失敗もだれにも知らされない）。
/// </summary>
/// <param name="AfterWork">処理のあとの後始末（たまったイベントを届け、画面へ様子を送る）。</param>
/// <param name="TimerFailed">タイマーの処理の失敗を知らせる（自動ではやり直さない）。</param>
/// <param name="AssignmentFailed">配車が搬送を受け付けたあとの、割り当ての失敗を知らせる（頼んだ側へは、受け付けたことを成功として返す）。</param>
internal sealed record BackgroundWork(
    Func<CancellationToken, Task> AfterWork,
    Func<string, Exception, Task> TimerFailed,
    Func<string, Exception, Task> AssignmentFailed)
{
    /// <summary>失敗を、ログと画面で知らせるもの（イベントを受けた処理の失敗と同じ扱い）。</summary>
    public static BackgroundWork ReportingTo(INoticeBoard notices, ILogger logger, Func<CancellationToken, Task> afterWork) => new(
        afterWork,
        (work, exception) => AfterWorkFailures.ReportTimerFailureAsync(work, exception, notices, logger),
        (work, exception) => AfterWorkFailures.ReportAssignmentFailureAsync(work, exception, notices, logger));

    /// <summary>裏で動く処理を持つ部品すべてにつなぐ（組み立て終えたときに、1回だけ呼ぶ）。</summary>
    /// <param name="hostReporting">上位への報告の帳面（上位とつなぐ窓口がなければ null）。</param>
    public void AttachTo(
        TrafficService traffic,
        DispatchingService dispatching,
        ConsumablesService consumables,
        HostReporting? hostReporting,
        WorkHostLinkPart workHostLink,
        ConsumableHostLinkPart consumableHostLink)
    {
        // 緊急停止が長引いたときの立て直しなど
        traffic.AttachAfterBackgroundWork(AfterWork);
        traffic.AttachTimerFailures(TimerFailed);

        // 受け渡しが終わらないかの確かめと、受け付けたあとの割り当て
        dispatching.AttachAfterBackgroundWork(AfterWork);
        dispatching.AttachTimerFailures(TimerFailed);
        dispatching.AttachAssignmentFailures(AssignmentFailed);

        // プレートの応答待ち、補充の待ち
        consumables.AttachAfterBackgroundWork(AfterWork);
        consumables.AttachTimerFailures(TimerFailed);

        // 上位への報告（送れなくなったことなどの知らせを届ける）と、上位との連携の窓口
        hostReporting?.Channel.AttachAfterBackgroundWork(AfterWork);
        workHostLink.Attach(this);
        consumableHostLink.Attach(this);
    }
}
