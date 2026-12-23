using System.Diagnostics.CodeAnalysis;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Consumables.Contracts;
using FlowHub.Consumables.Domain;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.Map.Contracts;

namespace FlowHub.Consumables.Application;

/// <summary>
/// 消耗品の、今の様子。
/// </summary>
/// <param name="Variety">品種。未登録の ID を仮に登録したもの（照合のエラーなど）は、わからないので null。</param>
/// <param name="Kind">消耗品の種類。ステーションで読み取った未登録の ID など、わからなければ null。</param>
/// <param name="Check">記録と現物が合わず、人の確認が要るか（要確認なら、ステーションで届ける候補にしない）と、そのわけ。</param>
public sealed record ConsumableView(
    ConsumableId Id,
    VarietyId? Variety,
    ConsumableKind? Kind,
    ConsumableCondition Condition,
    ConsumableLocation Location,
    NeedsCheckReason Check = NeedsCheckReason.NotNeeded)
{
    /// <summary>人の確認が要る。</summary>
    public bool NeedsCheck => Check != NeedsCheckReason.NotNeeded;

    internal static ConsumableView From(ConsumableItem item) => new(item.Id, item.Variety, item.Kind, item.Condition, item.Location, item.Check);
}

/// <summary>
/// 受け渡しの完了の通知を受けた結果。通知の ID を正として所在を更新し、食い違いを返す（ログに残し、画面で警告する）。
/// </summary>
/// <param name="Missing">頼んだのに、通知に入っていなかった消耗品。所在は変えていない。</param>
/// <param name="Unexpected">頼んでいないのに、通知に入っていた消耗品。所在は通知のとおりに更新した。</param>
/// <param name="UnknownIds">登録されていない消耗品の ID。</param>
public sealed record TransferReport(
    IReadOnlyList<ConsumableId> Missing,
    IReadOnlyList<ConsumableId> Unexpected,
    IReadOnlyList<ConsumableId> UnknownIds)
{
    public bool HasMismatch => Missing.Count > 0 || Unexpected.Count > 0 || UnknownIds.Count > 0;
}

/// <summary>
/// 消耗品の管理の窓口。消耗品の所在を持ち、装置やステーションとの受け渡しをとりもつ。
/// </summary>
/// <remarks>
/// <para>
/// 搬送計画のために、不足と回収の判断、ステーションの在庫、届ける・回収する予約、補充の頼みの口も持つ。
/// 判断にかかわる在庫が変わったら <see cref="StockChanged"/> で知らせる（予約は搬送計画自身が行うので知らせない）。
/// </para>
/// <para>
/// ここは入り口だけで、中身は役割ごとのクラスにある。どの役割も、1つの状態（<see cref="ConsumablesState"/>）を、その1つのロックの下で読み書きする。
/// ステーションとのやり取りは <see cref="StationDesk"/> に集めてある（ステーションの仕様が決まったら、そこを差し替える）。
/// </para>
/// </remarks>
public sealed class ConsumablesService : IConsumablesLayout, IConsumablesStock, IConsumableRecordDesk, IPlateTransports, IDisposable
{
    /// <summary>消耗品の搬送を頼むときの要求元。この要求元の搬送のイベントだけを扱う。</summary>
    public const string Requester = ConsumablesTransports.Requester;

    private readonly ConsumablesState _state;
    private readonly ConsumablesOutbound _outbound;
    private readonly StationDesk _stationDesk;
    private readonly PlanningDesk _planning;
    private readonly PlateLogistics _plates;
    private readonly TransferPermissions _transfers;
    private readonly DeviceReports _deviceReports;
    private readonly ConfigurationEditor _configuration;
    private readonly EquipmentEditor _equipment;
    private readonly StatusReader _status;
    private readonly ManualEntries _manual;

    public ConsumablesService(
        IDispatchingService dispatching,
        ITransferDesk transfers,
        IStationGateway stations,
        IUpstreamGateway upstream,
        IEventPublisher publisher,
        TimeProvider timeProvider,
        IConsumablesPersistence? persistence = null,
        IConsumableHistoryStore? history = null,
        IDeviceRegistry? deviceRegistry = null,
        IStationRegistry? stationRegistry = null,
        IDiscardedConsumableStore? discarded = null)
    {
        _outbound = new ConsumablesOutbound(publisher, timeProvider);
        _state = new ConsumablesState(timeProvider, persistence, history ?? NoConsumableHistory.Instance, discarded ?? NoDiscardedConsumables.Instance, _outbound);
        _stationDesk = new StationDesk(_state, _outbound, stations, transfers);
        _planning = new PlanningDesk(_state, _outbound, upstream);
        _plates = new PlateLogistics(_state, _outbound, _stationDesk, _planning, transfers);
        _transfers = new TransferPermissions(_state, _outbound, dispatching, transfers, _stationDesk, _plates);
        _deviceReports = new DeviceReports(_state, _outbound, upstream, _plates);
        _configuration = new ConfigurationEditor(_state, _outbound, _stationDesk, _plates);
        _equipment = new EquipmentEditor(_state, _configuration, deviceRegistry, stationRegistry);
        _status = new StatusReader(_state, deviceRegistry);
        _manual = new ManualEntries(_state, _outbound);
    }

    /// <summary>外部（装置、ステーション、上位システム）との通信を待つ時間。過ぎたら失敗として扱い、自動ではやり直さない。</summary>
    public TimeSpan ExternalCallTimeout
    {
        get => _outbound.ExternalCallTimeout;
        init => _outbound.ExternalCallTimeout = value;
    }

    /// <inheritdoc cref="StationDesk.PickTimeout"/>
    public TimeSpan PickTimeout
    {
        get => _stationDesk.PickTimeout;
        init => _stationDesk.PickTimeout = value;
    }

