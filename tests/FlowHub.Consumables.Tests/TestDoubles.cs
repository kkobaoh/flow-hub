using FlowHub.BuildingBlocks;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Consumables.Application;
using FlowHub.Consumables.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.Map.Contracts;

namespace FlowHub.Consumables.Tests;

/// <summary>
/// 何も運ばない配車。搬送を頼まれたら例外にする（消耗品の管理は、搬送を頼まない）。
/// 受け渡しが済んだ知らせは覚える。
/// </summary>
internal sealed class NoDispatching : IDispatchingService
{
    public Task<TravelDistance> EstimateDistanceAsync(DistanceStart from, PanelId destination, CancellationToken cancellationToken) =>
        Task.FromResult(TravelDistance.Unreachable);

    public bool IsRunning => true;

    /// <summary>受け渡しの許可をいま出してよいか（頼み直しのテストで変える）。</summary>
    public TransferReadiness Readiness { get; set; } = TransferReadiness.Ready;

    public TransferReadiness TransferReadinessOf(TransportId id) => Readiness;

    public Task<TransportCancelResult> CancelAsync(TransportId id, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<AgvTransportRequestResult> RequestTransportFromAgvAsync(AgvTransportOrder order, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<TransportId> RequestTransportAsync(TransportOrder order, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<bool> CancelTransportAsync(TransportId id, CancellationToken cancellationToken) => throw new NotSupportedException();

    /// <summary>受け渡しが済んだと知らされた搬送（知らされた順）。</summary>
    public List<TransportId> TransferCompleted { get; } = [];

    /// <summary>受け渡しが済んだという知らせを、受けられない（例外を返す）か。</summary>
    public bool FailTransferCompleted { get; set; }

    public Task<TransferCompletionResult> ReportTransferCompletedAsync(TransportId id, CancellationToken cancellationToken)
    {
        if (FailTransferCompleted)
        {
            throw new InvalidOperationException("配車へ知らせられません。");
        }

        TransferCompleted.Add(id);
        return Task.FromResult(TransferCompletionResult.Accepted);
    }
}

/// <summary>
/// 頼まれたこと（出す消耗品、プレート、出庫）を覚えるステーション。
/// 何も設定しなければ、出す消耗品の頼みには何も返さず、ほかの頼みはすぐに受ける。
/// </summary>
internal sealed class RecordingStations : IStationGateway
{
    /// <summary>出す消耗品を頼まれたもの（頼まれた順）。</summary>
    public List<(StationSerialNumber Station, StationPickOrder Order)> Picks { get; } = [];

    /// <summary>出す消耗品の頼みに、これを返す。</summary>
    public IReadOnlyList<ConsumableId> Answer { get; set; } = [];

    /// <summary>出す消耗品の頼みに、応答を返さない（時間切れになるまで待たせる）。</summary>
    public bool HangPick { get; set; }

    /// <summary>出す消耗品の頼みを、つながらないことにする。</summary>
    public bool FailPick { get; set; }

    public Task<IReadOnlyList<ConsumableId>> PickAsync(StationSerialNumber station, StationPickOrder order, CancellationToken cancellationToken)
    {
        Picks.Add((station, order));
        return FailPick ? throw new TimeoutException("ステーションにつながらない")
            : HangPick ? WaitForeverAsync(cancellationToken)
            : Task.FromResult(Answer);
    }

    private static async Task<IReadOnlyList<ConsumableId>> WaitForeverAsync(CancellationToken cancellationToken)
    {
        await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false);
        return [];
    }

    /// <summary>プレートを頼まれたもの（頼まれた順。1回の頼みごと）。</summary>
    public List<(StationSerialNumber Station, IReadOnlyList<PlateOrder> Orders)> Requests { get; } = [];

    /// <summary>頼まれたプレート（頼まれた順。頼みをまたいで並べたもの）。</summary>
    public IReadOnlyList<PlateOrder> Orders => [.. Requests.SelectMany(r => r.Orders)];

    /// <summary>プレートの頼みを、つながらないことにする。</summary>
    public bool FailPlates { get; set; }

    /// <summary>プレートの頼みに、応答を返さない（時間切れになるまで待たせる）。</summary>
    public bool HangPlates { get; set; }

    public Task RequestPlatesAsync(StationSerialNumber station, IReadOnlyList<PlateOrder> orders, CancellationToken cancellationToken)
    {
        Requests.Add((station, orders));
        return FailPlates ? throw new TimeoutException("ステーションにつながらない")
            : HangPlates ? Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken)
            : Task.CompletedTask;
    }

    /// <summary>出庫を頼まれたもの（頼まれた順）。</summary>
    public List<(StationSerialNumber Station, ConsumableId Consumable)> Shipments { get; } = [];

    public Task RequestShipmentAsync(StationSerialNumber station, ConsumableId consumable, CancellationToken cancellationToken)
    {
        Shipments.Add((station, consumable));
        return Task.CompletedTask;
    }
}

/// <summary>補充の頼みを無視する。</summary>
internal sealed class IgnoringReplenishment : IUpstreamGateway
{
    public Task RequestReplenishmentAsync(VarietyId variety, int quantity, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task NotifySetupErrorAsync(DeviceSerialNumber device, VarietyId variety, CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>上位システムへの頼みと知らせ（補充、段取りの誤り）を覚える。</summary>
internal sealed class RecordingUpstream : IUpstreamGateway
{
    /// <summary>補充の頼み（頼まれた順）。</summary>
    public List<(VarietyId Variety, int Quantity)> Replenishments { get; } = [];

    /// <summary>段取りの誤りの知らせ（知らされた順）。</summary>
    public List<(DeviceSerialNumber Device, VarietyId Variety)> SetupErrors { get; } = [];

    public Task RequestReplenishmentAsync(VarietyId variety, int quantity, CancellationToken cancellationToken)
    {
        Replenishments.Add((variety, quantity));
        return Task.CompletedTask;
    }

    public Task NotifySetupErrorAsync(DeviceSerialNumber device, VarietyId variety, CancellationToken cancellationToken)
    {
        SetupErrors.Add((device, variety));
        return Task.CompletedTask;
    }
}

/// <summary>公開したイベントを覚えておく。</summary>
internal sealed class EventRecorder : IEventPublisher
{
    public List<IIntegrationEvent> Published { get; } = [];

    public Task PublishAsync<TEvent>(TEvent integrationEvent, CancellationToken cancellationToken)
        where TEvent : IIntegrationEvent
    {
        Published.Add(integrationEvent);
        return Task.CompletedTask;
    }
}

/// <summary>その種類のイベントを公開しようとすると失敗する（ほかは捨てる）。</summary>
internal sealed class FailingPublisher<TFailing> : IEventPublisher
    where TFailing : IIntegrationEvent
{
    public Task PublishAsync<TEvent>(TEvent integrationEvent, CancellationToken cancellationToken)
        where TEvent : IIntegrationEvent =>
        integrationEvent is TFailing ? throw new InvalidOperationException("公開に失敗しました（テスト）。") : Task.CompletedTask;
}

/// <summary>公開したイベントを捨てる。</summary>
internal sealed class IgnoringPublisher : IEventPublisher
{
    public Task PublishAsync<TEvent>(TEvent integrationEvent, CancellationToken cancellationToken)
        where TEvent : IIntegrationEvent => Task.CompletedTask;
}

/// <summary>保存を頼まれたものを、文で残す。装置とステーションの保存は、失敗させられる。</summary>
internal sealed class RecordingPersistence : IConsumablesPersistence
{
    public List<string> Calls { get; } = [];

    /// <summary>残せた束の数。</summary>
    public int Batches { get; private set; }

    /// <summary>束を1つのトランザクションのように残す：途中で失敗したら、その束で残したものを取り消して、例外を返す。</summary>
    public void SaveTogether(Action writes)
    {
        ArgumentNullException.ThrowIfNull(writes);
        var calls = Calls.Count;
        var consumables = SavedConsumables.Count;
        try
        {
            writes();
            Batches++;
        }
        catch
        {
            Calls.RemoveRange(calls, Calls.Count - calls);
            SavedConsumables.RemoveRange(consumables, SavedConsumables.Count - consumables);
            throw;
        }
    }

    public void SaveStockerSetting(DeviceSerialNumber device, IReadOnlyDictionary<VarietyId, int> counts, IReadOnlyDictionary<VarietyId, DevicePriority> priorities, IReadOnlyDictionary<int, PlatePlaceSetting> places) =>
        Calls.Add($"setting {device} {string.Join(",", counts.OrderBy(p => p.Key.Value, StringComparer.Ordinal).Select(p => $"{p.Key}={p.Value}"))}");

    public void AddExpectedArrival(ConsumableId consumable, VarietyId variety) => Calls.Add($"arrival+ {consumable} {variety}");

    public void RemoveExpectedArrival(ConsumableId consumable) => Calls.Add($"arrival- {consumable}");

    public void SaveProcessType(ProcessTypeId processType) => Calls.Add($"process {processType}");

    public void DeleteProcessType(ProcessTypeId processType) => Calls.Add($"process- {processType}");

    public void SaveKind(ConsumableKindSettings settings) => Calls.Add($"kind {settings.Kind} {settings.ProcessType} {settings.Carriage switch
    {
        PlateCarriage plate => plate.Plate.Value,
        CarrierCarriage carrier => $"{carrier.Carrier} {carrier.Capacity}",
        _ => "?",
    }}");

    public void SavePlateType(PlateTypeSettings settings) => Calls.Add($"plate {settings.Id} {settings.Capacity}");

    public void DeletePlateType(PlateTypeId plateType) => Calls.Add($"plate- {plateType}");

    public void SaveVariety(VarietyId variety, ConsumableKind kind) => Calls.Add($"variety {variety} {kind}");

    public void SaveStationSelection(StationSelectionRule rule) => Calls.Add($"selection {rule}");

    public void SavePlateCarrier(CarrierTypeId carrier) => Calls.Add($"plate-carrier {carrier}");

    public void SaveEmptyPlates(StationSerialNumber station, PlateTypeId plateType, int count, EmptyPlatesReportNumber number) => Calls.Add($"empty {station} {plateType} {count}");

    public void SavePlateRequest(PlateRequestRecord request) => Calls.Add($"plate-request {request.Id}");

    public void DeletePlateRequest(PlateRequestId request) => Calls.Add($"plate-request- {request}");

    public void SavePlacedPlate(DeviceSerialNumber device, int place, PlateTypeId plateType) => Calls.Add($"placed {device} {place}");

    public void DeletePlacedPlate(DeviceSerialNumber device, int place) => Calls.Add($"placed- {device} {place}");

    /// <summary>保存を失敗させる消耗品（失敗させるあいだ、ここに入れておく）。</summary>
    public HashSet<ConsumableId> FailOnConsumables { get; } = [];

    /// <summary>保存できた消耗品の記録（保存した順）。</summary>
    public List<StoredConsumable> SavedConsumables { get; } = [];

    public void SaveConsumable(StoredConsumable record)
    {
        ArgumentNullException.ThrowIfNull(record);
        if (FailOnConsumables.Contains(record.Id))
        {
            throw new InvalidOperationException("保存できません。");
        }

        SavedConsumables.Add(record);
    }

    public void DeleteConsumable(ConsumableId id)
    {
    }

    public void SaveOutstandingReplenishment(OutstandingReplenishment outstanding)
    {
    }

    public void SavePlateRecovery(DeviceSerialNumber device, int place, DateTimeOffset decidedAt, PlateRecoveryReason reason) => Calls.Add($"recovery {device} {place}");

    public void DeletePlateRecovery(DeviceSerialNumber device, int place) => Calls.Add($"recovery- {device} {place}");

    public void SavePlateNeededSince(DeviceSerialNumber device, int place, DateTimeOffset since) => Calls.Add($"since {device} {place}");

    public void DeletePlateNeededSince(DeviceSerialNumber device, int place) => Calls.Add($"since- {device} {place}");

    public void SavePlatePlaceToCheck(DeviceSerialNumber device, int place) => Calls.Add($"check {device} {place}");

    public void DeletePlatePlaceToCheck(DeviceSerialNumber device, int place) => Calls.Add($"check- {device} {place}");

    public void SaveRefusedStation(StationSerialNumber station) => Calls.Add($"refused {station}");

    public void DeleteRefusedStation(StationSerialNumber station) => Calls.Add($"refused- {station}");

    public void SaveSetupError(DeviceSerialNumber device, VarietyId variety) => Calls.Add($"setup-error {device} {variety}");

    public void DeleteSetupErrors(DeviceSerialNumber device) => Calls.Add($"setup-error- {device}");

    public void DeleteVariety(VarietyId variety) => Calls.Add($"variety- {variety}");

    /// <summary>装置の保存を、失敗させる。</summary>
    public bool FailOnDevice { get; set; }

    public void SaveDevice(DeviceLayout layout)
    {
        if (FailOnDevice)
        {
            throw new InvalidOperationException("保存できません。");
        }

        Calls.Add($"device {layout.Id} {layout.TransferPanel} {string.Join(",", layout.SlotsPerStocker)}");
    }

    public void DeleteDevice(DeviceSerialNumber device) => Calls.Add($"device- {device}");

    /// <summary>ステーションの保存を、失敗させる。</summary>
    public bool FailOnStation { get; set; }

    public void SaveStation(StationLayout layout)
    {
        if (FailOnStation)
        {
            throw new InvalidOperationException("保存できません。");
        }

        Calls.Add($"station {layout.Id} {layout.TransferPanel}");
    }

    public void DeleteStation(StationSerialNumber station) => Calls.Add($"station- {station}");
}

/// <summary>空のプレートの知らせに付ける番号を、1ずつ増やして出す（テストのあいだで重ならない）。</summary>
internal static class ReportNumbers
{
    private static long _last;

    public static EmptyPlatesReportNumber Next() => EmptyPlatesReportNumber.From(Interlocked.Increment(ref _last));
}
