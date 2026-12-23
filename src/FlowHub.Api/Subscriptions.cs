using FlowHub.BuildingBlocks.Contracts;
using FlowHub.BuildingBlocks;
using FlowHub.Notifications.Contracts;

namespace FlowHub.Api;

/// <summary>
/// 組み立て（FlowHub.Api）が購読するイベントの一覧。購読は、ここにだけ明示的に書く（購読者のクラスは、Subscribers/ の、イベントを公開するコンテキストごとのファイル）。
/// </summary>
/// <remarks>
/// 「ログに残して画面で知らせる」と決まっているイベントを、ログに残し、画面のメッセージ（<see cref="INoticeBoard"/>）に残す。
/// 画面へ送るのは、処理のあとの後始末（FlowHubSystem.AfterWorkAsync）で、イベントを届けたあとに行う。
/// </remarks>
internal static class ApiSubscriptions
{
    /// <summary>上位との連携（FlowHub.HostLink）のイベントの購読（報告を捨てた、上位へ送れなくなった、頼みを待たせた・待たせていた頼みを配車へ頼んだ）。上位と連携するときだけ、イベントが出る。</summary>
    public static void RegisterHostLink(IEventSubscriptions subscriptions, ILoggerFactory loggerFactory, INoticeBoard notices)
    {
        ArgumentNullException.ThrowIfNull(subscriptions);
        ArgumentNullException.ThrowIfNull(loggerFactory);
        ArgumentNullException.ThrowIfNull(notices);

        subscriptions.Subscribe(() => new HostReportsDroppedNotifier(loggerFactory.CreateLogger<HostReportsDroppedNotifier>(), notices));
        subscriptions.Subscribe(() => new HostConnectionChangedNotifier(loggerFactory.CreateLogger<HostConnectionChangedNotifier>(), notices));
        subscriptions.Subscribe(() => new HostTransportHeldBackLogger(loggerFactory.CreateLogger<HostTransportHeldBackLogger>()));
        subscriptions.Subscribe(() => new HostTransportReleasedNotifier(loggerFactory.CreateLogger<HostTransportReleasedNotifier>(), notices));
        subscriptions.Subscribe(() => new HostPrepositionChangedLogger(loggerFactory.CreateLogger<HostPrepositionChangedLogger>()));
        subscriptions.Subscribe(() => new HostCellDecidedLogger(loggerFactory.CreateLogger<HostCellDecidedLogger>())); // セルとしての窓口の判断のわけ（上位とつなぐインテグレーテッド）
    }

    /// <summary>外の相手の組へ伝えるイベントの購読（画面で知らせた空のプレートの不足。外の相手へは送らず、仮の相手の組では人が足すまねをする）。</summary>
    public static void RegisterPartners(IEventSubscriptions subscriptions, Composition.IExternalPartners partners)
    {
        ArgumentNullException.ThrowIfNull(subscriptions);
        ArgumentNullException.ThrowIfNull(partners);

        subscriptions.Subscribe(() => new EmptyPlatesShortToPartners(partners));
    }

    /// <summary>メトリクス（P2）を記録する購読（割り当てまでの時間、外との通信の失敗）。</summary>
    public static void RegisterMetrics(IEventSubscriptions subscriptions, Observability.FlowHubMetrics metrics)
    {
        ArgumentNullException.ThrowIfNull(subscriptions);
        ArgumentNullException.ThrowIfNull(metrics);

        subscriptions.Subscribe(() => new TransportAssignedMetric(metrics));
        subscriptions.Subscribe(() => new ExternalCallFailedMetric(metrics));
        subscriptions.Subscribe(() => new WorkTransferGrantFailedMetric(metrics));
        subscriptions.Subscribe(() => new ContainerTransferGrantFailedMetric(metrics));
        subscriptions.Subscribe(() => new ProcessingRequestFailedMetric(metrics));
        subscriptions.Subscribe(() => new HostConnectionChangedMetric(metrics));
    }