    /// <inheritdoc cref="StationDesk.PlateAnswerTimeout"/>
    public TimeSpan PlateAnswerTimeout
    {
        get => _stationDesk.PlateAnswerTimeout;
        init => _stationDesk.PlateAnswerTimeout = value;
    }

    /// <inheritdoc cref="ShipmentWatch.After"/>
    public TimeSpan ShipmentOverdueAfter
    {
        get => _state.ShipmentWatch.After;
        init => _state.ShipmentWatch.After = value;
    }

    /// <inheritdoc cref="ReplenishmentWatch.After"/>
    public TimeSpan ReplenishmentOverdueAfter
    {
        get => _state.ReplenishmentWatch.After;
        init => _state.ReplenishmentWatch.After = value;
    }

    /// <inheritdoc cref="PickRetry.After"/>
    public TimeSpan PickRetryAfter
    {
        get => _state.PickRetry.After;
        init => _state.PickRetry.After = value;
    }

    public void Dispose() => _state.Dispose();

    // ---- タイマー（ConsumablesTimers） ----

    /// <summary>
    /// タイマーの処理（プレートの応答待ち、補充の待ち）で起きた例外を渡す口をつなぐ（組み立てが、ログと画面で知らせる処理を渡す。自動ではやり直さない）。
    /// </summary>
    /// <param name="onFailure">どの処理か（人が読む名前）と、起きた例外を受け取る。</param>
    public void AttachTimerFailures(Func<string, Exception, Task> onFailure) => _state.Timers.AttachFailures(onFailure);

    /// <summary>
    /// タイマーなど、リクエストの外で状態を変えたあとに呼ぶ後始末をつなぐ（組み立てが、イベントを届ける処理を渡す）。
    /// </summary>
    public void AttachAfterBackgroundWork(Func<CancellationToken, Task> afterWork) => _state.Timers.AttachAfterBackgroundWork(afterWork);

    /// <summary>今走っているタイマーの処理が、すべて終わるまで待つ（テストや、時刻を手で進めるシミュレーションのため）。</summary>
    public Task WhenTimersIdleAsync() => _state.Timers.WhenIdleAsync();

    // ---- 構成の読み込みと編集（ConfigurationEditor） ----

    /// <inheritdoc cref="ConfigurationEditor.LoadConfiguration"/>
    public IReadOnlyList<ConsumableId> LoadConfiguration(ConsumablesConfiguration configuration) => _configuration.LoadConfiguration(configuration);

    /// <inheritdoc cref="ConfigurationEditor.PlatesLostOnRestart"/>
    public IReadOnlyList<PlateRequestRecord> PlatesLostOnRestart => _configuration.PlatesLostOnRestart;

    /// <inheritdoc cref="ConfigurationEditor.RegisterVariety"/>
    public void RegisterVariety(VarietyId variety, ConsumableKind kind) => _configuration.RegisterVariety(variety, kind);

    public void RegisterDevice(DeviceLayout layout) => _configuration.RegisterDevice(layout);

    public void RegisterStation(StationLayout layout) => _configuration.RegisterStation(layout);

    public void RegisterProcessType(ProcessTypeId processType) => _configuration.RegisterProcessType(processType);

    public void RegisterPlateType(PlateTypeSettings settings) => _configuration.RegisterPlateType(settings);

    /// <inheritdoc cref="ConfigurationEditor.RegisterKind"/>
    public void RegisterKind(ConsumableKindSettings settings) => _configuration.RegisterKind(settings);

    /// <inheritdoc cref="ConfigurationEditor.RegisterConsumable"/>
    public void RegisterConsumable(ConsumableId id, VarietyId variety, ConsumableKind kind, ConsumableCondition condition, ConsumableLocation location) =>
        _configuration.RegisterConsumable(id, variety, kind, condition, location);

    /// <inheritdoc cref="ConfigurationEditor.RegisterExpectedArrival"/>
    public void RegisterExpectedArrival(ConsumableId id, VarietyId variety) => _configuration.RegisterExpectedArrival(id, variety);

    /// <inheritdoc cref="ConfigurationEditor.SetStockerSettingAsync(DeviceSerialNumber, IReadOnlyDictionary{VarietyId, int}, CancellationToken)"/>
    public Task<StockerSettingResult> SetStockerSettingAsync(DeviceSerialNumber device, IReadOnlyDictionary<VarietyId, int> counts, CancellationToken cancellationToken) =>
        _configuration.SetStockerSettingAsync(device, counts, cancellationToken);

    /// <inheritdoc cref="ConfigurationEditor.SetStockerSettingAsync(DeviceSerialNumber, IReadOnlyDictionary{VarietyId, int}, IReadOnlyDictionary{VarietyId, DevicePriority}, CancellationToken)"/>
    public Task<StockerSettingResult> SetStockerSettingAsync(
        DeviceSerialNumber device, IReadOnlyDictionary<VarietyId, int> counts, IReadOnlyDictionary<VarietyId, DevicePriority> priorities, CancellationToken cancellationToken) =>
        _configuration.SetStockerSettingAsync(device, counts, priorities, cancellationToken);

    /// <inheritdoc cref="ConfigurationEditor.SetStockerSettingAsync(DeviceSerialNumber, IReadOnlyDictionary{VarietyId, int}, IReadOnlyDictionary{VarietyId, DevicePriority}, IReadOnlyDictionary{int, PlatePlaceSetting}, CancellationToken)"/>
    public Task<StockerSettingResult> SetStockerSettingAsync(
        DeviceSerialNumber device,
        IReadOnlyDictionary<VarietyId, int> counts,
        IReadOnlyDictionary<VarietyId, DevicePriority> priorities,
        IReadOnlyDictionary<int, PlatePlaceSetting> places,
        CancellationToken cancellationToken) =>
        _configuration.SetStockerSettingAsync(device, counts, priorities, places, cancellationToken);

