using FlowHub.Identity.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.WorkPlanning.Contracts;
using FlowHub.Works.Contracts;
using FlowHub.BuildingBlocks;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Consumables;
using FlowHub.Consumables.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Notifications;
using FlowHub.Notifications.Contracts;
using FlowHub.Traffic;
using FlowHub.ToolPlanning.Contracts;
using FlowHub.Traffic.Contracts;
using Microsoft.Extensions.Logging;

namespace FlowHub.Api;

/// <summary>
/// 組み立て（FlowHub.Api）が購読するイベントの一覧。購読は、ここにだけ明示的に書く。
/// </summary>
/// <remarks>
/// 「ログに残して画面で知らせる」と決まっているイベントを、ログに残し、画面のメッセージ（<see cref="INoticeBoard"/>）に残す。
/// 画面へ送るのは、処理のあとの後始末（FlowHubSystem.AfterWorkAsync）で、イベントを届けたあとに行う。
/// </remarks>
internal static class ApiSubscriptions
{
    public static void Register(EventSubscriptions subscriptions, ILoggerFactory loggerFactory, INoticeBoard notices, Func<CancellationToken, Task> reloadFleet)
    {
        ArgumentNullException.ThrowIfNull(reloadFleet);
        ArgumentNullException.ThrowIfNull(subscriptions);
        ArgumentNullException.ThrowIfNull(loggerFactory);
        ArgumentNullException.ThrowIfNull(notices);

        // 配車から
        subscriptions.Subscribe(() => new TransportInterruptedNotifier(loggerFactory.CreateLogger<TransportInterruptedNotifier>(), notices));
        subscriptions.Subscribe(() => new MoveBlockedNotifier(loggerFactory.CreateLogger<MoveBlockedNotifier>(), notices));
        subscriptions.Subscribe(() => new TransportUnassignableNotifier(loggerFactory.CreateLogger<TransportUnassignableNotifier>(), notices));
        subscriptions.Subscribe(() => new TransferOverdueNotifier(loggerFactory.CreateLogger<TransferOverdueNotifier>(), notices));
        subscriptions.Subscribe(() => new NoChargingPortAvailableNotifier(loggerFactory.CreateLogger<NoChargingPortAvailableNotifier>(), notices));
        subscriptions.Subscribe(() => new NoParkingSpaceNotifier(loggerFactory.CreateLogger<NoParkingSpaceNotifier>(), notices));
        subscriptions.Subscribe(() => new TransportReportMismatchedNotifier(loggerFactory.CreateLogger<TransportReportMismatchedNotifier>(), notices));
        subscriptions.Subscribe(() => new TransportReassignedNotifier(loggerFactory.CreateLogger<TransportReassignedNotifier>(), notices));

        // 交通整理から
        subscriptions.Subscribe(() => new ManualStepsDroppedNotifier(loggerFactory.CreateLogger<ManualStepsDroppedNotifier>(), notices));
        subscriptions.Subscribe(() => new AgvChargingFailedNotifier(loggerFactory.CreateLogger<AgvChargingFailedNotifier>(), notices));
        subscriptions.Subscribe(() => new AgvAutoRegisteredNotifier(loggerFactory.CreateLogger<AgvAutoRegisteredNotifier>(), notices, reloadFleet));
        subscriptions.Subscribe(() => new AgvReportIgnoredNotifier(loggerFactory.CreateLogger<AgvReportIgnoredNotifier>(), notices));
        subscriptions.Subscribe(() => new AgvFaultedNotifier(loggerFactory.CreateLogger<AgvFaultedNotifier>(), notices));
        subscriptions.Subscribe(() => new WaitCycleDetectedNotifier(loggerFactory.CreateLogger<WaitCycleDetectedNotifier>(), notices));
        subscriptions.Subscribe(() => new AgvEscapedNotifier(loggerFactory.CreateLogger<AgvEscapedNotifier>(), notices));
        subscriptions.Subscribe(() => new AgvDetouredLogger(loggerFactory.CreateLogger<AgvDetouredLogger>()));
        subscriptions.Subscribe(() => new EscapeImpossibleNotifier(loggerFactory.CreateLogger<EscapeImpossibleNotifier>(), notices));

        // 消耗品の管理から
        subscriptions.Subscribe(() => new TransferMismatchedNotifier(loggerFactory.CreateLogger<TransferMismatchedNotifier>(), notices));
        subscriptions.Subscribe(() => new DeviceReportMismatchedNotifier(loggerFactory.CreateLogger<DeviceReportMismatchedNotifier>(), notices));
        subscriptions.Subscribe(() => new StationReportMismatchedNotifier(loggerFactory.CreateLogger<StationReportMismatchedNotifier>(), notices));
        subscriptions.Subscribe(() => new TransferPermissionRefusedNotifier(loggerFactory.CreateLogger<TransferPermissionRefusedNotifier>(), notices));
        subscriptions.Subscribe(() => new PlateRequestUnansweredNotifier(loggerFactory.CreateLogger<PlateRequestUnansweredNotifier>(), notices));
        subscriptions.Subscribe(() => new UnrecordedPlateReportedNotifier(loggerFactory.CreateLogger<UnrecordedPlateReportedNotifier>(), notices));
        subscriptions.Subscribe(() => new PlateTransportWaitingNotifier(loggerFactory.CreateLogger<PlateTransportWaitingNotifier>(), notices));
        subscriptions.Subscribe(() => new ConsumableTransportWaitingNotifier(loggerFactory.CreateLogger<ConsumableTransportWaitingNotifier>(), notices));
        subscriptions.Subscribe(() => new StockerJammedNotifier(loggerFactory.CreateLogger<StockerJammedNotifier>(), notices));
        subscriptions.Subscribe(() => new ExternalCallFailedNotifier(loggerFactory.CreateLogger<ExternalCallFailedNotifier>(), notices));
        subscriptions.Subscribe(() => new DeviceRegistrationDivergedNotifier(loggerFactory.CreateLogger<DeviceRegistrationDivergedNotifier>(), notices));
        subscriptions.Subscribe(() => new StationRegistrationDivergedNotifier(loggerFactory.CreateLogger<StationRegistrationDivergedNotifier>(), notices));
        subscriptions.Subscribe(() => new LoaderRegistrationDivergedNotifier(loggerFactory.CreateLogger<LoaderRegistrationDivergedNotifier>(), notices));
        subscriptions.Subscribe(() => new WorkGivenTemporaryIdNotifier(loggerFactory.CreateLogger<WorkGivenTemporaryIdNotifier>(), notices));
        subscriptions.Subscribe(() => new LoaderOverfilledNotifier(loggerFactory.CreateLogger<LoaderOverfilledNotifier>(), notices));
        subscriptions.Subscribe(() => new PlateShortageNoticedNotifier(loggerFactory.CreateLogger<PlateShortageNoticedNotifier>(), notices));
        subscriptions.Subscribe(() => new PlateContentsMismatchedNotifier(loggerFactory.CreateLogger<PlateContentsMismatchedNotifier>(), notices));
        subscriptions.Subscribe(() => new StationPickFailedNotifier(loggerFactory.CreateLogger<StationPickFailedNotifier>(), notices));

        // 消耗品の搬送計画から（ログだけ）
        subscriptions.Subscribe(() => new PlanningDecidedLogger(loggerFactory.CreateLogger<PlanningDecidedLogger>()));

        // ワークの搬送計画から
        subscriptions.Subscribe(() => new WorkTransportRequestedLogger(loggerFactory.CreateLogger<WorkTransportRequestedLogger>()));
        subscriptions.Subscribe(() => new WorkTransportWaitingNotifier(loggerFactory.CreateLogger<WorkTransportWaitingNotifier>(), notices));

        // ワークの受け渡しから
        subscriptions.Subscribe(() => new WorkLostNotifier(loggerFactory.CreateLogger<WorkLostNotifier>(), notices));
        subscriptions.Subscribe(() => new WorkTransferMismatchedNotifier(loggerFactory.CreateLogger<WorkTransferMismatchedNotifier>(), notices));
        subscriptions.Subscribe(() => new WorkTransferNotGrantedNotifier(loggerFactory.CreateLogger<WorkTransferNotGrantedNotifier>(), notices));
        subscriptions.Subscribe(() => new WorkTransferGrantFailedNotifier(loggerFactory.CreateLogger<WorkTransferGrantFailedNotifier>(), notices));
        subscriptions.Subscribe(() => new ProcessingRequestFailedNotifier(loggerFactory.CreateLogger<ProcessingRequestFailedNotifier>(), notices));
        subscriptions.Subscribe(() => new DeviceAcceptanceOverCapacityNotifier(loggerFactory.CreateLogger<DeviceAcceptanceOverCapacityNotifier>(), notices));
        subscriptions.Subscribe(() => new TakenOutMismatchedNotifier(loggerFactory.CreateLogger<TakenOutMismatchedNotifier>(), notices));
    }
}

