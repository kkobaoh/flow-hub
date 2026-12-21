using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Dispatching.Application;
using FlowHub.Map;
using FlowHub.Map.Contracts;
using FlowHub.Traffic.Contracts;
using Microsoft.Extensions.Time.Testing;

namespace FlowHub.Dispatching.Tests;

/// <summary>公開されたイベントを、公開された順に覚える。</summary>
internal sealed class RecordingPublisher : IEventPublisher
{
    public List<IIntegrationEvent> Published { get; } = [];

    public Task PublishAsync<TEvent>(TEvent integrationEvent, CancellationToken cancellationToken)
        where TEvent : IIntegrationEvent
    {
        Published.Add(integrationEvent);
        return Task.CompletedTask;
    }

    public IEnumerable<T> Of<T>() => Published.OfType<T>();
}

/// <summary>公開されたイベントを捨てる（イベントを確かめないテストのため）。</summary>
internal sealed class IgnoringPublisher : IEventPublisher
{
    public Task PublishAsync<TEvent>(TEvent integrationEvent, CancellationToken cancellationToken)
        where TEvent : IIntegrationEvent => Task.CompletedTask;
}

/// <summary>
/// 交通整理の偽物。複数台の AGV を置ける。頼まれたこと（移動、キャリアの上げ下げ、停止、切り替え）を記録する。
/// 移動コストは決めておける（決めていなければ 10秒）。
/// </summary>
internal sealed class FakeTraffic : ITrafficService
{
    /// <summary><see cref="SetAgv"/> が置く AGV（1台だけを使うテストのため）。</summary>
    public static readonly AgvSerialNumber SingleAgv = new("AG0001");

    public Dictionary<AgvSerialNumber, AgvView> Agvs { get; } = [];

    public HashSet<PanelId> ReservedByOthers { get; } = [];

    public Dictionary<(AgvSerialNumber Agv, PanelId To), TimeSpan> Costs { get; } = [];

    /// <summary>移動コストを見積もると「行けない」になる行き先（向きのせいで出られない、など）。</summary>
    public HashSet<PanelId> Unreachable { get; } = [];

    public MoveResult NextMoveResult { get; set; } = MoveResult.Started;

    /// <summary>動かそうとすると「経路がない」になる AGV と行き先（<see cref="NextMoveResult"/> より先に見る）。</summary>
    public HashSet<(AgvSerialNumber Agv, PanelId To)> NoRouteTo { get; } = [];

    public List<(AgvSerialNumber Agv, PanelId To, string CorrelationId)> Moves { get; } = [];

    /// <summary>動かすときに渡された、搬送の必要時刻（Moves と同じ順）。</summary>
    public List<DateTimeOffset?> NeededBys { get; } = [];

    public List<AgvSerialNumber> Lowers { get; } = [];

    public List<AgvSerialNumber> Raises { get; } = [];

    /// <summary>頼まれた移動とキャリアの上げ下げ（頼まれた順。「move 行き先」「lower」「raise」）。</summary>
    public List<string> Calls { get; } = [];

    public List<(AgvSerialNumber Agv, ControlStatus Target)> ControlChanges { get; } = [];

    /// <summary>通り道を塞いでいる AGV をどかしてよいかの切り替え（切り替えた順）。</summary>
    public List<bool> EvacuationChanges { get; } = [];

    /// <summary>搬送があるかの知らせ（知らせた順）。</summary>
    public List<(AgvSerialNumber Agv, bool HasTransport)> TransportHolds { get; } = [];

    /// <summary>止めた AGV（止めた順）。</summary>
    public List<AgvSerialNumber> Stops { get; } = [];

    public AgvView GetAgv(AgvSerialNumber id) => Agvs[id];

    public MoveEstimate EstimateMoveCost(AgvSerialNumber id, PanelId destination) =>
        Unreachable.Contains(destination)
            ? MoveEstimate.Unreachable
            : MoveEstimate.Of(Costs.TryGetValue((id, destination), out var cost) ? cost : TimeSpan.FromSeconds(10));

    public bool IsReservedByOther(PanelId panel, AgvSerialNumber self) => ReservedByOthers.Contains(panel);

    public Task<MoveResult> MoveAgvAsync(AgvSerialNumber id, PanelId destination, MoveDeadline neededBy, string correlationId, CancellationToken cancellationToken)
    {
        Moves.Add((id, destination, correlationId));
        NeededBys.Add(neededBy is MoveNeededBy deadline ? deadline.Time : null);
        Calls.Add($"move {destination}");
        return Task.FromResult(NoRouteTo.Contains((id, destination)) ? MoveResult.NoRoute : NextMoveResult);
    }

    /// <summary>搬送の移動（搬送があることを覚えて動かす）を頼まれた AGV と行き先（頼まれた順）。</summary>
    public List<(AgvSerialNumber Agv, PanelId Destination)> TransportMoves { get; } = [];