    /// <inheritdoc cref="ConfigurationEditor.SetPlateCarrierAsync"/>
    public Task<ConfigurationChangeResult> SetPlateCarrierAsync(CarrierTypeId carrier, CancellationToken cancellationToken) =>
        _configuration.SetPlateCarrierAsync(carrier, cancellationToken);

    /// <inheritdoc cref="ConfigurationEditor.SetStationSelectionAsync"/>
    public Task<ConfigurationChangeResult> SetStationSelectionAsync(StationSelectionRule rule, CancellationToken cancellationToken) =>
        _configuration.SetStationSelectionAsync(rule, cancellationToken);

    /// <inheritdoc cref="ConfigurationEditor.AddProcessTypeAsync"/>
    public Task<ConfigurationChangeResult> AddProcessTypeAsync(ProcessTypeId processType, CancellationToken cancellationToken) =>
        _configuration.AddProcessTypeAsync(processType, cancellationToken);

    /// <inheritdoc cref="ConfigurationEditor.DeleteProcessTypeAsync"/>
    public Task<ConfigurationChangeResult> DeleteProcessTypeAsync(ProcessTypeId processType, CancellationToken cancellationToken) =>
        _configuration.DeleteProcessTypeAsync(processType, cancellationToken);

    /// <inheritdoc cref="ConfigurationEditor.UpdateKindAsync"/>
    public Task<ConfigurationChangeResult> UpdateKindAsync(ConsumableKindSettings settings, CancellationToken cancellationToken) =>
        _configuration.UpdateKindAsync(settings, cancellationToken);

    /// <inheritdoc cref="ConfigurationEditor.AddPlateTypeAsync"/>
    public Task<ConfigurationChangeResult> AddPlateTypeAsync(PlateTypeSettings settings, CancellationToken cancellationToken) =>
        _configuration.AddPlateTypeAsync(settings, cancellationToken);

    /// <inheritdoc cref="ConfigurationEditor.UpdatePlateTypeAsync"/>
    public Task<ConfigurationChangeResult> UpdatePlateTypeAsync(PlateTypeSettings settings, CancellationToken cancellationToken) =>
        _configuration.UpdatePlateTypeAsync(settings, cancellationToken);

    /// <inheritdoc cref="ConfigurationEditor.DeletePlateTypeAsync"/>
    public Task<ConfigurationChangeResult> DeletePlateTypeAsync(PlateTypeId plateType, CancellationToken cancellationToken) =>
        _configuration.DeletePlateTypeAsync(plateType, cancellationToken);

    /// <inheritdoc cref="ConfigurationEditor.AddVarietyAsync"/>
    public Task<ConfigurationChangeResult> AddVarietyAsync(VarietyId variety, ConsumableKind kind, CancellationToken cancellationToken) =>
        _configuration.AddVarietyAsync(variety, kind, cancellationToken);

    /// <inheritdoc cref="ConfigurationEditor.UpdateVarietyAsync"/>
    public Task<ConfigurationChangeResult> UpdateVarietyAsync(VarietyId variety, ConsumableKind kind, CancellationToken cancellationToken) =>
        _configuration.UpdateVarietyAsync(variety, kind, cancellationToken);

    /// <inheritdoc cref="ConfigurationEditor.DeleteVarietyAsync"/>
    public Task<ConfigurationChangeResult> DeleteVarietyAsync(VarietyId variety, CancellationToken cancellationToken) =>
        _configuration.DeleteVarietyAsync(variety, cancellationToken);

    /// <inheritdoc cref="ConfigurationEditor.AddExpectedArrivalAsync"/>
    public Task<ConfigurationChangeResult> AddExpectedArrivalAsync(ConsumableId id, VarietyId variety, CancellationToken cancellationToken) =>
        _configuration.AddExpectedArrivalAsync(id, variety, cancellationToken);

    /// <inheritdoc cref="ConfigurationEditor.RemoveExpectedArrivalAsync"/>
    public Task<ConfigurationChangeResult> RemoveExpectedArrivalAsync(ConsumableId id, CancellationToken cancellationToken) =>
        _configuration.RemoveExpectedArrivalAsync(id, cancellationToken);

    // ---- 装置とステーションの構成（EquipmentEditor） ----

    /// <inheritdoc cref="EquipmentEditor.AddDeviceAsync(DeviceLayout, IReadOnlySet{PanelId}, CancellationToken)"/>
    public Task<ConfigurationChangeResult> AddDeviceAsync(DeviceLayout layout, IReadOnlySet<PanelId> transferPanels, CancellationToken cancellationToken) =>
        _equipment.AddDeviceAsync(layout, transferPanels, cancellationToken);

    /// <inheritdoc cref="EquipmentEditor.AddDeviceAsync(DeviceLayout, DeviceKind, IReadOnlySet{PanelId}, CancellationToken)"/>
    public Task<ConfigurationChangeResult> AddDeviceAsync(DeviceLayout layout, DeviceKind kind, IReadOnlySet<PanelId> transferPanels, CancellationToken cancellationToken) =>
        _equipment.AddDeviceAsync(layout, kind, transferPanels, cancellationToken);

    /// <inheritdoc cref="EquipmentEditor.UpdateDeviceAsync(DeviceLayout, IReadOnlySet{PanelId}, CancellationToken)"/>
    public Task<ConfigurationChangeResult> UpdateDeviceAsync(DeviceLayout layout, IReadOnlySet<PanelId> transferPanels, CancellationToken cancellationToken) =>
        _equipment.UpdateDeviceAsync(layout, transferPanels, cancellationToken);