    public static void Register(IEventSubscriptions subscriptions, ILoggerFactory loggerFactory, INoticeBoard notices, Func<CancellationToken, Task> reloadFleet)
    {
        ArgumentNullException.ThrowIfNull(reloadFleet);
        ArgumentNullException.ThrowIfNull(subscriptions);
        ArgumentNullException.ThrowIfNull(loggerFactory);
        ArgumentNullException.ThrowIfNull(notices);

        // 配車から
        subscriptions.Subscribe(() => new TransportInterruptedNotifier(loggerFactory.CreateLogger<TransportInterruptedNotifier>(), notices));
        subscriptions.Subscribe(() => new MoveBlockedNotifier(loggerFactory.CreateLogger<MoveBlockedNotifier>(), notices));
        subscriptions.Subscribe(() => new AgvMoveRefusedLogger(loggerFactory.CreateLogger<AgvMoveRefusedLogger>()));
        subscriptions.Subscribe(() => new TransportUnassignableNotifier(loggerFactory.CreateLogger<TransportUnassignableNotifier>(), notices));
        subscriptions.Subscribe(() => new TransferOverdueNotifier(loggerFactory.CreateLogger<TransferOverdueNotifier>(), notices));
        subscriptions.Subscribe(() => new NoChargingPortAvailableNotifier(loggerFactory.CreateLogger<NoChargingPortAvailableNotifier>(), notices));
        subscriptions.Subscribe(() => new LoadedAgvWaitingForChargeNotifier(loggerFactory.CreateLogger<LoadedAgvWaitingForChargeNotifier>(), notices));
        subscriptions.Subscribe(() => new NoParkingSpaceNotifier(loggerFactory.CreateLogger<NoParkingSpaceNotifier>(), notices));
        subscriptions.Subscribe(() => new TransportReportMismatchedNotifier(loggerFactory.CreateLogger<TransportReportMismatchedNotifier>(), notices));
        subscriptions.Subscribe(() => new TransportReassignedNotifier(loggerFactory.CreateLogger<TransportReassignedNotifier>(), notices));
        subscriptions.Subscribe(() => new UnknownTransportReportedLogger(loggerFactory.CreateLogger<UnknownTransportReportedLogger>()));

        // 交通整理から
        subscriptions.Subscribe(() => new ManualStepsDroppedNotifier(loggerFactory.CreateLogger<ManualStepsDroppedNotifier>(), notices));
        subscriptions.Subscribe(() => new AgvChargingFailedNotifier(loggerFactory.CreateLogger<AgvChargingFailedNotifier>(), notices));
        subscriptions.Subscribe(() => new AgvContactLostNotifier(loggerFactory.CreateLogger<AgvContactLostNotifier>(), notices));
        subscriptions.Subscribe(() => new AgvAutoRegisteredNotifier(loggerFactory.CreateLogger<AgvAutoRegisteredNotifier>(), notices, reloadFleet));
        subscriptions.Subscribe(() => new AgvReportIgnoredNotifier(loggerFactory.CreateLogger<AgvReportIgnoredNotifier>(), notices));
        subscriptions.Subscribe(() => new AgvFaultedNotifier(loggerFactory.CreateLogger<AgvFaultedNotifier>(), notices));
        subscriptions.Subscribe(() => new AgvCommandNumbersRecountedNotifier(loggerFactory.CreateLogger<AgvCommandNumbersRecountedNotifier>(), notices));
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
        subscriptions.Subscribe(() => new ReplenishmentOverdueNotifier(loggerFactory.CreateLogger<ReplenishmentOverdueNotifier>(), notices));
        subscriptions.Subscribe(() => new ShipmentOverdueNotifier(loggerFactory.CreateLogger<ShipmentOverdueNotifier>(), notices));
        subscriptions.Subscribe(() => new UnrecordedPlateReportedNotifier(loggerFactory.CreateLogger<UnrecordedPlateReportedNotifier>(), notices));
        subscriptions.Subscribe(() => new PlateTransportWaitingNotifier(loggerFactory.CreateLogger<PlateTransportWaitingNotifier>(), notices));
        subscriptions.Subscribe(() => new ConsumableTransportWaitingNotifier(loggerFactory.CreateLogger<ConsumableTransportWaitingNotifier>(), notices));
        subscriptions.Subscribe(() => new StockerJammedNotifier(loggerFactory.CreateLogger<StockerJammedNotifier>(), notices));
        subscriptions.Subscribe(() => new ExternalCallFailedNotifier(loggerFactory.CreateLogger<ExternalCallFailedNotifier>(), notices));
        subscriptions.Subscribe(() => new TransferCompletionNotRelayedNotifier(loggerFactory.CreateLogger<TransferCompletionNotRelayedNotifier>(), notices));
        subscriptions.Subscribe(() => new DeviceRegistrationDivergedNotifier(loggerFactory.CreateLogger<DeviceRegistrationDivergedNotifier>(), notices));
        subscriptions.Subscribe(() => new StationRegistrationDivergedNotifier(loggerFactory.CreateLogger<StationRegistrationDivergedNotifier>(), notices));
        // 消耗品の管理の入れ物の記録から（消耗品のスタンダード）
        subscriptions.Subscribe(() => new ContainerTransferMismatchedNotifier(loggerFactory.CreateLogger<ContainerTransferMismatchedNotifier>(), notices));
        subscriptions.Subscribe(() => new ContainerLostNotifier(loggerFactory.CreateLogger<ContainerLostNotifier>(), notices));
        subscriptions.Subscribe(() => new ContainerTransferNotGrantedNotifier(loggerFactory.CreateLogger<ContainerTransferNotGrantedNotifier>(), notices));
        subscriptions.Subscribe(() => new ContainerTransferGrantFailedNotifier(loggerFactory.CreateLogger<ContainerTransferGrantFailedNotifier>(), notices));
        // ワークの管理から（登録の順は、前からのまま）
        subscriptions.Subscribe(() => new LoaderRegistrationDivergedNotifier(loggerFactory.CreateLogger<LoaderRegistrationDivergedNotifier>(), notices));
        subscriptions.Subscribe(() => new WorkGivenTemporaryIdNotifier(loggerFactory.CreateLogger<WorkGivenTemporaryIdNotifier>(), notices));
        subscriptions.Subscribe(() => new LoaderOverfilledNotifier(loggerFactory.CreateLogger<LoaderOverfilledNotifier>(), notices));
        // 消耗品の管理から（続き）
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
        subscriptions.Subscribe(() => new ProcessingFinishedMismatchedNotifier(loggerFactory.CreateLogger<ProcessingFinishedMismatchedNotifier>(), notices));
        subscriptions.Subscribe(() => new WorkEntryFromUnknownLoaderNotifier(loggerFactory.CreateLogger<WorkEntryFromUnknownLoaderNotifier>(), notices));
        subscriptions.Subscribe(() => new WorkTransferPermissionRepeatedNotifier(loggerFactory.CreateLogger<WorkTransferPermissionRepeatedNotifier>(), notices));
    }
}
