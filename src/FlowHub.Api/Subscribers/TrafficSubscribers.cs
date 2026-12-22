using FlowHub.Identity.Contracts;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Notifications.Contracts;
using FlowHub.Traffic.Contracts;

namespace FlowHub.Api;

// 交通整理（FlowHub.Traffic）のイベントの購読者。登録は Subscriptions.cs の ApiSubscriptions.Register に書く。

/// <summary>未登録の AGV が初めて GET してきたので、種類を決めないまま登録した。画面で知らせ、AGV の登録の様子を読み直す。</summary>
internal sealed partial class AgvAutoRegisteredNotifier(ILogger<AgvAutoRegisteredNotifier> logger, INoticeBoard notices, Func<CancellationToken, Task> reloadFleet) : IEventSubscriber<AgvAutoRegistered>
{
    public async Task HandleAsync(AgvAutoRegistered integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        Log(logger, integrationEvent.Agv, m.EventId, m.CorrelationId, m.CausationId);

        await notices.PostAsync(
            "AGV を登録しました",
            $"{integrationEvent.Agv} から初めて通信があったので、登録しました。AGV と AGV の種類の登録の画面で、種類とキャリアの種類を入れてください。入れるまでは動かしません。",
            NoticeAudience.WithPermission(PermissionName.ViewAgvs), cancellationToken).ConfigureAwait(false);
        await reloadFleet(cancellationToken).ConfigureAwait(false);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "{Agv} から初めて通信があったので、種類を決めないまま登録しました。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, AgvSerialNumber agv, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>マニュアルで並べた1つずつの動作を、予約が取れずに止めて捨てた。</summary>
internal sealed partial class ManualStepsDroppedNotifier(ILogger<ManualStepsDroppedNotifier> logger, INoticeBoard notices) : IEventSubscriber<ManualStepsDropped>
{
    public Task HandleAsync(ManualStepsDropped integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        Log(logger, integrationEvent.Agv.ToString(), m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostAsync(
            "マニュアルの動作を途中で止めました",
            $"{integrationEvent.Agv} は、マニュアルで並べた動作の予約が取れなかったので、そこで止めて残りを捨てました。",
            NoticeAudience.WithPermission(PermissionName.ViewMap), cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Agv} はマニュアルで並べた動作の予約が取れなかったので、そこで止めて残りを捨てました。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string agv, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>AGV が、充電ピンのあるパネルに止まって決まった時間たっても充電していない（docs/domain/dispatching.md「充電しているかの見分け方」）。</summary>
internal sealed partial class AgvChargingFailedNotifier(ILogger<AgvChargingFailedNotifier> logger, INoticeBoard notices) : IEventSubscriber<AgvChargingFailed>
{
    public Task HandleAsync(AgvChargingFailed integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        Log(logger, integrationEvent.Agv.ToString(), integrationEvent.Panel.ToString(), m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostAsync(
            "充電できていません",
            $"{integrationEvent.Agv} は、充電ピンのあるパネル {integrationEvent.Panel} に止まっていますが、充電できていません。充電ピンと AGV を確かめてください。",
            NoticeAudience.WithPermission(PermissionName.ViewMap), cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Agv} は、充電ピンのあるパネル {Panel} に止まっていますが、充電できていません。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string agv, string panel, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>AGV から決めた時間 GET も通知も来ない（通信が切れているおそれ。docs/domain/traffic.md「AGV との通信」）。</summary>
internal sealed partial class AgvContactLostNotifier(ILogger<AgvContactLostNotifier> logger, INoticeBoard notices) : IEventSubscriber<AgvContactLost>
{
    public Task HandleAsync(AgvContactLost integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        Log(logger, integrationEvent.Agv.ToString(), integrationEvent.LastContactAt.ToString("O", System.Globalization.CultureInfo.InvariantCulture), m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostAsync(
            "AGV との通信が切れているおそれがあります",
            $"{integrationEvent.Agv} から GET も通知も来なくなりました。通信が切れているおそれがあるので、新しい搬送は割り当てません（予約と今の搬送はそのままです）。AGV の電源と通信を確かめてください。",
            NoticeAudience.WithPermission(PermissionName.ViewMap), cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Agv} から、{LastContactAt} を最後に GET も通知も来ていません（通信が切れているおそれ。新しい搬送の割り当ての候補から外します）。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string agv, string lastContactAt, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>
/// AGV からの通知を無視した。ログに残し、意味のわからない通知と予期しない通知は、画面でも警告する（重複、古い通知、異常のときの食い違いは、ログだけ）。
/// </summary>
internal sealed partial class AgvReportIgnoredNotifier(ILogger<AgvReportIgnoredNotifier> logger, INoticeBoard notices) : IEventSubscriber<AgvReportIgnored>
{
    public Task HandleAsync(AgvReportIgnored integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        var agv = integrationEvent.Agv.ToString();
        var report = NameOf(integrationEvent.Report);
        switch (integrationEvent.Reason)
        {
            case IgnoredReportReason.Meaningless:
                LogWarning(logger, agv, report, integrationEvent.Number, "意味のわからない通知（送っていない番号など）", m.EventId, m.CorrelationId, m.CausationId);
                return notices.PostAsync(
                    "意味のわからない通知を受け付けませんでした",
                    $"{agv} から {report}（番号 {integrationEvent.Number}）の通知が届きましたが、送っていない番号などのため受け付けませんでした。",
                    NoticeAudience.WithPermission(PermissionName.ViewMap), cancellationToken);
            case IgnoredReportReason.Unexpected:
                LogWarning(logger, agv, report, integrationEvent.Number, "予期しない通知", m.EventId, m.CorrelationId, m.CausationId);
                return notices.PostAsync(
                    "予期しない通知を無視しました",
                    $"{agv} から {report}（番号 {integrationEvent.Number}）の通知が届きましたが、その指示を出していないので無視しました。",
                    NoticeAudience.WithPermission(PermissionName.ViewMap), cancellationToken);
            case IgnoredReportReason.Duplicate:
                LogInformation(logger, agv, report, integrationEvent.Number, "重複して届いた通知", m.EventId, m.CorrelationId, m.CausationId);
                return Task.CompletedTask;
            case IgnoredReportReason.Stale:
                LogInformation(
                    logger,
                    agv,
                    report,
                    integrationEvent.Number,
                    integrationEvent.Report is AgvReportKind.Error or AgvReportKind.Battery
                        ? "古い通知（連番が、すでに受けた通知より古い。エラーは、アラームクリア・位置リセットの完了より前に送られたもの）"
                        : "古い通知（位置リセットで捨てた指示への通知）",
                    m.EventId,
                    m.CorrelationId,
                    m.CausationId);
                return Task.CompletedTask;
            case IgnoredReportReason.InError:
                LogInformation(logger, agv, report, integrationEvent.Number, "異常のときに届いた、中身の合わない通知", m.EventId, m.CorrelationId, m.CausationId);
                return Task.CompletedTask;
            case IgnoredReportReason.Detached:
                LogInformation(logger, agv, report, integrationEvent.Number, "切り離し中の AGV からの通知（マップの上にいないので、状態を変えない）", m.EventId, m.CorrelationId, m.CausationId);
                return Task.CompletedTask;
            default:
                throw new InvalidOperationException($"想定していない無視の理由です：{integrationEvent.Reason}");
        }
    }

    private static string NameOf(AgvReportKind report) => report switch
    {
        AgvReportKind.Moved => "移動の完了",
        AgvReportKind.Rotated => "回転の完了",
        AgvReportKind.CarrierLowered => "キャリアが下がった",
        AgvReportKind.CarrierRaised => "キャリアが上がった",
        AgvReportKind.CarrierHeightMeasured => "キャリアの高さの測定",
        AgvReportKind.AlarmCleared => "アラームクリアの完了",
        AgvReportKind.PositionResetCompleted => "位置リセットの完了",
        AgvReportKind.Error => "エラー（番号は通知の連番）",
        AgvReportKind.Battery => "充電残量（番号は通知の連番）",
        _ => throw new InvalidOperationException($"想定していない通知の種類です：{report}"),
    };

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Agv} からの {Report}（番号 {Number}）の通知を無視しました。理由：{Reason}。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void LogWarning(ILogger logger, string agv, string report, long number, string reason, Guid eventId, string correlationId, Guid? causationId);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Agv} からの {Report}（番号 {Number}）の通知を無視しました。理由：{Reason}。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void LogInformation(ILogger logger, string agv, string report, long number, string reason, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>AGV が「異常」になった（位置リセットが要る）。</summary>
internal sealed partial class AgvFaultedNotifier(ILogger<AgvFaultedNotifier> logger, INoticeBoard notices) : IEventSubscriber<AgvFaulted>
{
    public Task HandleAsync(AgvFaulted integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        Log(logger, integrationEvent.Agv.ToString(), m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostAsync(
            "AGV が異常になりました",
            $"{integrationEvent.Agv} は、位置がずれたおそれがあるので止めています。予約はそのまま保っています。AGV の位置を確かめて、位置リセットをしてください。",
            NoticeAudience.WithPermission(PermissionName.ViewMap), cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Agv} が異常になりました（位置リセットが要ります）。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string agv, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>
/// GET の「前回受け取った番号」に、まだ渡していない番号が載ってきたので、その次から番号を数え直した（DB を戻したときなど。docs/domain/traffic.md「コマンドの番号」）。
/// </summary>
internal sealed partial class AgvCommandNumbersRecountedNotifier(ILogger<AgvCommandNumbersRecountedNotifier> logger, INoticeBoard notices) : IEventSubscriber<AgvCommandNumbersRecounted>
{
    public Task HandleAsync(AgvCommandNumbersRecounted integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        var agv = integrationEvent.Agv.ToString();
        Log(logger, agv, integrationEvent.LastReceived, integrationEvent.LastIssued, m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostAsync(
            "コマンドの番号を数え直しました",
            $"{agv} から、まだ渡していない番号 {integrationEvent.LastReceived} まで受け取ったと届きました（今の番号は {integrationEvent.LastIssued}）。番号を {integrationEvent.LastReceived + 1} から数え直します。DB を戻したときなどに起きます。AGV の動きを確かめてください。",
            NoticeAudience.WithPermission(PermissionName.ViewMap), cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Agv} から、まだ渡していない番号 {LastReceived} まで受け取ったと届いたので（今の番号は {LastIssued}）、その次から番号を数え直しました。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string agv, long lastReceived, long lastIssued, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>待ちの輪（AGV が互いを待って動けない）が続いたので、全台の計画を立て直した。</summary>
internal sealed partial class WaitCycleDetectedNotifier(ILogger<WaitCycleDetectedNotifier> logger, INoticeBoard notices) : IEventSubscriber<WaitCycleDetected>
{
    public Task HandleAsync(WaitCycleDetected integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        var agvs = string.Join("、", integrationEvent.Agvs);
        Log(logger, agvs, m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostAsync(
            "AGV が互いを待って動けません",
            $"{agvs} が互いを待って動けなくなっていたので、全台の計画を立て直しました。解けなければ、1台を待機パネルへ逃がします。",
            NoticeAudience.WithPermission(PermissionName.ViewMap), cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "待ちの輪が続いたので、全台の計画を立て直しました：{Agvs}。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string agvs, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>待ちの輪を解くために、AGV を待機パネルへ逃がした（着いたら、もとの行き先へ向かう）。</summary>
internal sealed partial class AgvEscapedNotifier(ILogger<AgvEscapedNotifier> logger, INoticeBoard notices) : IEventSubscriber<AgvEscaped>
{
    public Task HandleAsync(AgvEscaped integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        Log(logger, integrationEvent.Agv.ToString(), integrationEvent.Standby.ToString(), integrationEvent.Reason, m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostAsync(
            "AGV を待機パネルへ逃がしました",
            $"待ちの輪を解くために、{integrationEvent.Agv} を待機パネル {integrationEvent.Standby} へ逃がしました。着いたら、もとの行き先へ向かいます。{integrationEvent.Reason}",
            NoticeAudience.WithPermission(PermissionName.ViewMap), cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "待ちの輪を解くために、{Agv} を待機パネル {Standby} へ逃がしました。理由：{Reason} EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string agv, string standby, string reason, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>
/// 全台の計画で、互いを塞いで行けない AGV の1台を、待機パネルに寄り道させた。ふつうの計画のうちなので、画面では知らせず、選んだ理由をログに残す（基本の原則5）。
/// </summary>
internal sealed partial class AgvDetouredLogger(ILogger<AgvDetouredLogger> logger) : IEventSubscriber<AgvDetoured>
{
    public Task HandleAsync(AgvDetoured integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        Log(logger, integrationEvent.Agv.Value, integrationEvent.Standby.Value, integrationEvent.Reason, m.EventId, m.CorrelationId, m.CausationId);
        return Task.CompletedTask;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "{Agv} を、待機パネル {Standby} に寄り道させてから行き先へ向かわせます。選んだわけ：{Reason} EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string agv, string standby, string reason, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>待ちの輪の中のどの AGV も、待機パネルへ逃がせない。</summary>
internal sealed partial class EscapeImpossibleNotifier(ILogger<EscapeImpossibleNotifier> logger, INoticeBoard notices) : IEventSubscriber<EscapeImpossible>
{
    public Task HandleAsync(EscapeImpossible integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        var agvs = string.Join("、", integrationEvent.Agvs);
        var gaveUp = string.Join("、", integrationEvent.GaveUp);
        Log(logger, agvs, gaveUp, m.EventId, m.CorrelationId, m.CausationId);
        var why = integrationEvent.GaveUp.Count == 0
            ? "空いた待機パネルまでの予約が取れないので、どの AGV も逃がせません"
            : $"{gaveUp} は、待機パネルへ何度逃がしてもまた塞がるので、もう逃がしません（ほかに逃がせる AGV もありません）";
        return notices.PostAsync(
            "待ちの輪を解けません",
            $"{agvs} が互いを待って動けませんが、{why}。人の操作が要ります（どれかの行き先を変える、搬送を取りやめるなど）。決まった時間ごとに、計画の立て直しは試し直します。",
            NoticeAudience.WithPermission(PermissionName.ViewMap), cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "待ちの輪の中のどの AGV も、待機パネルへ逃がせません：{Agvs}。上限まで逃がした AGV：{GaveUp}。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string agvs, string gaveUp, Guid eventId, string correlationId, Guid? causationId);
}