    /// <inheritdoc cref="EquipmentEditor.UpdateDeviceAsync(DeviceLayout, DeviceKind, IReadOnlySet{PanelId}, CancellationToken)"/>
    public Task<ConfigurationChangeResult> UpdateDeviceAsync(DeviceLayout layout, DeviceKind kind, IReadOnlySet<PanelId> transferPanels, CancellationToken cancellationToken) =>
        _equipment.UpdateDeviceAsync(layout, kind, transferPanels, cancellationToken);

    /// <inheritdoc cref="EquipmentEditor.DeleteDeviceAsync"/>
    public Task<ConfigurationChangeResult> DeleteDeviceAsync(DeviceSerialNumber device, CancellationToken cancellationToken) =>
        _equipment.DeleteDeviceAsync(device, cancellationToken);

    /// <inheritdoc cref="EquipmentEditor.AddStationAsync"/>
    public Task<ConfigurationChangeResult> AddStationAsync(StationLayout layout, IReadOnlySet<PanelId> transferPanels, CancellationToken cancellationToken) =>
        _equipment.AddStationAsync(layout, transferPanels, cancellationToken);

    /// <inheritdoc cref="EquipmentEditor.UpdateStationAsync"/>
    public Task<ConfigurationChangeResult> UpdateStationAsync(StationLayout layout, IReadOnlySet<PanelId> transferPanels, CancellationToken cancellationToken) =>
        _equipment.UpdateStationAsync(layout, transferPanels, cancellationToken);

    /// <inheritdoc cref="EquipmentEditor.DeleteStationAsync"/>
    public Task<ConfigurationChangeResult> DeleteStationAsync(StationSerialNumber station, CancellationToken cancellationToken) =>
        _equipment.DeleteStationAsync(station, cancellationToken);

    // ---- 搬送計画への口（PlanningDesk） ----

    /// <inheritdoc cref="PlanningDesk.Devices"/>
    public IReadOnlyList<DeviceSerialNumber> Devices => _planning.Devices;

    /// <inheritdoc cref="PlanningDesk.Stations"/>
    public IReadOnlyList<StationSerialNumber> Stations => _planning.Stations;

    public TransferEndpoint DeviceEndpoint(DeviceSerialNumber device) => _planning.DeviceEndpoint(device);

    public TransferEndpoint StationEndpoint(StationSerialNumber station) => _planning.StationEndpoint(station);

    /// <inheritdoc cref="PlanningDesk.CarrierTypes"/>
    public IReadOnlyList<CarrierTypeId> CarrierTypes => _planning.CarrierTypes;

    /// <inheritdoc cref="PlanningDesk.KindOf"/>
    public ConsumableKind KindOf(VarietyId variety) => _planning.KindOf(variety);

    /// <inheritdoc cref="PlanningDesk.StationSelection"/>
    public StationSelectionRule StationSelection => _planning.StationSelection;

    /// <inheritdoc cref="PlanningDesk.PlateCarrier"/>
    public PlateCarrier PlateCarrier => _planning.PlateCarrier;

    /// <inheritdoc cref="PlanningDesk.ContainerSetup"/>
    public ContainerSetup ContainerSetup() => _planning.ContainerSetup();

    /// <inheritdoc cref="PlanningDesk.StationsHandling"/>
    public IReadOnlyList<StationSerialNumber> StationsHandling(ConsumableKind kind) => _planning.StationsHandling(kind);

    /// <inheritdoc cref="PlanningDesk.OriginOf"/>
    public ConsumableOrigin OriginOf(ConsumableId id) => _planning.OriginOf(id);

    /// <inheritdoc cref="PlanningDesk.SettingsOf"/>
    public ConsumableKindSettings SettingsOf(ConsumableKind kind) => _planning.SettingsOf(kind);

    public ConsumableView GetConsumable(ConsumableId id) => _planning.GetConsumable(id);

    /// <inheritdoc cref="PlanningDesk.TryGetConsumable"/>
    public bool TryGetConsumable(ConsumableId id, [NotNullWhen(true)] out ConsumableView? view) => _planning.TryGetConsumable(id, out view);

    ConsumableLocation IConsumablesStock.LocationOf(ConsumableId id) => _planning.LocationOf(id);

    ConsumableVariety IConsumablesStock.VarietyOrUnknown(ConsumableId id) => _planning.VarietyOrUnknown(id);

    IReadOnlyList<ConsumableKind> IConsumablesStock.KindsOf(IReadOnlyList<ConsumableId> ids) => _planning.KindsOf(ids);

    /// <inheritdoc cref="PlanningDesk.EvaluateDevice"/>
    public DeviceNeeds EvaluateDevice(DeviceSerialNumber device) => _planning.EvaluateDevice(device);

    /// <inheritdoc cref="PlanningDesk.ReadPlanningSnapshot"/>
    public PlanningSnapshot ReadPlanningSnapshot() => _planning.ReadPlanningSnapshot();

    /// <inheritdoc cref="PlanningDesk.EvaluateWithoutRequest"/>
    public RequestNeeds EvaluateWithoutRequest(DeviceSerialNumber device, IReadOnlyList<ConsumableId> cargo) => _planning.EvaluateWithoutRequest(device, cargo);

    /// <inheritdoc cref="PlanningDesk.GetStationStock"/>
    public IReadOnlyList<StationStock> GetStationStock(VarietyId variety) => _planning.GetStationStock(variety);

    /// <inheritdoc cref="PlanningDesk.GetCarried"/>
    public IReadOnlyList<CarriedConsumable> GetCarried(TransportId transport) => _planning.GetCarried(transport);

