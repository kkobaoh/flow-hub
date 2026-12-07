using FlowHub.Map.Contracts;
using FlowHub.BuildingBlocks;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Consumables;
using FlowHub.Consumables.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.ToolPlanning.Contracts;
using FlowHub.Equipment.Contracts;

namespace FlowHub.ToolPlanning.Tests;

/// <summary>時刻を手で進められる。</summary>
internal sealed class ManualTimeProvider(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;

    public override DateTimeOffset GetUtcNow() => Now;
}

/// <summary>
/// 頼まれた搬送を覚える配車。<see cref="Assigned"/> に入れた搬送は、割り当て済みとして取りやめられない。
/// </summary>
internal sealed class FakeDispatching : IDispatchingService
{
    /// <summary>パネルからパネルへの経路の距離（載せていない組は 0。null は行けない）。積んだまま止まっている AGV からは、AgvPanels のパネルから測る。</summary>
    public Dictionary<(PanelId From, PanelId To), int?> Distances { get; } = [];

    /// <summary>積んだまま止まっている AGV がいるパネル（積んだ搬送ごと）。載せていなければ、どこへも 0 で行ける。</summary>
    public Dictionary<TransportId, PanelId> AgvPanels { get; } = [];

    public Task<TravelDistance> EstimateDistanceAsync(DistanceStart from, PanelId destination, CarrierTypeId carrier, CancellationToken cancellationToken)
    {
        PanelId? start = from switch
        {
            DistanceFromPanel panel => panel.Panel,
            DistanceFromAgvHolding holding => AgvPanels.GetValueOrDefault(holding.LoadedBy),
            _ => throw new ArgumentOutOfRangeException(nameof(from), from, "知らない始まりです。"),
        };
        var distance = start is not null && Distances.TryGetValue((start, destination), out var known) ? known : 0;
        return Task.FromResult(distance is { } mm ? TravelDistance.Of(mm) : TravelDistance.Unreachable);
    }

    private long _nextId = 1;

    /// <summary>運転状態がスタートか。</summary>
    public bool IsRunning { get; set; } = true;

    public TransferReadiness TransferReadinessOf(TransportId id) => TransferReadiness.Ready;

    public List<(TransportId Id, TransportOrder Order)> Orders { get; } = [];

    public List<TransportId> Cancelled { get; } = [];

    public HashSet<TransportId> Assigned { get; } = [];

    public int CancelCalls { get; private set; }

    /// <summary>取りやめずに残っている、AGV 自身を搬送元にした頼み（頼んだ順）。</summary>
    public IEnumerable<AgvTransportOrder> ActiveFromAgvOrders => FromAgvOrders.Where(o => !Cancelled.Contains(o.Id)).Select(o => o.Order);

    /// <summary>取りやめずに残っている要求（頼んだ順）。</summary>
    public IEnumerable<TransportOrder> ActiveOrders => Orders.Where(o => !Cancelled.Contains(o.Id)).Select(o => o.Order);

    public Task<TransportId> RequestTransportAsync(TransportOrder order, CancellationToken cancellationToken)
    {
        var id = new TransportId(_nextId++);
        Orders.Add((id, order));
        return Task.FromResult(id);
    }

    public Task<bool> CancelTransportAsync(TransportId id, CancellationToken cancellationToken)
    {
        CancelCalls++;
        if ((!Orders.Any(o => o.Id == id) && !FromAgvOrders.Any(o => o.Id == id)) || Cancelled.Contains(id))
        {
            throw new InvalidOperationException($"搬送 {id} はありません。");
        }

        if (Assigned.Contains(id))
        {
            return Task.FromResult(false);
        }

        Cancelled.Add(id);
        return Task.FromResult(true);
    }