    /// <summary>本物と同じく、搬送があることを知らせてから動かしたのと同じに扱う（知らせと移動の両方に残す）。</summary>
    public async Task<MoveResult> MoveAgvForTransportAsync(AgvSerialNumber id, PanelId destination, MoveDeadline neededBy, string correlationId, CancellationToken cancellationToken)
    {
        TransportMoves.Add((id, destination));
        await SetHasTransportAsync(id, true, cancellationToken);
        return await MoveAgvAsync(id, destination, neededBy, correlationId, cancellationToken);
    }

    public Task LowerCarrierAsync(AgvSerialNumber id, string correlationId, CancellationToken cancellationToken)
    {
        Lowers.Add(id);
        Calls.Add("lower");
        return Task.CompletedTask;
    }

    public Task RaiseCarrierAsync(AgvSerialNumber id, string correlationId, CancellationToken cancellationToken)
    {
        Raises.Add(id);
        Calls.Add("raise");
        return Task.CompletedTask;
    }

    /// <summary>次の「どかしてよいか」の切り替えで投げる例外（1回だけ。交通整理を呼べなかったときを作るため）。</summary>
    public Exception? FailNextEvacuationChange { get; set; }

    public Task SetEvacuationEnabledAsync(bool enabled, CancellationToken cancellationToken)
    {
        if (FailNextEvacuationChange is { } failure)
        {
            FailNextEvacuationChange = null;
            throw failure;
        }

        EvacuationChanges.Add(enabled);
        return Task.CompletedTask;
    }

    /// <summary>次の「搬送があるか」の知らせで投げる例外（1回だけ。割り当ての途中の失敗を作るため）。</summary>
    public Exception? FailNextSetHasTransport { get; set; }

    public Task SetHasTransportAsync(AgvSerialNumber id, bool hasTransport, CancellationToken cancellationToken)
    {
        if (FailNextSetHasTransport is { } failure)
        {
            FailNextSetHasTransport = null;
            throw failure;
        }

        TransportHolds.Add((id, hasTransport));
        return Task.CompletedTask;
    }

    public Task StopAgvAsync(AgvSerialNumber id, string correlationId, CancellationToken cancellationToken)
    {
        Stops.Add(id);
        return Task.CompletedTask;
    }

    public Task<bool> ChangeControlStatusAsync(AgvSerialNumber id, ControlStatus target, PositionReset position, CancellationToken cancellationToken) =>
        ChangeControlStatusAsync(id, target, position, _ => { }, cancellationToken);

    public Task<bool> ChangeControlStatusAsync(AgvSerialNumber id, ControlStatus target, PositionReset position, Action<ControlStatus> checkPermission, CancellationToken cancellationToken)
    {
        checkPermission(Agvs[id].Control);
        ControlChanges.Add((id, target));
        Agvs[id] = Agvs[id] with { Control = target };
        return Task.FromResult(true);
    }

    /// <summary>1台だけを使うテストの AGV（<see cref="SingleAgv"/>）を置く。コントロールステータスはオートに戻る。</summary>
    public void SetAgv(PanelId at, AgvState state = AgvState.Idle, bool carrierRaised = true) =>
        Agvs[SingleAgv] = new AgvView(SingleAgv, AgvPosition.At(at, new Heading(0)), state, carrierRaised, CumulativeDistanceMm: 0);

    /// <summary>AGV を置く。走っているなら、止まれる最初の位置も渡す。</summary>
    public void Set(AgvSerialNumber id, PanelId at, PanelId? stopsAt = null, ControlStatus control = ControlStatus.Auto, bool canTravelSpecialTransfer = false) =>
        Agvs[id] = new AgvView(id, AgvPosition.At(at, new Heading(0)), stopsAt is null ? AgvState.Idle : AgvState.Moving, CarrierRaised: true, CumulativeDistanceMm: 0, control)
        {
            StopsAt = AgvPosition.At(stopsAt ?? at, new Heading(0)),
            CanTravelSpecialTransfer = canTravelSpecialTransfer,
        };
}

/// <summary>テストの準備の小道具（マップ、時計、AGV の登録）。</summary>
internal static class TestSetup
{
    /// <summary>パネルとつながりから作ったマップを公開した、DB に残さないマップ置き場。</summary>
    public static IMapEditor PublishedMap(IReadOnlyList<Panel> panels, IReadOnlyList<Connection> connections)
    {
        var store = InMemoryMap.Create();
        store.Publish(MapSnapshot.Create(panels, connections).Snapshot!);
        return store;
    }

    /// <summary>決まった時刻から始まる時計でイベントのメタデータを作る。</summary>
    public static EventMetadata Meta(DateTimeOffset now) => EventMetadata.CreateRoot("test", new FakeTimeProvider(now));

    /// <summary>充電残量がわかっている AGV にする（100% の通知を届ける）。</summary>
    public static Task ReportFullBatteryAsync(DispatchingService service, AgvSerialNumber agv, DateTimeOffset now) =>
        service.OnAgvBatteryChangedAsync(new AgvBatteryChanged(Meta(now), agv, 100), CancellationToken.None);
}