    /// <inheritdoc cref="PlanningDesk.ReserveForDelivery"/>
    public void ReserveForDelivery(DeviceSerialNumber device, IReadOnlyList<ConsumableId> ids) => _planning.ReserveForDelivery(device, ids);

    /// <inheritdoc cref="PlanningDesk.ReserveForRecovery"/>
    public void ReserveForRecovery(IReadOnlyList<ConsumableId> ids) => _planning.ReserveForRecovery(ids);

    /// <inheritdoc cref="PlanningDesk.ReleaseReservations"/>
    public void ReleaseReservations(IReadOnlyList<ConsumableId> ids) => _planning.ReleaseReservations(ids);

    /// <inheritdoc cref="PlanningDesk.RequestReplenishmentAsync(VarietyId, int, CancellationToken)"/>
    public Task RequestReplenishmentAsync(VarietyId variety, int quantity, CancellationToken cancellationToken) =>
        _planning.RequestReplenishmentAsync(variety, quantity, cancellationToken);

    /// <inheritdoc cref="PlanningDesk.ResetReplenishmentWaitAsync"/>
    public Task<ReplenishmentResetResult> ResetReplenishmentWaitAsync(VarietyId variety, CancellationToken cancellationToken) =>
        _planning.ResetReplenishmentWaitAsync(variety, cancellationToken);

    /// <inheritdoc cref="PlanningDesk.RequestReplenishmentAsync(VarietyId, int, OutboundCalls, CancellationToken)"/>
    public Task RequestReplenishmentAsync(VarietyId variety, int quantity, OutboundCalls outbox, CancellationToken cancellationToken) =>
        _planning.RequestReplenishmentAsync(variety, quantity, outbox, cancellationToken);

    /// <inheritdoc cref="PlanningDesk.PriorityOf"/>
    public DevicePriority PriorityOf(DeviceSerialNumber device, VarietyId variety) => _planning.PriorityOf(device, variety);

    /// <inheritdoc cref="PlanningDesk.NotifyTransportWaitingAsync"/>
    public Task NotifyTransportWaitingAsync(IReadOnlyList<ConsumableId> consumables, TransportWaitReason reason, CancellationToken cancellationToken) =>
        _planning.NotifyTransportWaitingAsync(consumables, reason, cancellationToken);

    public Task NotifyStockerJamsAsync(IReadOnlyList<StockerJam> jams, CancellationToken cancellationToken) =>
        _planning.NotifyStockerJamsAsync(jams, cancellationToken);

    // ---- 受け渡しの許可と完了（TransferPermissions） ----

    /// <inheritdoc cref="TransferPermissions.OnTransferPermissionRequestedAsync"/>
    internal Task OnTransferPermissionRequestedAsync(TransferPermissionRequested requested, CancellationToken cancellationToken) =>
        _transfers.OnTransferPermissionRequestedAsync(requested, cancellationToken);

    /// <inheritdoc cref="TransferPermissions.RetryTransferPermissionAsync"/>
    public Task<PermissionRetryResult> RetryTransferPermissionAsync(TransportId transport, CancellationToken cancellationToken) =>
        _transfers.RetryTransferPermissionAsync(transport, cancellationToken);

    /// <inheritdoc cref="TransferPermissions.RefusedTransfers"/>
    public IReadOnlyList<RefusedTransfer> RefusedTransfers() => _transfers.RefusedTransfers();

    /// <inheritdoc cref="TransferPermissions.OnTransportCanceledAsync"/>
    internal Task OnTransportCanceledAsync(TransportCanceled canceled, CancellationToken cancellationToken) =>
        _transfers.OnTransportCanceledAsync(canceled, cancellationToken);

    /// <inheritdoc cref="TransferPermissions.AbandonTransferAsync"/>
    public Task AbandonTransferAsync(TransportId transport, CancellationToken cancellationToken) =>
        _transfers.AbandonTransferAsync(transport, cancellationToken);

    /// <inheritdoc cref="TransferPermissions.ReportTransferCompletedAsync(TransportId, IReadOnlyList{ConsumableId}, CancellationToken)"/>
    public Task<TransferReport> ReportTransferCompletedAsync(TransportId transport, IReadOnlyList<ConsumableId> transferred, CancellationToken cancellationToken) =>
        _transfers.ReportTransferCompletedAsync(transport, transferred, cancellationToken);

    /// <inheritdoc cref="TransferPermissions.ReportTransferCompletedAsync(TransportId, TransferSide?, IReadOnlyList{ConsumableId}, CancellationToken)"/>
    internal Task<TransferReport> ReportTransferCompletedAsync(TransportId transport, TransferSide side, IReadOnlyList<ConsumableId> transferred, CancellationToken cancellationToken) =>
        _transfers.ReportTransferCompletedAsync(transport, side, transferred, cancellationToken);

    // ---- 装置の知らせ（DeviceReports） ----

    /// <inheritdoc cref="DeviceReports.RequestDiscardAsync"/>
    public Task RequestDiscardAsync(DeviceSerialNumber device, ConsumableId id, CancellationToken cancellationToken) =>
        _deviceReports.RequestDiscardAsync(device, id, cancellationToken);

    /// <inheritdoc cref="DeviceReports.ReportTakenIntoProcessingAsync"/>
    public Task<NotificationReport> ReportTakenIntoProcessingAsync(DeviceSerialNumber device, ConsumableId id, CancellationToken cancellationToken) =>
        _deviceReports.ReportTakenIntoProcessingAsync(device, id, cancellationToken);

