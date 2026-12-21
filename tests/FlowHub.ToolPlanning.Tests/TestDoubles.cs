using FlowHub.Map.Contracts;
using FlowHub.BuildingBlocks;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Consumables;
using FlowHub.Consumables.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.ToolPlanning.Contracts;
using FlowHub.Equipment.Contracts;

namespace FlowHub.ToolPlanning.Tests;

/// <summary>
/// 頼まれた搬送を覚える配車。<see cref="Assigned"/> に入れた搬送は、割り当て済みとして取りやめられない。
/// </summary>
internal sealed class FakeDispatching : IDispatchingService
{
    /// <summary>パネルからパネルへの経路の距離（載せていない組は 0。null は行けない）。積んだまま止まっている AGV からは、AgvPanels のパネルから測る。</summary>
    public Dictionary<(PanelId From, PanelId To), int?> Distances { get; } = [];

    /// <summary>積んだまま止まっている AGV がいるパネル（積んだ搬送ごと）。載せていなければ、どこへも 0 で行ける。</summary>
    public Dictionary<TransportId, PanelId> AgvPanels { get; } = [];

    /// <summary>1件ずつ頼まれた距離の数。</summary>
    public int SingleDistanceRequests { get; private set; }

    /// <summary>まとめて頼まれた距離の、頼みごとの件数。</summary>
    public List<int> DistanceBatches { get; } = [];

    public Task<TravelDistance> EstimateDistanceAsync(DistanceStart from, PanelId destination, CancellationToken cancellationToken)
    {
        SingleDistanceRequests++;
        return Task.FromResult(DistanceOf(from, destination));
    }

    /// <summary>距離を見積もる前にすること（見積もっているあいだ、搬送計画はロックを持っている）。</summary>
    public Func<Task> BeforeEstimate { get; set; } = () => Task.CompletedTask;

    public async Task<IReadOnlyList<TravelDistance>> EstimateDistancesAsync(IReadOnlyList<DistanceRequest> queries, CancellationToken cancellationToken)
    {
        DistanceBatches.Add(queries.Count);
        await BeforeEstimate();
        return [.. queries.Select(q => DistanceOf(q.From, q.To))];
    }