/// <summary>搬送を中断した（AGV の異常、または経路が見つからない）。</summary>
internal sealed partial class TransportInterruptedNotifier(ILogger<TransportInterruptedNotifier> logger, INoticeBoard notices) : IEventSubscriber<TransportInterrupted>
{
    public Task HandleAsync(TransportInterrupted integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        Log(logger, integrationEvent.Transport.ToString(), integrationEvent.Requester, m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostAsync(
            "搬送を中断しました",
            $"搬送 #{integrationEvent.Transport} を、AGV の異常か、経路が見つからないために中断しました。位置リセットのあと、搬送の一覧でやり直すか取りやめるかを選んでください。",
            NoticeAudience.WithPermission(PermissionName.ViewTransports), cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "搬送 {Transport}（要求元 {Requester}）を中断しました。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string transport, string requester, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>AGV を動かそうとしたが、予約が取れずに止まっている。</summary>
internal sealed partial class MoveBlockedNotifier(ILogger<MoveBlockedNotifier> logger, INoticeBoard notices) : IEventSubscriber<MoveBlocked>
{
    public Task HandleAsync(MoveBlocked integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        Log(logger, integrationEvent.Agv.ToString(), integrationEvent.Destination.ToString(), m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostAsync(
            "予約が取れずに止まっています",
            $"{integrationEvent.Agv} が、パネル {integrationEvent.Destination} へ向かう予約を待っています。",
            NoticeAudience.WithPermission(PermissionName.ViewMap), cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Agv} はパネル {Destination} へ向かう予約が取れず、止まっています。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string agv, string destination, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>行ける充電ポートがない。</summary>
internal sealed partial class NoChargingPortAvailableNotifier(ILogger<NoChargingPortAvailableNotifier> logger, INoticeBoard notices) : IEventSubscriber<NoChargingPortAvailable>
{
    public Task HandleAsync(NoChargingPortAvailable integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        Log(logger, integrationEvent.Agv.ToString(), m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostAsync(
            "行ける充電ポートがありません",
            $"{integrationEvent.Agv} は、充電ポートが空いたら向かいます。",
            NoticeAudience.WithPermission(PermissionName.ViewMap), cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Agv} が行ける充電ポートがありません。空いたら向かわせます。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string agv, Guid eventId, string correlationId, Guid? causationId);
}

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

/// <summary>優先度の高い搬送のために、まだ積んでいない AGV を付け替えた（docs/domain.md「急ぎの搬送への付け替え」。選んだ理由をログに残す。基本の原則5）。</summary>
internal sealed partial class TransportReassignedNotifier(ILogger<TransportReassignedNotifier> logger, INoticeBoard notices) : IEventSubscriber<TransportReassigned>
{
    public Task HandleAsync(TransportReassigned integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        var (agv, released, transport) = (integrationEvent.Agv.ToString(), integrationEvent.Released.Value, integrationEvent.Transport.Value);
        Log(logger, agv, released, transport, m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostAsync(
            "AGV を急ぎの搬送へ付け替えました",
            $"{agv} を、搬送 #{released} から優先度の高い搬送 #{transport} へ付け替えました。#{released} は割り当て待ちに戻しました。",
            NoticeAudience.WithPermission(PermissionName.ViewTransports), cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "{Agv} を、搬送 #{Released} から優先度の高い搬送 #{Transport} へ付け替えました（空いている AGV がなく、#{Released} はまだ積んでいなかったため）。#{Released} は割り当て待ちに戻しました。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string agv, long released, long transport, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>AGV が、充電ピンのあるパネルに止まって決まった時間たっても充電していない（docs/domain.md「充電しているかの見分け方」）。</summary>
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

/// <summary>運転状態を停止にしたとき、AGV を止める待機パネルも受け渡しパネルも空いていなかったので、その場で止めた。</summary>
internal sealed partial class NoParkingSpaceNotifier(ILogger<NoParkingSpaceNotifier> logger, INoticeBoard notices) : IEventSubscriber<NoParkingSpace>
{
    public Task HandleAsync(NoParkingSpace integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        Log(logger, integrationEvent.Agv.ToString(), m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostAsync(
            "止める場所がなく、その場で止めました",
            $"運転状態を停止にしたとき、{integrationEvent.Agv} を止める待機パネルも受け渡しパネルも空いていなかったので、その場で止めました。",
            NoticeAudience.WithPermission(PermissionName.ViewMap), cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Agv} を止める待機パネルも受け渡しパネルも空いていないので、その場で止めました。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string agv, Guid eventId, string correlationId, Guid? causationId);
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
                LogInformation(logger, agv, report, integrationEvent.Number, "古い通知（位置リセットで捨てた指示への通知）", m.EventId, m.CorrelationId, m.CausationId);
                return Task.CompletedTask;
            case IgnoredReportReason.InError:
                LogInformation(logger, agv, report, integrationEvent.Number, "異常のときに届いた、中身の合わない通知", m.EventId, m.CorrelationId, m.CausationId);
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

/// <summary>受け渡しの完了の通知の ID が、頼んだものと食い違った（所在は通知を正として更新した）。</summary>
internal sealed partial class TransferMismatchedNotifier(ILogger<TransferMismatchedNotifier> logger, INoticeBoard notices) : IEventSubscriber<TransferMismatched>
{
    public Task HandleAsync(TransferMismatched integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        var missing = Join(integrationEvent.Missing);
        var unexpected = Join(integrationEvent.Unexpected);
        var unknown = Join(integrationEvent.UnknownIds);
        Log(logger, integrationEvent.Transport.ToString(), missing, unexpected, unknown, m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostAsync(
            "受け渡しの ID が食い違いました",
            $"搬送 #{integrationEvent.Transport} の受け渡しで、頼んだのに入っていなかった消耗品：{missing}、頼んでいないのに入っていた消耗品：{unexpected}、登録されていない ID：{unknown}。所在は通知のとおりに更新しました。現物を確かめてください。",
            NoticeAudience.WithPermission(PermissionName.ViewConsumables), cancellationToken);
    }

    private static string Join(IReadOnlyList<ConsumableId> ids) => ids.Count == 0 ? "なし" : string.Join("、", ids);

    [LoggerMessage(Level = LogLevel.Warning, Message = "搬送 {Transport} の受け渡しの ID が食い違いました。入っていなかった：{Missing}、頼んでいない：{Unexpected}、未登録：{Unknown}。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string transport, string missing, string unexpected, string unknown, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>装置からの通知が、記録と食い違った（所在は通知を正として更新した）。</summary>
internal sealed partial class DeviceReportMismatchedNotifier(ILogger<DeviceReportMismatchedNotifier> logger, INoticeBoard notices) : IEventSubscriber<DeviceReportMismatched>
{
    public Task HandleAsync(DeviceReportMismatched integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        var report = integrationEvent.Report switch
        {
            DeviceReportKind.TakenIntoProcessing => "加工部に取り込んだ",
            DeviceReportKind.ReturnedToStocker => "ストッカーに戻した",
            DeviceReportKind.StoredInStocker => "ストッカーに入れた",
            DeviceReportKind.ReturnedToPlate => "プレートの置き場所に戻した",
            _ => throw new InvalidOperationException($"想定していない装置の通知の種類です：{integrationEvent.Report}"),
        };
        var ids = string.Join("、", integrationEvent.Mismatched);
        Log(logger, integrationEvent.Device.ToString(), report, ids, m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostAsync(
            "装置の通知が記録と食い違いました",
            $"装置 {integrationEvent.Device} の「{report}」の通知が、記録と食い違いました（{ids}）。所在は通知のとおりに更新しました。現物を確かめてください。",
            NoticeAudience.WithPermission(PermissionName.ViewDevices), cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "装置 {Device} の「{Report}」の通知が記録と食い違いました：{Ids}。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string device, string report, string ids, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>ステーションからの知らせが、記録と食い違った（所在は知らせを正として更新した）。</summary>
internal sealed partial class StationReportMismatchedNotifier(ILogger<StationReportMismatchedNotifier> logger, INoticeBoard notices) : IEventSubscriber<StationReportMismatched>
{
    public Task HandleAsync(StationReportMismatched integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        var report = integrationEvent.Report switch
        {
            StationReportKind.Read => "ID の読み取り",
            StationReportKind.Shipped => "出庫",
            _ => throw new InvalidOperationException($"想定していないステーションの知らせの種類です：{integrationEvent.Report}"),
        };
        var ids = string.Join("、", integrationEvent.Mismatched);
        Log(logger, integrationEvent.Station.ToString(), report, ids, m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostAsync(
            "ステーションの知らせが記録と食い違いました",
            $"ステーション {integrationEvent.Station} の{report}の知らせが、記録と食い違いました（{ids}）。所在は知らせのとおりに更新しました。現物を確かめてください。",
            NoticeAudience.WithPermission(PermissionName.ViewStation), cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "ステーション {Station} の{Report}の知らせが記録と食い違いました：{Ids}。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string station, string report, string ids, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>搬送の段階と合わない知らせが届いた（状態は変えていない）。</summary>
internal sealed partial class TransportReportMismatchedNotifier(ILogger<TransportReportMismatchedNotifier> logger, INoticeBoard notices) : IEventSubscriber<TransportReportMismatched>
{
    public Task HandleAsync(TransportReportMismatched integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        var report = integrationEvent.Report switch
        {
            TransportReportKind.Arrived => "AGV が着いた",
            TransportReportKind.CarrierLowered => "キャリアが下がった",
            TransportReportKind.CarrierRaised => "キャリアが上がった",
            TransportReportKind.TransferCompleted => "受け渡しを終えた",
            _ => throw new InvalidOperationException($"想定していない搬送の知らせの種類です：{integrationEvent.Report}"),
        };
        Log(logger, integrationEvent.Transport.ToString(), integrationEvent.Requester, report, m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostAsync(
            "搬送の段階と合わない知らせを無視しました",
            $"搬送 #{integrationEvent.Transport} に、今の段階と合わない「{report}」の知らせが届きました。搬送の状態は変えていません。",
            NoticeAudience.WithPermission(PermissionName.ViewTransports), cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "搬送 {Transport}（要求元 {Requester}）に、段階と合わない「{Report}」の知らせが届いたので無視しました。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string transport, string requester, string report, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>装置での受け渡しの許可を、出さずに断った（搬送は受け渡し待ちのまま止まる）。</summary>
internal sealed partial class TransferPermissionRefusedNotifier(ILogger<TransferPermissionRefusedNotifier> logger, INoticeBoard notices) : IEventSubscriber<TransferPermissionRefused>
{
    public Task HandleAsync(TransferPermissionRefused integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        var because = integrationEvent.Reason switch
        {
            TransferRefusalReason.NotEnoughFreeSlots => "ストッカーに空いているスロットが足りない",
            TransferRefusalReason.NotInStocker => "回収する消耗品が記録上ストッカーにない",
            _ => throw new InvalidOperationException($"想定していない断った理由です：{integrationEvent.Reason}"),
        };
        var ids = string.Join("、", integrationEvent.Consumables);
        Log(logger, integrationEvent.Transport.ToString(), integrationEvent.Device.ToString(), because, ids, m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostAsync(
            "受け渡しの許可を出せません",
            $"搬送 #{integrationEvent.Transport} の装置 {integrationEvent.Device} での受け渡しは、{because}ので許可を出していません（{ids}）。搬送は受け渡し待ちのまま止まっています。装置のストッカーを確かめてください。",
            NoticeAudience.WithPermission(PermissionName.ViewDevices), cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "搬送 {Transport} の装置 {Device} での受け渡しは、{Because}ので許可を出していません：{Ids}。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string transport, string device, string because, string ids, Guid eventId, string correlationId, Guid? causationId);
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
        Log(logger, agvs, m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostAsync(
            "待ちの輪を解けません",
            $"{agvs} が互いを待って動けませんが、空いた待機パネルまでの予約が取れないので、どの AGV も逃がせません。人の操作が要ります。決まった時間ごとに、立て直しと逃がすことを試し直します。",
            NoticeAudience.WithPermission(PermissionName.ViewMap), cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "待ちの輪の中のどの AGV も、待機パネルへ逃がせません：{Agvs}。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string agvs, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>装置から、記録ではプレートのない置き場所へ回収の指示が来た（記録と食い違っている）。</summary>
internal sealed partial class UnrecordedPlateReportedNotifier(ILogger<UnrecordedPlateReportedNotifier> logger, INoticeBoard notices) : IEventSubscriber<UnrecordedPlateReported>
{
    public Task HandleAsync(UnrecordedPlateReported integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        var device = integrationEvent.Device;
        var place = integrationEvent.Place;
        var audience = NoticeAudience.WithPermission(PermissionName.ViewDevices);
        switch (integrationEvent.Report)
        {
            case UnrecordedPlateReport.RecoveryInstruction:
                Log(logger, device.ToString(), place, m.EventId, m.CorrelationId, m.CausationId);
                var recoveryAction = integrationEvent.Recorded
                    ? "装置の知らせを正として、プレートがあるものとして記録を直し、回収します（載っているものは、わかりません）。"
                    : "置き場所の設定がなく、プレートの種類がわからないので、記録は変えていません。装置と記録を確かめてください。";
                return notices.PostAsync(
                    "記録にないプレートの回収の指示がありました",
                    $"装置 {device} から、置き場所{place} のプレートの回収の指示がありましたが、記録ではその置き場所にプレートがありません。{recoveryAction}",
                    audience, cancellationToken);
            case UnrecordedPlateReport.ReturnedToPlate:
                LogReturned(logger, device.ToString(), place, m.EventId, m.CorrelationId, m.CausationId);
                var returnAction = integrationEvent.Recorded
                    ? "装置の知らせを正として、プレートがあるものとして記録を直し、戻した消耗品をそのプレートに載せました。"
                    : "置き場所の設定がなく、プレートの種類がわからないので、記録は変えず、戻した消耗品を所在不明にしました。装置と記録を確かめてください。";
                return notices.PostAsync(
                    "記録にないプレートの置き場所に戻しました",
                    $"装置 {device} が、加工部の消耗品を置き場所{place} に戻しましたが、記録ではその置き場所にプレートがありません。{returnAction}",
                    audience, cancellationToken);
            default:
                throw new ArgumentOutOfRangeException(nameof(integrationEvent), integrationEvent.Report, "知らない知らせの種類です。");
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "装置 {Device} から、プレートのない置き場所{Place} に回収の指示がありました。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string device, int place, Guid eventId, string correlationId, Guid? causationId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "装置 {Device} が、プレートのない置き場所{Place} に加工部の消耗品を戻しました。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void LogReturned(ILogger logger, string device, int place, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>外部（装置、ステーション、上位システム）との通信に失敗した（頼んだものとして扱う。ユーザーが相手を確かめる）。</summary>
internal sealed partial class ExternalCallFailedNotifier(ILogger<ExternalCallFailedNotifier> logger, INoticeBoard notices) : IEventSubscriber<ExternalCallFailed>
{
    public Task HandleAsync(ExternalCallFailed integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        var partner = integrationEvent.Partner switch
        {
            DevicePartner device => $"装置 {device.Device}",
            StationPartner station => $"ステーション {station.Station}",
            UpstreamPartner => "上位システム",
            _ => throw new InvalidOperationException($"知らない通信の相手です（{integrationEvent.Partner}）。"),
        };
        var call = integrationEvent.Call switch
        {
            ExternalCall.TransferPermission => "受け渡しの許可",
            ExternalCall.Shipment => "出庫の頼み",
            ExternalCall.Replenishment => "補充の頼み",
            ExternalCall.SetupError => "段取り替えのエラーの知らせ",
            ExternalCall.PlateRequest => "プレートの頼み",
            ExternalCall.EmptyPlateShortage => "空のプレートが足りない知らせ",
            _ => throw new InvalidOperationException($"知らない通信の中身です（{integrationEvent.Call}）。"),
        };
        Log(logger, partner, call, m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostAsync(
            "外部との通信に失敗しました",
            $"{partner} への「{call}」の通信に失敗しました（つながらないか、時間切れ）。届いたかわからないので、頼んだものとして扱い、出し直しません。相手を確かめてください。",
            NoticeAudience.WithPermission(PermissionName.ViewConsumables), cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Partner} への「{Call}」の通信に失敗しました。頼んだものとして扱います。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string partner, string call, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>装置の登録（Equipment）と消耗品の設定が、ずれたまま残った（ユーザーが装置を設定し直すか消す）。</summary>
internal sealed partial class DeviceRegistrationDivergedNotifier(ILogger<DeviceRegistrationDivergedNotifier> logger, INoticeBoard notices) : IEventSubscriber<DeviceRegistrationDiverged>
{
    public Task HandleAsync(DeviceRegistrationDiverged integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        var device = integrationEvent.Device.ToString();
        var text = integrationEvent.Divergence switch
        {
            RegistrationDivergence.AddedWithoutSettings =>
                $"装置 {device} を加えるときに、消耗品の設定を保存できず、装置の登録も取り消せませんでした。装置 {device} は、消耗品の設定（ストッカー、置き場所）のない装置として残っています。設定し直すか、消してください。",
            RegistrationDivergence.ChangedWithoutSettings =>
                $"装置 {device} を変えるときに、消耗品の設定を保存できず、装置の登録（受け渡しパネル、装置の種類）も戻せませんでした。登録だけが変わり、消耗品の設定は前のままです。設定し直してください。",
            RegistrationDivergence.RemovedSettingsOnly =>
                $"装置 {device} を消すときに、消耗品の設定は消しましたが、装置の登録から消せませんでした。装置 {device} は、消耗品の設定のない装置として残っています。もう一度消してください。",
            _ => throw new InvalidOperationException($"知らない、登録と設定のずれ方です（{integrationEvent.Divergence}）。"),
        };
        Log(logger, device, integrationEvent.Divergence.ToString(), m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostAsync("装置の登録と消耗品の設定がずれています", text, NoticeAudience.WithPermission(PermissionName.ViewConsumables), cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "装置 {Device} の登録と消耗品の設定が、ずれたまま残りました（{Divergence}）。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string device, string divergence, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>ステーションの登録（Equipment）と消耗品の設定が、ずれたまま残った（ユーザーがステーションを設定し直すか消す）。</summary>
internal sealed partial class StationRegistrationDivergedNotifier(ILogger<StationRegistrationDivergedNotifier> logger, INoticeBoard notices) : IEventSubscriber<StationRegistrationDiverged>
{
    public Task HandleAsync(StationRegistrationDiverged integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        var station = integrationEvent.Station.ToString();
        var text = integrationEvent.Divergence switch
        {
            RegistrationDivergence.AddedWithoutSettings =>
                $"ステーション {station} を加えるときに、消耗品の設定を保存できず、ステーションの登録も取り消せませんでした。ステーション {station} は、扱う消耗品の種類のないステーションとして残っています。設定し直すか、消してください。",
            RegistrationDivergence.ChangedWithoutSettings =>
                $"ステーション {station} を変えるときに、消耗品の設定を保存できず、ステーションの登録（受け渡しパネル）も戻せませんでした。登録だけが変わり、消耗品の設定は前のままです。設定し直してください。",
            RegistrationDivergence.RemovedSettingsOnly =>
                $"ステーション {station} を消すときに、消耗品の設定は消しましたが、ステーションの登録から消せませんでした。ステーション {station} は、扱う消耗品の種類のないステーションとして残っています。もう一度消してください。",
            _ => throw new InvalidOperationException($"知らない、登録と設定のずれ方です（{integrationEvent.Divergence}）。"),
        };
        Log(logger, station, integrationEvent.Divergence.ToString(), m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostAsync("ステーションの登録と消耗品の設定がずれています", text, NoticeAudience.WithPermission(PermissionName.ViewConsumables), cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "ステーション {Station} の登録と消耗品の設定が、ずれたまま残りました（{Divergence}）。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string station, string divergence, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>ローダーの登録（Equipment）とワークの設定が、ずれたまま残った（ユーザーがローダーを設定し直すか消す）。</summary>
internal sealed partial class LoaderRegistrationDivergedNotifier(ILogger<LoaderRegistrationDivergedNotifier> logger, INoticeBoard notices) : IEventSubscriber<LoaderRegistrationDiverged>
{
    public Task HandleAsync(LoaderRegistrationDiverged integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        var loader = integrationEvent.Loader.ToString();
        var text = integrationEvent.Divergence switch
        {
            LoaderDivergence.AddedWithoutSettings =>
                $"ローダー {loader} を加えるときに、ワークの設定を保存できず、ローダーの登録も取り消せませんでした。ローダー {loader} は、設定のないローダーとして残っています。設定し直すか、消してください。",
            LoaderDivergence.ChangedWithoutSettings =>
                $"ローダー {loader} を変えるときに、ワークの設定を保存できず、ローダーの登録（受け渡しパネル）も戻せませんでした。登録だけが変わり、設定は前のままです。設定し直してください。",
            LoaderDivergence.RemovedSettingsOnly =>
                $"ローダー {loader} を消すときに、ワークの設定は消しましたが、ローダーの登録から消せませんでした。ローダー {loader} は、設定のないローダーとして残っています。もう一度消してください。",
            _ => throw new InvalidOperationException($"知らない、登録と設定のずれ方です（{integrationEvent.Divergence}）。"),
        };
        Log(logger, loader, integrationEvent.Divergence.ToString(), m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostAsync("ローダーの登録とワークの設定がずれています", text, NoticeAudience.WithPermission(PermissionName.ViewConsumableConfig), cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "ローダー {Loader} の登録とワークの設定が、ずれたまま残りました（{Divergence}）。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string loader, string divergence, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>入庫したワークに、仮の ID を付けた（どちらかの記録が間違っているおそれがある。人が本当の ID に直す）。</summary>
internal sealed partial class WorkGivenTemporaryIdNotifier(ILogger<WorkGivenTemporaryIdNotifier> logger, INoticeBoard notices) : IEventSubscriber<WorkGivenTemporaryId>
{
    public Task HandleAsync(WorkGivenTemporaryId integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        var reason = integrationEvent.Reason switch
        {
            IdUnreadable => "ID を読めなかった",
            IdDuplicated { Read: var read } => $"読んだ ID {read} のワークが、すでにある",
            _ => throw new InvalidOperationException($"知らない、仮の ID を付けたわけです（{integrationEvent.Reason}）。"),
        };
        Log(logger, integrationEvent.Work.Value, integrationEvent.Loader.Value, reason, m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostAsync(
            "ワークに仮の ID を付けました",
            $"ローダー {integrationEvent.Loader} に入庫したワークは、{reason}ので、仮の ID {integrationEvent.Work} を付けました。ワークを確かめて、本当の ID に直してください。",
            NoticeAudience.WithPermission(PermissionName.ViewWorks),
            cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "ローダー {Loader} に入庫したワークに、仮の ID {Work} を付けました（{Reason}）。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string work, string loader, string reason, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>ローダーに、置ける数より多いワークが入庫した（知らせを正として受け付けた。食い違いを知らせる）。</summary>
internal sealed partial class LoaderOverfilledNotifier(ILogger<LoaderOverfilledNotifier> logger, INoticeBoard notices) : IEventSubscriber<LoaderOverfilled>
{
    public Task HandleAsync(LoaderOverfilled integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        Log(logger, integrationEvent.Loader.Value, integrationEvent.Count, integrationEvent.Capacity, m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostAsync(
            "ローダーの置ける数を超えました",
            $"ローダー {integrationEvent.Loader} に、置ける数（{integrationEvent.Capacity}）より多い {integrationEvent.Count} 個のワークがあります。ローダーの知らせを正として受け付けました。ローダーと設定を確かめてください。",
            NoticeAudience.WithPermission(PermissionName.ViewWorks),
            cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "ローダー {Loader} に、置ける数 {Capacity} より多い {Count} 個のワークがあります。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string loader, int count, int capacity, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>消耗品の搬送を頼めずに、待っている（待っているわけを知らせる。基本の原則5）。</summary>
internal sealed partial class ConsumableTransportWaitingNotifier(ILogger<ConsumableTransportWaitingNotifier> logger, INoticeBoard notices) : IEventSubscriber<ConsumableTransportWaiting>
{
    public Task HandleAsync(ConsumableTransportWaiting integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        var ids = string.Join("、", integrationEvent.Consumables.Select(c => c.Value));
        Log(logger, ids, integrationEvent.Reason, m.EventId, m.CorrelationId, m.CausationId);
        var reason = integrationEvent.Reason switch
        {
            TransportWaitReason.ReturnStationUnreachable => "返すステーションに、どこも行けません。行けるようになるまで、搬送を頼まずに待ちます。",
            TransportWaitReason.DesignatedStationUnreachable => "指名した消耗品が、装置へ行けないステーションにあります。行けるようになるまで、届けずに待ちます。",
            _ => throw new InvalidOperationException($"知らない待っているわけです（{integrationEvent.Reason}）。"),
        };
        return notices.PostAsync(
            "消耗品の搬送を頼めずに待っています",
            $"消耗品 {ids} の搬送を、頼めずに待っています。{reason}",
            NoticeAudience.WithPermission(PermissionName.ViewConsumables), cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "消耗品 {Consumables} の搬送を頼めずに待っています（{Reason}）。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string consumables, TransportWaitReason reason, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>ストッカーに空きがなく、空きを作る回収もないので、届けられない（装置ごとに、詰まりはじめに1回。基本の原則5）。</summary>
internal sealed partial class StockerJammedNotifier(ILogger<StockerJammedNotifier> logger, INoticeBoard notices) : IEventSubscriber<StockerJammed>
{
    public Task HandleAsync(StockerJammed integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        var lacking = string.Join("、", integrationEvent.Lacking.Select(l => $"{l.Variety} が{l.Count}個"));
        Log(logger, integrationEvent.Device.Value, lacking, m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostAsync(
            $"{integrationEvent.Device} のストッカーに空きがなく、届けられません",
            $"{integrationEvent.Device} は {lacking}足りませんが、ストッカーに空きがなく、空きを作る回収もありません（廃棄リクエストを待っています）。装置から廃棄リクエストを出すか、運用で空きを作ってください。",
            NoticeAudience.WithPermission(PermissionName.ViewConsumables), cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "装置 {Device} のストッカーに空きがなく、空きを作る回収もないので、{Lacking}届けられません。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string device, string lacking, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>プレートの搬送を頼めずに、待っている（待っているわけを知らせる。基本の原則5）。</summary>
internal sealed partial class PlateTransportWaitingNotifier(ILogger<PlateTransportWaitingNotifier> logger, INoticeBoard notices) : IEventSubscriber<PlateTransportWaiting>
{
    public Task HandleAsync(PlateTransportWaiting integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        Log(logger, integrationEvent.Device.ToString(), integrationEvent.Place, integrationEvent.Reason, m.EventId, m.CorrelationId, m.CausationId);
        var reason = integrationEvent.Reason switch
        {
            PlateWaitReason.CarrierNotSet => "プレートを運ぶキャリアの種類を、まだ決めていません。消耗品の構成の画面で決めてください。",
            PlateWaitReason.HeldPlateUnreachable => "プレートを積んだまま止まった AGV から、届け先の装置にも、出したステーションにも行けません。行けるようになるまで、積んだまま待ちます。",
            PlateWaitReason.ReturnStationUnreachable => "回収するプレートを返すステーションに、どこも行けません。行けるようになるまで、回収を頼まずに待ちます。",
            PlateWaitReason.ReturnStationUnknown => "回収するプレートの消耗品の種類がわからず、返すステーションを決められません。装置と記録を確かめてください。",
            PlateWaitReason.ItemsInProcessing => "回収するプレートから、加工部に取り込んでいる消耗品があります。すべてプレートに戻るまで、回収を頼まずに待ちます。",
            _ => throw new InvalidOperationException($"知らない待っているわけです（{integrationEvent.Reason}）。"),
        };
        return notices.PostAsync(
            "プレートの搬送を頼めずに待っています",
            $"装置 {integrationEvent.Device} の置き場所{integrationEvent.Place} のプレートの搬送を、頼めずに待っています。{reason}",
            NoticeAudience.WithPermission(PermissionName.ViewDevices), cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "装置 {Device} の置き場所{Place} のプレートの搬送を頼めずに待っています（{Reason}）。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string device, int place, PlateWaitReason reason, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>ステーションに頼んだプレートに、決まった時間たっても応答もできた知らせもない（ユーザーに任せる）。</summary>
internal sealed partial class PlateRequestUnansweredNotifier(ILogger<PlateRequestUnansweredNotifier> logger, INoticeBoard notices) : IEventSubscriber<PlateRequestUnanswered>
{
    public Task HandleAsync(PlateRequestUnanswered integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        Log(logger, integrationEvent.Request.ToString(), integrationEvent.Station.ToString(), integrationEvent.Device.ToString(), integrationEvent.Place, m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostAsync(
            "ステーションからプレートの応答がありません",
            $"ステーション {integrationEvent.Station} に頼んだ、{integrationEvent.Device} の置き場所{integrationEvent.Place} のプレート（#{integrationEvent.Request}）に、応答もできた知らせもありません。ステーションを確かめてください。",
            NoticeAudience.WithPermission(PermissionName.ViewStation), cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "ステーション {Station} に頼んだプレート {Request}（{Device} の置き場所{Place}）に、応答がありません。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string request, string station, string device, int place, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>置き場所に届けるプレートが、どのステーションでも作れない（足りなくなったときに1回）。</summary>
internal sealed partial class PlateShortageNoticedNotifier(ILogger<PlateShortageNoticedNotifier> logger, INoticeBoard notices) : IEventSubscriber<PlateShortageNoticed>
{
    public Task HandleAsync(PlateShortageNoticed integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        var lack = integrationEvent.Lack;
        var parts = new List<string>();
        if (lack.Varieties.Count > 0)
        {
            parts.Add(string.Join("、", lack.Varieties.Select(v => $"{v.Variety} が{v.Count}個")));
        }

        if (lack.StationsWithoutEmptyPlate.Count > 0)
        {
            parts.Add($"空のプレート（{string.Join("、", lack.StationsWithoutEmptyPlate)}）");
        }

        var what = parts.Count == 0 ? "載せるもの" : string.Join("と、", parts);
        Log(logger, integrationEvent.Device.ToString(), integrationEvent.Place, what, m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostAsync(
            "プレートを作れません",
            $"{integrationEvent.Device} の置き場所{integrationEvent.Place} に届けるプレートを、どのステーションでも作れません。{what}が足りません。足りるようになったら、頼みます。",
            NoticeAudience.WithPermission(PermissionName.ViewStation), cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Device} の置き場所{Place} のプレートを作れません（{What}が足りない）。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string device, int place, string what, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>ステーションがプレートに載せたと知らせてきたものが、頼んだ中身と合わない（知らせのとおりに届ける）。</summary>
internal sealed partial class PlateContentsMismatchedNotifier(ILogger<PlateContentsMismatchedNotifier> logger, INoticeBoard notices) : IEventSubscriber<PlateContentsMismatched>
{
    public Task HandleAsync(PlateContentsMismatched integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        var ids = string.Join("、", integrationEvent.Made);
        Log(logger, integrationEvent.Request.ToString(), integrationEvent.Station.ToString(), ids, m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostAsync(
            "プレートの中身が頼んだものと違います",
            $"ステーション {integrationEvent.Station} が作ったプレート（#{integrationEvent.Request}）に載せた消耗品（{ids}）が、頼んだ品種や個数と合いません。知らせのとおりに届けます。",
            NoticeAudience.WithPermission(PermissionName.ViewStation), cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "ステーション {Station} のプレート {Request} の中身が頼んだものと違います：{Ids}。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string request, string station, string ids, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>ワークの搬送計画が、ワークの搬送を頼んだ。そう選んだわけをログに残す（画面では知らせない。消耗品と同じ）。</summary>
internal sealed partial class WorkTransportRequestedLogger(ILogger<WorkTransportRequestedLogger> logger) : IEventSubscriber<WorkTransportRequested>
{
    public Task HandleAsync(WorkTransportRequested integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        Log(logger, integrationEvent.Decision, integrationEvent.Reason, m.EventId, m.CorrelationId, m.CausationId);
        return Task.CompletedTask;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "{Decision}。選んだわけ：{Reason} EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string decision, string reason, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>加工のリクエストを断られたか、返事がなかった（ワークを要確認にした。自動で出し直さない）。</summary>
internal sealed partial class ProcessingRequestFailedNotifier(ILogger<ProcessingRequestFailedNotifier> logger, INoticeBoard notices) : IEventSubscriber<ProcessingRequestFailed>
{
    public Task HandleAsync(ProcessingRequestFailed integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        var what = integrationEvent.Failure switch
        {
            ProcessingFailure.Refused => "断られました",
            ProcessingFailure.NoReply => "返事がありませんでした（届いたかわかりません）",
            _ => throw new ArgumentOutOfRangeException(nameof(integrationEvent), integrationEvent.Failure, "知らない、加工のリクエストの失敗です。"),
        };
        Log(logger, integrationEvent.Device.Value, integrationEvent.Work.Value, what, integrationEvent.Detail, m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostAsync(
            "加工のリクエストがうまくいきませんでした",
            $"装置 {integrationEvent.Device} へのワーク {integrationEvent.Work} の加工のリクエストが{what}（{integrationEvent.Detail}）。ワークを要確認にしました。出し直しません。装置を確かめてください。",
            NoticeAudience.WithPermission(PermissionName.ViewWorks),
            cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "装置 {Device} へのワーク {Work} の加工のリクエストが{What}：{Detail}。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string device, string work, string what, string detail, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>持てる数の空きがないはずなのに、装置の「受け入れできる」が届いた（知らせを正とした。食い違いを知らせる）。</summary>
internal sealed partial class DeviceAcceptanceOverCapacityNotifier(ILogger<DeviceAcceptanceOverCapacityNotifier> logger, INoticeBoard notices) : IEventSubscriber<DeviceAcceptanceOverCapacity>
{
    public Task HandleAsync(DeviceAcceptanceOverCapacity integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        Log(logger, integrationEvent.Device.Value, integrationEvent.Held, integrationEvent.Capacity, m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostAsync(
            "装置の持てる数と知らせが食い違っています",
            $"装置 {integrationEvent.Device} は、ワークを {integrationEvent.Held} 個持っている（届ける途中を含む）はずで、持てる数（{integrationEvent.Capacity}）に空きがありませんが、「受け入れできる」が届きました。装置の知らせを正として運びます。装置と設定を確かめてください。",
            NoticeAudience.WithPermission(PermissionName.ViewWorks),
            cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "装置 {Device} の持てる数 {Capacity} に空きがない（{Held} 個）のに、受け入れできるが届きました。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string device, int held, int capacity, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>ローダーの上にないワークについて、「取り出された」が届いた（記録は変えない）。</summary>
internal sealed partial class TakenOutMismatchedNotifier(ILogger<TakenOutMismatchedNotifier> logger, INoticeBoard notices) : IEventSubscriber<TakenOutMismatched>
{
    public Task HandleAsync(TakenOutMismatched integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        Log(logger, integrationEvent.Loader.Value, integrationEvent.Work.Value, m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostAsync(
            "ローダーにないワークが取り出されました",
            $"ローダー {integrationEvent.Loader} から、ワーク {integrationEvent.Work} が取り出されたと知らされましたが、記録ではそのローダーの上にありません。記録は変えていません。現物を確かめてください。",
            NoticeAudience.WithPermission(PermissionName.ViewWorks),
            cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "ローダー {Loader} から、記録ではその上にないワーク {Work} が取り出されました。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string loader, string work, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>ワークの所在がわからなくなった（運ばない。人が確かめて、取り除く。基本の原則2・5）。</summary>
internal sealed partial class WorkLostNotifier(ILogger<WorkLostNotifier> logger, INoticeBoard notices) : IEventSubscriber<WorkLost>
{
    public Task HandleAsync(WorkLost integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        var reason = ReasonText(integrationEvent.Reason);
        Log(logger, integrationEvent.Work.Value, reason, m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostAsync(
            "ワークの所在がわからなくなりました",
            $"ワーク {integrationEvent.Work} の所在がわからなくなったので、運びません（{reason}）。現物を確かめ、ワークの画面で取り除いてください。",
            NoticeAudience.WithPermission(PermissionName.ViewWorks),
            cancellationToken);
    }

    internal static string ReasonText(WorkLostReason reason) => reason switch
    {
        WorkLostReason.IdMismatch => "受け渡しで、約束と違うワークの ID が届きました",
        WorkLostReason.TransferInterrupted => "受け渡しの途中で、搬送を取りやめました",
        WorkLostReason.RestartedOnAgv => "AGV の中にあったまま、システムを再起動しました",
        _ => throw new ArgumentOutOfRangeException(nameof(reason), reason, "知らない、所在不明のわけです。"),
    };

    [LoggerMessage(Level = LogLevel.Warning, Message = "ワーク {Work} の所在がわからなくなりました：{Reason}。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string work, string reason, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>受け渡しの完了で、約束と違うワークの ID が届いた（約束したワークは所在不明にした）。</summary>
internal sealed partial class WorkTransferMismatchedNotifier(ILogger<WorkTransferMismatchedNotifier> logger, INoticeBoard notices) : IEventSubscriber<WorkTransferMismatched>
{
    public Task HandleAsync(WorkTransferMismatched integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        Log(logger, integrationEvent.Transport.ToString(), integrationEvent.Expected.Value, integrationEvent.Reported.Value, m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostAsync(
            "受け渡したワークの ID が約束と違います",
            $"搬送 #{integrationEvent.Transport} で、ワーク {integrationEvent.Expected} を受け渡すはずが、{integrationEvent.Reported} と知らされました。{integrationEvent.Expected} を所在不明にしました。現物を確かめてください。",
            NoticeAudience.WithPermission(PermissionName.ViewWorks),
            cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "搬送 {Transport} で受け渡したワークの ID が約束と違います（約束 {Expected}、知らせ {Reported}）。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string transport, string expected, string reported, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>記録と合わないので、ワークの受け渡しの許可を出さなかった（搬送は受け渡し待ちのまま止まる）。</summary>
internal sealed partial class WorkTransferNotGrantedNotifier(ILogger<WorkTransferNotGrantedNotifier> logger, INoticeBoard notices) : IEventSubscriber<WorkTransferNotGranted>
{
    public Task HandleAsync(WorkTransferNotGranted integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        var reason = integrationEvent.Reason switch
        {
            WorkTransferRefusal.RequestUnreadable => "運ぶものか受け渡しの相手が読めません",
            WorkTransferRefusal.WorkNotFound => "そのワークの記録がありません",
            WorkTransferRefusal.WorkNotThere => "そのワークが、記録では受け渡しの相手のところにありません",
            _ => throw new ArgumentOutOfRangeException(nameof(integrationEvent), integrationEvent.Reason, "知らない、許可を出さなかったわけです。"),
        };
        var partner = TransferPartnerReference.DisplayName(integrationEvent.Partner);
        Log(logger, integrationEvent.Transport.ToString(), integrationEvent.Cargo, partner, reason, m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostAsync(
            "ワークの受け渡しの許可を出しませんでした",
            $"搬送 #{integrationEvent.Transport}（ワーク {integrationEvent.Cargo}、{partner}）の受け渡しの許可を出しませんでした。{reason}。搬送は受け渡しを待ったまま止まっています。現物を確かめ、搬送を取りやめてください。",
            NoticeAudience.WithPermission(PermissionName.ViewWorks),
            cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "搬送 {Transport}（ワーク {Cargo}、{Partner}）の受け渡しの許可を出しませんでした：{Reason}。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string transport, string cargo, string partner, string reason, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>装置かローダーへ、ワークの受け渡しの許可を送れなかった（送り直さない）。</summary>
internal sealed partial class WorkTransferGrantFailedNotifier(ILogger<WorkTransferGrantFailedNotifier> logger, INoticeBoard notices) : IEventSubscriber<WorkTransferGrantFailed>
{
    public Task HandleAsync(WorkTransferGrantFailed integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        Log(logger, integrationEvent.Transport.ToString(), integrationEvent.Work.Value, integrationEvent.Partner, integrationEvent.Error, m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostAsync(
            "ワークの受け渡しの許可を送れませんでした",
            $"搬送 #{integrationEvent.Transport}（ワーク {integrationEvent.Work}）の受け渡しの許可を、{integrationEvent.Partner} へ送れませんでした（{integrationEvent.Error}）。届いたかわからないので、送り直しません。{integrationEvent.Partner} を確かめてください。",
            NoticeAudience.WithPermission(PermissionName.ViewWorks),
            cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "搬送 {Transport}（ワーク {Work}）の受け渡しの許可を {Partner} へ送れませんでした：{Error}。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string transport, string work, string partner, string error, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>ワークの搬送を頼めずに待っている（待ち始めたときに1回、わけを知らせる。基本の原則5）。</summary>
internal sealed partial class WorkTransportWaitingNotifier(ILogger<WorkTransportWaitingNotifier> logger, INoticeBoard notices) : IEventSubscriber<WorkTransportWaiting>
{
    public Task HandleAsync(WorkTransportWaiting integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        var reason = ReasonText(integrationEvent.Reason);
        Log(logger, integrationEvent.Work.Value, reason, m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostAsync(
            "ワークを運べません",
            $"ワーク {integrationEvent.Work} を運べずに待っています。{reason}",
            NoticeAudience.WithPermission(PermissionName.ViewWorks),
            cancellationToken);
    }

    internal static string ReasonText(WorkTransportWaitingReason reason) => reason switch
    {
        WorkTransportWaitingReason.CarrierNotSet => "このワークの形を運ぶキャリアの種類を、まだ決めていません。消耗品の構成の「装置のワーク」タブで決めてください。",
        WorkTransportWaitingReason.DestinationsUnreachable => "受け入れできる運ぶ先へ、どれも行けません。マップを確かめてください。",
        WorkTransportWaitingReason.PlaceNotRegistered => "ワークのいる場所か運ぶ先が、登録にありません（受け渡しパネルがわかりません）。消耗品の構成の画面を確かめてください。",
        _ => throw new ArgumentOutOfRangeException(nameof(reason), reason, "知らない、待っているわけです。"),
    };

    [LoggerMessage(Level = LogLevel.Warning, Message = "ワーク {Work} を運べずに待っています：{Reason} EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string work, string reason, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>搬送計画が、搬送かプレートを頼んだ。そう選んだわけをログに残す（画面では知らせない。2026-12-05 に決定）。</summary>
internal sealed partial class PlanningDecidedLogger(ILogger<PlanningDecidedLogger> logger) : IEventSubscriber<PlanningDecided>
{
    public Task HandleAsync(PlanningDecided integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        Log(logger, integrationEvent.Decision, integrationEvent.Reason, m.EventId, m.CorrelationId, m.CausationId);
        return Task.CompletedTask;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "{Decision}。選んだわけ：{Reason} EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string decision, string reason, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>
/// ステーションに出す消耗品を頼んだが、その品種はこの回は届けない。ログには毎回残し、画面ではステーションと品種ごとに、うまくいくまで1回だけ知らせる。
/// </summary>
internal sealed partial class StationPickFailedNotifier(ILogger<StationPickFailedNotifier> logger, INoticeBoard notices) : IEventSubscriber<StationPickFailed>
{
    public Task HandleAsync(StationPickFailed integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        var varieties = string.Join("、", integrationEvent.Varieties.Select(v => v.ToString()));
        var returned = integrationEvent.Returned.Count == 0 ? "なし" : string.Join("、", integrationEvent.Returned.Select(id => id.ToString()));
        var (title, detail) = integrationEvent.Problem switch
        {
            StationPickProblem.NoAnswer => (
                "ステーションから、出す消耗品の返事がありません",
                $"{integrationEvent.Station} に {varieties} を出すよう頼みましたが、決まった時間のうちに返事がありませんでした。この回は届けません（次の判断で、また頼みます）。ステーションを確かめてください。"),
            StationPickProblem.Undeliverable => (
                "ステーションが、届けられない消耗品を返しました",
                $"{integrationEvent.Station} が出すと返した消耗品（{returned}）は、記録上届けられないもの（そのステーションにない、要確認、予約済み、品種が違う、数が合わない など）なので、{varieties} はこの回は届けません。ステーションと記録を確かめてください。"),
            _ => throw new ArgumentOutOfRangeException(nameof(integrationEvent), integrationEvent.Problem, "知らないわけです。"),
        };
        Log(logger, integrationEvent.Station.ToString(), varieties, integrationEvent.Problem.ToString(), returned, m.EventId, m.CorrelationId, m.CausationId);
        return integrationEvent.FirstTime ? notices.PostAsync(title, detail, NoticeAudience.WithPermission(PermissionName.ViewStation), cancellationToken) : Task.CompletedTask;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "ステーション {Station} に出す消耗品を頼みましたが、{Varieties} はこの回は届けません（{Problem}。返った ID：{Returned}）。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string station, string varieties, string problem, string returned, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>割り当て待ちの搬送に、運べる AGV がいない（待ちはじめに1回）。</summary>
internal sealed partial class TransportUnassignableNotifier(ILogger<TransportUnassignableNotifier> logger, INoticeBoard notices) : IEventSubscriber<TransportUnassignable>
{
    public Task HandleAsync(TransportUnassignable integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        var why = integrationEvent.Reason switch
        {
            UnassignableReason.NoAgvForCarrier => $"キャリアの種類 {integrationEvent.Carrier} の AGV で、システムが動かせるもの（オートか割り当て停止）がいません。",
            UnassignableReason.NoAgvForSpecialTransfer => $"キャリアの種類 {integrationEvent.Carrier} の AGV で、特殊消耗品受け渡しパネルを走れるものがいません。",
            UnassignableReason.NoRoute => $"キャリアの種類 {integrationEvent.Carrier} の AGV はいますが、どの AGV からも搬送元 {integrationEvent.Source} へ行けません。",
            _ => throw new ArgumentOutOfRangeException(nameof(integrationEvent), integrationEvent.Reason, "知らないわけです。"),
        };
        Log(logger, integrationEvent.Transport.Value, why, m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostAsync(
            $"搬送 #{integrationEvent.Transport.Value} を運べる AGV がいません",
            $"{why}運べる AGV がそろうまで、割り当てを待ちます。AGV と AGV の種類の登録、コントロールステータス、マップを確かめてください。",
            NoticeAudience.WithPermission(PermissionName.ViewTransports), cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "搬送 #{Transport} を運べる AGV がいないので、割り当てを待ちます。{Why} EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, long transport, string why, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>受け渡しを始めてから決めた時間を過ぎても、終わらない（受け渡しごとに1回。そのまま待つ。基本の原則5）。</summary>
internal sealed partial class TransferOverdueNotifier(ILogger<TransferOverdueNotifier> logger, INoticeBoard notices) : IEventSubscriber<TransferOverdue>
{
    public Task HandleAsync(TransferOverdue integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        var partner = TransferEndpointNames.DisplayName(integrationEvent.Endpoint);
        var side = integrationEvent.Side switch
        {
            TransferSide.Load => "積み込み",
            TransferSide.Unload => "降ろし",
            _ => throw new ArgumentOutOfRangeException(nameof(integrationEvent), integrationEvent.Side, "知らない受け渡しの向きです。"),
        };
        var waited = WaitedText(integrationEvent.Waited);
        Log(logger, integrationEvent.Transport.Value, partner, side, waited, integrationEvent.Agv.Value, m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostAsync(
            $"搬送 #{integrationEvent.Transport.Value} の受け渡しが終わりません",
            $"{partner} での{side}を始めてから{waited}たちましたが、完了の知らせがありません。{integrationEvent.Agv} はそのまま待ちます。{partner} の様子を確かめてください。",
            NoticeAudience.WithPermission(PermissionName.ViewTransports), cancellationToken);
    }

    /// <summary>待った時間を、分か秒で書く。</summary>
    private static string WaitedText(TimeSpan waited) =>
        waited.Ticks % TimeSpan.TicksPerMinute == 0
            ? $"{(long)waited.TotalMinutes}分"
            : $"{(long)Math.Ceiling(waited.TotalSeconds)}秒";

    [LoggerMessage(Level = LogLevel.Warning, Message = "搬送 #{Transport} の受け渡し（{Partner} での{Side}）が、{Waited}を過ぎても終わりません。{Agv} はそのまま待ちます。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, long transport, string partner, string side, string waited, string agv, Guid eventId, string correlationId, Guid? causationId);
}