    /// <inheritdoc cref="DeviceReports.ReportStoredInStockerAsync"/>
    public Task<NotificationReport> ReportStoredInStockerAsync(DeviceSerialNumber device, ConsumableId id, SlotRef slot, CancellationToken cancellationToken) =>
        _deviceReports.ReportStoredInStockerAsync(device, id, slot, cancellationToken);

    /// <inheritdoc cref="DeviceReports.ReportReturnedToStockerAsync"/>
    public Task<NotificationReport> ReportReturnedToStockerAsync(DeviceSerialNumber device, ConsumableId id, SlotRef slot, CancellationToken cancellationToken) =>
        _deviceReports.ReportReturnedToStockerAsync(device, id, slot, cancellationToken);

    /// <inheritdoc cref="DeviceReports.ReportReturnedToPlateAsync"/>
    public Task<NotificationReport> ReportReturnedToPlateAsync(DeviceSerialNumber device, ConsumableId id, int place, CancellationToken cancellationToken) =>
        _deviceReports.ReportReturnedToPlateAsync(device, id, place, cancellationToken);

    /// <inheritdoc cref="DeviceReports.ReportIdMismatchAsync"/>
    public Task ReportIdMismatchAsync(DeviceSerialNumber device, SlotRef slot, ConsumableId readId, CancellationToken cancellationToken) =>
        _deviceReports.ReportIdMismatchAsync(device, slot, readId, cancellationToken);

    /// <inheritdoc cref="DeviceReports.ReportReplacedAsync"/>
    public Task ReportReplacedAsync(DeviceSerialNumber device, SlotRef slot, ConsumableId newId, CancellationToken cancellationToken) =>
        _deviceReports.ReportReplacedAsync(device, slot, newId, cancellationToken);

    /// <inheritdoc cref="DeviceReports.ReportSetupRequestedAsync"/>
    public Task ReportSetupRequestedAsync(DeviceSerialNumber device, VarietyId variety, CancellationToken cancellationToken) =>
        _deviceReports.ReportSetupRequestedAsync(device, variety, cancellationToken);

    // ---- ステーション（StationDesk） ----

    /// <inheritdoc cref="StationDesk.ReportReadAtStationAsync"/>
    public Task<NotificationReport> ReportReadAtStationAsync(StationSerialNumber station, ConsumableId id, CancellationToken cancellationToken) =>
        _stationDesk.ReportReadAtStationAsync(station, id, cancellationToken);

    /// <inheritdoc cref="StationDesk.CorrectAtStationAsync"/>
    public Task<CorrectionResult> CorrectAtStationAsync(ConsumableId id, VarietyId variety, ConsumableCondition condition, OperatorName by, CancellationToken cancellationToken) =>
        _stationDesk.CorrectAtStationAsync(id, variety, condition, by, cancellationToken);

    /// <inheritdoc cref="StationDesk.RequestShipmentAsync(ConsumableId, OperatorName, CancellationToken)"/>
    public Task<ShipmentResult> RequestShipmentAsync(ConsumableId id, OperatorName by, CancellationToken cancellationToken) =>
        _stationDesk.RequestShipmentAsync(id, by, cancellationToken);

    /// <inheritdoc cref="StationDesk.RequestShipmentAsync(ConsumableId, OperatorName, OutboundCalls, CancellationToken)"/>
    public Task<ShipmentResult> RequestShipmentAsync(ConsumableId id, OperatorName by, OutboundCalls outbox, CancellationToken cancellationToken) =>
        _stationDesk.RequestShipmentAsync(id, by, outbox, cancellationToken);

    /// <inheritdoc cref="StationDesk.CancelShipmentAsync"/>
    public Task<ShipmentCancelResult> CancelShipmentAsync(ConsumableId id, OperatorName by, CancellationToken cancellationToken) =>
        _stationDesk.CancelShipmentAsync(id, by, cancellationToken);

    /// <inheritdoc cref="StationDesk.ReportShippedFromStationAsync"/>
    public Task<NotificationReport> ReportShippedFromStationAsync(StationSerialNumber station, ConsumableId id, CancellationToken cancellationToken) =>
        _stationDesk.ReportShippedFromStationAsync(station, id, cancellationToken);

    /// <inheritdoc cref="StationDesk.ReportDiscardedFromStationAsync"/>
    public Task<NotificationReport> ReportDiscardedFromStationAsync(StationSerialNumber station, ConsumableId id, CancellationToken cancellationToken) =>
        _stationDesk.ReportDiscardedFromStationAsync(station, id, cancellationToken);

    /// <inheritdoc cref="StationDesk.PickAtStationAsync"/>
    public Task<StationPickResult> PickAtStationAsync(StationSerialNumber station, DeviceSerialNumber device, StationPickOrder order, CancellationToken cancellationToken) =>
        _stationDesk.PickAtStationAsync(station, device, order, cancellationToken);

    /// <inheritdoc cref="StationDesk.ReservePickedAsync"/>
    public Task<StationPickResult> ReservePickedAsync(StationSerialNumber station, DeviceSerialNumber device, StationPickOrder order, IReadOnlyList<ConsumableId> picked, CancellationToken cancellationToken) =>
        _stationDesk.ReservePickedAsync(station, device, order, picked, cancellationToken);

    /// <inheritdoc cref="StationDesk.PlateStationCandidates"/>
    public IReadOnlyList<PlateStationCandidate> PlateStationCandidates(PlateNeed need) => _stationDesk.PlateStationCandidates(need);

    /// <inheritdoc cref="StationDesk.PlateLackOf"/>
    public PlateLack PlateLackOf(PlateNeed need) => _stationDesk.PlateLackOf(need);