    private TravelDistance DistanceOf(DistanceStart from, PanelId destination)
    {
        PanelId? start = from switch
        {
            DistanceFromPanel panel => panel.Panel,
            DistanceFromAgvHolding holding => AgvPanels.GetValueOrDefault(holding.LoadedBy),
            _ => throw new ArgumentOutOfRangeException(nameof(from), from, "知らない始まりです。"),
        };
        var distance = start is not null && Distances.TryGetValue((start, destination), out var known) ? known : 0;
        return distance is { } mm ? TravelDistance.Of(mm) : TravelDistance.Unreachable;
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

    /// <summary>設定すると、搬送の頼みを受け付けずに失敗する。</summary>
    public bool FailRequests { get; set; }

    /// <summary>設定すると、これが true を返した頼みだけを受け付けずに失敗する。</summary>
    public Func<TransportOrder, bool>? FailWhen { get; set; }

    /// <summary>受け付けた搬送の頼みごとの件数（頼まれた順）。</summary>
    public List<int> TransportBatches { get; } = [];

    public async Task<TransportId> RequestTransportAsync(TransportOrder order, CancellationToken cancellationToken) =>
        (await RequestTransportsAsync([order], cancellationToken))[0];

    /// <summary>本物と同じく、全部を受け付けるか、どれも受け付けないか。</summary>
    public Task<IReadOnlyList<TransportId>> RequestTransportsAsync(IReadOnlyList<TransportOrder> orders, CancellationToken cancellationToken)
    {
        if (FailRequests || (FailWhen is { } fail && orders.Any(fail)))
        {
            throw new InvalidOperationException("配車が搬送の頼みを受け付けません。");
        }

        TransportBatches.Add(orders.Count);
        var accepted = orders.Select(order => (Id: new TransportId(_nextId++), Order: order)).ToArray();
        Orders.AddRange(accepted);
        return Task.FromResult<IReadOnlyList<TransportId>>([.. accepted.Select(a => a.Id)]);
    }

    public Task<TransferCompletionResult> ReportTransferCompletedAsync(TransportId id, CancellationToken cancellationToken) => Task.FromResult(TransferCompletionResult.Accepted);

    /// <summary>AGV 自身を搬送元にした頼み（頼んだ順）。</summary>
    public List<(TransportId Id, AgvTransportOrder Order)> FromAgvOrders { get; } = [];

    /// <summary>設定すると、AGV 自身を搬送元にした頼みを「どこで止まるかわからない」で断る。</summary>
    public bool RefuseFromAgvRequests { get; set; }

    public Task<AgvTransportRequestResult> RequestTransportFromAgvAsync(AgvTransportOrder order, CancellationToken cancellationToken)
    {
        if (RefuseFromAgvRequests)
        {
            return Task.FromResult<AgvTransportRequestResult>(new AgvTransportRequestResult.Refused(AgvTransportRefusal.StopPositionUnknown));
        }

        var id = new TransportId(_nextId++);
        FromAgvOrders.Add((id, order));
        return Task.FromResult<AgvTransportRequestResult>(new AgvTransportRequestResult.Requested(id));
    }

    /// <summary>割り当てたあとでも取りやめるよう頼まれた搬送（頼まれた順）。</summary>
    public List<TransportId> CancelRequests { get; } = [];

    public Task<TransportCancelResult> CancelAsync(TransportId id, TransportCancelScope scope, CancellationToken cancellationToken)
    {
        if (scope == TransportCancelScope.BeforeAssignment)
        {
            CancelCalls++;
            if ((!Orders.Any(o => o.Id == id) && !FromAgvOrders.Any(o => o.Id == id)) || Cancelled.Contains(id))
            {
                return Task.FromResult(TransportCancelResult.UnknownTransport);
            }

            if (Assigned.Contains(id))
            {
                return Task.FromResult(TransportCancelResult.AlreadyAssigned);
            }

            Cancelled.Add(id);
            return Task.FromResult(TransportCancelResult.Canceled);
        }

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

internal sealed class NoStations : IStationGateway
{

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

    /// <summary>出す消耗品の頼みが届いたら終わる。</summary>
    public TaskCompletionSource PickReceived { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public async Task<IReadOnlyList<ConsumableId>> PickAsync(StationSerialNumber station, StationPickOrder order, CancellationToken cancellationToken)
    {
        Picks.Add((station, order));
        PickReceived.TrySetResult();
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

    public Task RequestShipmentAsync(StationSerialNumber station, ConsumableId consumable, CancellationToken cancellationToken)
    {
        Shipments.Add(consumable);
        return Task.CompletedTask;
    }
}

internal sealed class RecordingReplenishment : IUpstreamGateway
{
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

/// <summary>消耗品の管理が出した受け渡しの許可を覚える、受け渡しの窓口（Equipment）の代わり。完了は、テストが消耗品の管理に直接渡す。</summary>
internal sealed class RecordingTransferDesk : ITransferDesk
{
    public List<(TransferPartner Partner, TransportId Transport, TransferSide Side, TransferContents Contents)> Grants { get; } = [];

    public Task GrantAsync(string requester, TransferPartner partner, TransportId transport, TransferSide side, TransferContents contents, CancellationToken cancellationToken)
    {
        Grants.Add((partner, transport, side, contents));
        return Task.CompletedTask;
    }

    public Task<TransferReportResult> ReportTransferCompletedAsync(TransportId transport, TransferSide side, TransferredItems transferred, CancellationToken cancellationToken) =>
        throw new NotSupportedException("テストは、完了を消耗品の管理に直接渡します。");
}

/// <summary>配車に渡す「受け渡しの相手」の参照（書き方は Equipment の <see cref="TransferPartnerReference"/> にだけ置く）。</summary>
internal static class Endpoint
{
    public static string Device(string serialNumber) => TransferPartnerReference.Of(new DeviceSerialNumber(serialNumber));

    public static string Station(string serialNumber) => TransferPartnerReference.Of(new StationSerialNumber(serialNumber));
}