    public Task ReportTransferCompletedAsync(TransportId id, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>AGV 自身を搬送元にした頼み（頼んだ順）。</summary>
    public List<(TransportId Id, AgvTransportOrder Order)> FromAgvOrders { get; } = [];

    public Task<TransportId> RequestTransportFromAgvAsync(AgvTransportOrder order, CancellationToken cancellationToken)
    {
        var id = new TransportId(_nextId++);
        FromAgvOrders.Add((id, order));
        return Task.FromResult(id);
    }

    /// <summary>割り当てたあとでも取りやめるよう頼まれた搬送（頼まれた順）。</summary>
    public List<TransportId> CancelRequests { get; } = [];

    public Task<TransportCancelResult> CancelAsync(TransportId id, CancellationToken cancellationToken)
    {
        CancelRequests.Add(id);
        Cancelled.Add(id);
        return Task.FromResult(TransportCancelResult.Canceled);
    }

    /// <summary>今残っている要求を、すべて割り当て済みにする。</summary>
    public void AssignAll()
    {
        foreach (var id in Orders.Select(o => o.Id).Concat(FromAgvOrders.Select(o => o.Id)).Where(id => !Cancelled.Contains(id)))
        {
            Assigned.Add(id);
        }
    }
}

internal sealed class NoDevices : IDeviceGateway
{
    public Task GrantPlateTransferAsync(DeviceSerialNumber device, TransportId transport, TransferSide side, int place, IReadOnlyList<ConsumableId> cargo, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task GrantTransferAsync(DeviceSerialNumber device, TransportId transport, TransferSide side, IReadOnlyList<CargoSlot> cargo, CancellationToken cancellationToken) =>
        Task.CompletedTask;
}

internal sealed class NoStations : IStationGateway
{
    public Task GrantPlateTransferAsync(StationSerialNumber station, TransportId transport, TransferSide side, PlateRequestId request, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>頼まれたプレート（頼まれた順）。</summary>
    public List<(StationSerialNumber Station, PlateOrder Order)> PlateOrders { get; } = [];

    private IConsumablesPlanning? _records;

    /// <summary>出す消耗品を頼まれたもの（頼まれた順）。</summary>
    public List<(StationSerialNumber Station, StationPickOrder Order)> Picks { get; } = [];

    /// <summary>出す消耗品の頼みに、記録の在庫から先入れ先出しで答えるようにする（つながなければ、何も返さない）。</summary>
    public void PickFrom(IConsumablesPlanning records) => _records = records;

    /// <summary>設定すると、出す消耗品の頼みに、これを返す。</summary>
    public IReadOnlyList<ConsumableId>? Answer { get; set; }

    /// <summary>設定すると、出す消耗品の頼みに、これが終わるまで答えない。</summary>
    public TaskCompletionSource? Hold { get; set; }

    public async Task<IReadOnlyList<ConsumableId>> PickAsync(StationSerialNumber station, StationPickOrder order, CancellationToken cancellationToken)
    {
        Picks.Add((station, order));
        if (Hold is { } hold)
        {
            await hold.Task.ConfigureAwait(false);
        }

        return Pick(station, order);
    }

    private IReadOnlyList<ConsumableId> Pick(StationSerialNumber station, StationPickOrder order)
    {
        if (Answer is not null || _records is null)
        {
            return Answer ?? [];
        }

        var picked = new List<ConsumableId>(order.Designated);
        foreach (var count in order.Counts)
        {
            var designated = order.Designated.Count(id => _records.VarietyOrUnknown(id) == ConsumableVariety.Of(count.Variety));
            picked.AddRange(_records.GetStationStock(count.Variety)
                .Where(s => s.Station == station && !picked.Contains(s.Consumable))
                .Select(s => s.Consumable)
                .Take(count.Count - designated));
        }

        return picked;
    }

    public Task RequestPlatesAsync(StationSerialNumber station, IReadOnlyList<PlateOrder> orders, CancellationToken cancellationToken)
    {
        PlateOrders.AddRange(orders.Select(o => (station, o)));
        return Task.CompletedTask;
    }

    public List<ConsumableId> Shipments { get; } = [];

    public Task GrantTransferAsync(StationSerialNumber station, TransportId transport, TransferSide side, IReadOnlyList<ConsumableId> cargo, CancellationToken cancellationToken) =>
        Task.CompletedTask;

    public Task RequestShipmentAsync(StationSerialNumber station, ConsumableId consumable, CancellationToken cancellationToken)
    {
        Shipments.Add(consumable);
        return Task.CompletedTask;
    }
}

internal sealed class RecordingReplenishment : IUpstreamGateway
{
    public List<(StationSerialNumber Station, PlateTypeId PlateType)> EmptyShort { get; } = [];

    public Task NotifyEmptyPlatesShortAsync(StationSerialNumber station, PlateTypeId plateType, CancellationToken cancellationToken)
    {
        EmptyShort.Add((station, plateType));
        return Task.CompletedTask;
    }

    public List<(VarietyId Variety, int Quantity)> Requests { get; } = [];

    /// <summary>設定すると、補充の頼みの応答を、これが終わるまで待たせる。</summary>
    public TaskCompletionSource? Hold { get; set; }

    /// <summary>補充の頼みが届いたら終わる。</summary>
    public TaskCompletionSource Received { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task RequestReplenishmentAsync(VarietyId variety, int quantity, CancellationToken cancellationToken)
    {
        Requests.Add((variety, quantity));
        Received.TrySetResult();
        return Hold?.Task ?? Task.CompletedTask;
    }

    public Task NotifySetupErrorAsync(DeviceSerialNumber device, VarietyId variety, CancellationToken cancellationToken) => Task.CompletedTask;
}

internal sealed class IgnoringPublisher : IEventPublisher
{
    public Task PublishAsync<TEvent>(TEvent integrationEvent, CancellationToken cancellationToken)
        where TEvent : IIntegrationEvent => Task.CompletedTask;
}

/// <summary>空のプレートの知らせに付ける番号を、1ずつ増やして出す（テストのあいだで重ならない）。</summary>
internal static class ReportNumbers
{
    private static long _last;

    public static EmptyPlatesReportNumber Next() => EmptyPlatesReportNumber.From(Interlocked.Increment(ref _last));
}

/// <summary>公開したイベントを覚える。</summary>
internal sealed class RecordingEvents : IEventPublisher
{
    public List<IIntegrationEvent> Published { get; } = [];

    public Task PublishAsync<TEvent>(TEvent integrationEvent, CancellationToken cancellationToken)
        where TEvent : IIntegrationEvent
    {
        Published.Add(integrationEvent);
        return Task.CompletedTask;
    }
}