    /// <inheritdoc cref="StationDesk.RequestPlatesAsync(StationSerialNumber, IReadOnlyList{PlateNeed}, CancellationToken)"/>
    public Task<IReadOnlyList<PlateRequestId>> RequestPlatesAsync(StationSerialNumber station, IReadOnlyList<PlateNeed> needs, CancellationToken cancellationToken) =>
        _stationDesk.RequestPlatesAsync(station, needs, cancellationToken);

    /// <inheritdoc cref="StationDesk.RequestPlatesAsync(StationSerialNumber, IReadOnlyList{PlateNeed}, OutboundCalls, CancellationToken)"/>
    public Task<IReadOnlyList<PlateRequestId>> RequestPlatesAsync(StationSerialNumber station, IReadOnlyList<PlateNeed> needs, OutboundCalls outbox, CancellationToken cancellationToken) =>
        _stationDesk.RequestPlatesAsync(station, needs, outbox, cancellationToken);

    /// <inheritdoc cref="StationDesk.ReportPlateAnswerAsync"/>
    public Task ReportPlateAnswerAsync(PlateRequestId request, PlateAnswer answer, CancellationToken cancellationToken) =>
        _stationDesk.ReportPlateAnswerAsync(request, answer, cancellationToken);

    /// <inheritdoc cref="StationDesk.ReportPlateMadeAsync"/>
    public Task ReportPlateMadeAsync(PlateRequestId request, IReadOnlyList<ConsumableId> made, CancellationToken cancellationToken) =>
        _stationDesk.ReportPlateMadeAsync(request, made, cancellationToken);

    /// <inheritdoc cref="StationDesk.EmptyPlates"/>
    public int EmptyPlates(StationSerialNumber station, PlateTypeId plateType) => _stationDesk.EmptyPlates(station, plateType);

    /// <inheritdoc cref="StationDesk.ReportEmptyPlatesAsync"/>
    public Task<EmptyPlatesReportResult> ReportEmptyPlatesAsync(
        StationSerialNumber station, PlateTypeId plateType, int count, EmptyPlatesReportNumber number, CancellationToken cancellationToken) =>
        _stationDesk.ReportEmptyPlatesAsync(station, plateType, count, number, cancellationToken);

    // ---- プレート（PlateLogistics） ----

    /// <inheritdoc cref="PlateLogistics.PlateNeeds"/>
    public IReadOnlyList<PlateNeed> PlateNeeds() => _plates.PlateNeeds();

    /// <inheritdoc cref="PlateLogistics.NotifyPlateShortageAsync(PlateNeed, PlateLack, CancellationToken)"/>
    public Task NotifyPlateShortageAsync(PlateNeed need, PlateLack lack, CancellationToken cancellationToken) =>
        _plates.NotifyPlateShortageAsync(need, lack, cancellationToken);

    /// <inheritdoc cref="PlateLogistics.NotifyPlateShortageAsync(PlateNeed, PlateLack, OutboundCalls, CancellationToken)"/>
    public Task NotifyPlateShortageAsync(PlateNeed need, PlateLack lack, OutboundCalls outbox, CancellationToken cancellationToken) =>
        _plates.NotifyPlateShortageAsync(need, lack, outbox, cancellationToken);

    /// <inheritdoc cref="PlateLogistics.TryGetPlacedPlate"/>
    public bool TryGetPlacedPlate(DeviceSerialNumber device, int place, [NotNullWhen(true)] out PlateTypeId? plateType) =>
        _plates.TryGetPlacedPlate(device, place, out plateType);

    /// <inheritdoc cref="PlateLogistics.PlateRequest"/>
    public PlateRequestRecord? PlateRequest(PlateRequestId request) => _plates.PlateRequest(request);

    bool IPlateTransports.TryGetPlateRequest(PlateRequestId request, [NotNullWhen(true)] out PlateRequestRecord? record) =>
        _plates.TryGetPlateRequest(request, out record);

    /// <inheritdoc cref="PlateLogistics.PlatesToDeliver"/>
    public IReadOnlyList<PlateRequestRecord> PlatesToDeliver() => _plates.PlatesToDeliver();

    /// <inheritdoc cref="PlateLogistics.StalePlateDeliveries"/>
    public IReadOnlyList<PlateRequestRecord> StalePlateDeliveries() => _plates.StalePlateDeliveries();

    bool IPlateTransports.TryGetPlateLoadedBy(TransportId loadedBy, [NotNullWhen(true)] out PlateRequestRecord? record) =>
        _plates.TryGetPlateLoadedBy(loadedBy, out record);

    /// <inheritdoc cref="PlateLogistics.PlateDestinationsFor"/>
    public IReadOnlyList<PlateDestination> PlateDestinationsFor(PlateRequestId request) => _plates.PlateDestinationsFor(request);

    /// <inheritdoc cref="PlateLogistics.RedirectPlate"/>
    public void RedirectPlate(PlateRequestId request, DeviceSerialNumber device, int place) => _plates.RedirectPlate(request, device, place);

    /// <inheritdoc cref="PlateLogistics.NotePlateDeliveryRequested"/>
    public void NotePlateDeliveryRequested(PlateRequestId request, TransportId transport) => _plates.NotePlateDeliveryRequested(request, transport);

    /// <inheritdoc cref="PlateLogistics.NotePlateDeliveryCanceled"/>
    public void NotePlateDeliveryCanceled(PlateRequestId request) => _plates.NotePlateDeliveryCanceled(request);

    /// <inheritdoc cref="PlateLogistics.CanDeliverToRequestedPlace"/>
    public bool CanDeliverToRequestedPlace(PlateRequestId request) => _plates.CanDeliverToRequestedPlace(request);

    /// <inheritdoc cref="PlateLogistics.BlockedPlateDeliveries"/>
    public IReadOnlyList<PlateRequestRecord> BlockedPlateDeliveries() => _plates.BlockedPlateDeliveries();

    /// <inheritdoc cref="PlateLogistics.ReleaseMadePlate"/>
    public void ReleaseMadePlate(PlateRequestId request) => _plates.ReleaseMadePlate(request);

    /// <inheritdoc cref="PlateLogistics.ReportPlateRecoveryRequestedAsync"/>
    public Task ReportPlateRecoveryRequestedAsync(DeviceSerialNumber device, int place, CancellationToken cancellationToken) =>
        _plates.ReportPlateRecoveryRequestedAsync(device, place, cancellationToken);

    /// <inheritdoc cref="PlateLogistics.NotifyPlateWaitingAsync"/>
    public Task NotifyPlateWaitingAsync(DeviceSerialNumber device, int place, PlateWaitReason reason, CancellationToken cancellationToken) =>
        _plates.NotifyPlateWaitingAsync(device, place, reason, cancellationToken);

    /// <inheritdoc cref="PlateLogistics.PlatesToRecover"/>
    public IReadOnlyList<PlateRecovery> PlatesToRecover() => _plates.PlatesToRecover();

    /// <inheritdoc cref="PlateLogistics.NotePlateRecoveryRequested"/>
    public void NotePlateRecoveryRequested(DeviceSerialNumber device, int place, TransportId transport) => _plates.NotePlateRecoveryRequested(device, place, transport);

    /// <inheritdoc cref="PlateLogistics.NotePlateRecoveryCanceled"/>
    public void NotePlateRecoveryCanceled(DeviceSerialNumber device, int place) => _plates.NotePlateRecoveryCanceled(device, place);

    /// <inheritdoc cref="PlateLogistics.PlateRecoveriesWaitingForProcessing"/>
    public IReadOnlyList<(DeviceSerialNumber Device, int Place)> PlateRecoveriesWaitingForProcessing() => _plates.PlateRecoveriesWaitingForProcessing();

    /// <inheritdoc cref="PlateLogistics.PlatePlacesAwaitingCheck"/>
    public IReadOnlyList<(DeviceSerialNumber Device, int Place)> PlatePlacesAwaitingCheck() => _plates.PlatePlacesAwaitingCheck();

    /// <inheritdoc cref="PlateLogistics.ResolvePlaceCheckAsync"/>
    public Task<PlaceCheckResult> ResolvePlaceCheckAsync(DeviceSerialNumber device, int place, CancellationToken cancellationToken) =>
        _plates.ResolvePlaceCheckAsync(device, place, cancellationToken);

    // ---- 手入力と指名（ManualEntries） ----

    /// <inheritdoc cref="ManualEntries.RegisterManuallyAsync"/>
    public Task<ManualEntryResult> RegisterManuallyAsync(
        ConsumableId id, VarietyId variety, ConsumableCondition condition, ConsumableLocation location, OperatorName by, CancellationToken cancellationToken) =>
        _manual.RegisterManuallyAsync(id, variety, condition, location, by, cancellationToken);

    /// <inheritdoc cref="ManualEntries.EditManuallyAsync"/>
    public Task<ManualEntryResult> EditManuallyAsync(
        ConsumableId id, VarietyId variety, ConsumableCondition condition, ConsumableLocation location, OperatorName by, CancellationToken cancellationToken) =>
        _manual.EditManuallyAsync(id, variety, condition, location, by, cancellationToken);

    /// <inheritdoc cref="ManualEntries.DeleteManuallyAsync"/>
    public Task<ManualEntryResult> DeleteManuallyAsync(ConsumableId id, OperatorName by, CancellationToken cancellationToken) =>
        _manual.DeleteManuallyAsync(id, by, cancellationToken);

    /// <inheritdoc cref="ManualEntries.Designate"/>
    public DesignationResult Designate(DeviceSerialNumber device, ConsumableId id, OperatorName by) => _manual.Designate(device, id, by);

    /// <inheritdoc cref="ManualEntries.CancelDesignation"/>
    public void CancelDesignation(ConsumableId id, OperatorName by) => _manual.CancelDesignation(id, by);

    /// <inheritdoc cref="ManualEntries.IsDesignated"/>
    public bool IsDesignated(ConsumableId id) => _manual.IsDesignated(id);

    /// <inheritdoc cref="ManualEntries.GetDesignated"/>
    public IReadOnlyList<ConsumableId> GetDesignated(DeviceSerialNumber device, VarietyId variety) => _manual.GetDesignated(device, variety);

    // ---- 画面に出す様子と、これまでの動き（StatusReader） ----

    /// <inheritdoc cref="StatusReader.ReadStatuses"/>
    public ConsumablesStatuses ReadStatuses() => _status.ReadStatuses();

    /// <inheritdoc cref="StatusReader.ReadConsumables"/>
    public IReadOnlyList<ConsumableRecord> ReadConsumables() => _status.ReadConsumables();

    /// <inheritdoc cref="StatusReader.ReadConfiguration"/>
    public ConsumablesConfigurationView ReadConfiguration() => _status.ReadConfiguration();

    /// <inheritdoc cref="StatusReader.ReadHistory"/>
    public ConsumableHistoryPage ReadHistory(ConsumableId id, int skip, int take) => _status.ReadHistory(id, skip, take);

    /// <inheritdoc cref="StatusReader.TryFindDiscarded"/>
    public bool TryFindDiscarded(ConsumableId id, [NotNullWhen(true)] out DiscardedConsumable? discarded) => _status.TryFindDiscarded(id, out discarded);

    /// <inheritdoc cref="StatusReader.PurgeHistory"/>
    public void PurgeHistory(TimeSpan retention) => _status.PurgeHistory(retention);
}
