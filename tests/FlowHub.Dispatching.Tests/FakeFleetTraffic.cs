using FlowHub.Map;
using FlowHub.Map.Contracts;
using FlowHub.Routing;
using FlowHub.Routing.Contracts;
using FlowHub.Traffic;
using FlowHub.Traffic.Contracts;
using FlowHub.Dispatching.Contracts;

namespace FlowHub.Dispatching.Tests;

/// <summary>複数台の AGV を置ける交通整理の偽物。頼まれた移動を記録する。移動コストは決めておける（決めていなければ 10秒）。</summary>
internal sealed class FakeFleetTraffic : ITrafficService
{
    public Dictionary<AgvSerialNumber, AgvView> Agvs { get; } = [];

    public HashSet<PanelId> ReservedByOthers { get; } = [];

    public Dictionary<(AgvSerialNumber Agv, PanelId To), TimeSpan> Costs { get; } = [];

    public List<(AgvSerialNumber Agv, PanelId To, string CorrelationId)> Moves { get; } = [];

    public AgvView GetAgv(AgvSerialNumber id) => Agvs[id];

    public MoveEstimate EstimateMoveCost(AgvSerialNumber id, PanelId destination) =>
        MoveEstimate.Of(Costs.TryGetValue((id, destination), out var cost) ? cost : TimeSpan.FromSeconds(10));

    public bool IsReservedByOther(PanelId panel, AgvSerialNumber self) => ReservedByOthers.Contains(panel);

    public Task<MoveResult> MoveAgvAsync(AgvSerialNumber id, PanelId destination, MoveDeadline neededBy, string correlationId, CancellationToken cancellationToken)
    {
        Moves.Add((id, destination, correlationId));
        return Task.FromResult(MoveResult.Started);
    }

    public Task LowerCarrierAsync(AgvSerialNumber id, string correlationId, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task RaiseCarrierAsync(AgvSerialNumber id, string correlationId, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task<bool> ChangeControlStatusAsync(AgvSerialNumber id, ControlStatus target, PositionReset position, CancellationToken cancellationToken) =>
        ChangeControlStatusAsync(id, target, position, _ => { }, cancellationToken);

    public Task<bool> ChangeControlStatusAsync(AgvSerialNumber id, ControlStatus target, PositionReset position, Action<ControlStatus> checkPermission, CancellationToken cancellationToken)
    {
        checkPermission(Agvs[id].Control);
        Agvs[id] = Agvs[id] with { Control = target };
        return Task.FromResult(true);
    }

    public void SetEvacuationEnabled(bool enabled)
    {
    }

    public void SetHasTransport(AgvSerialNumber id, bool hasTransport)
    {
    }

    public Task StopAgvAsync(AgvSerialNumber id, string correlationId, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>AGV を置く。走っているなら、止まれる最初の位置も渡す。</summary>
    public void Set(AgvSerialNumber id, PanelId at, PanelId? stopsAt = null, ControlStatus control = ControlStatus.Auto, bool canTravelSpecialTransfer = false) =>
        Agvs[id] = new AgvView(id, AgvPosition.At(at, new Heading(0)), stopsAt is null ? AgvState.Idle : AgvState.Moving, CarrierRaised: true, CumulativeDistanceMm: 0, control)
        {
            StopsAt = AgvPosition.At(stopsAt ?? at, new Heading(0)),
            CanTravelSpecialTransfer = canTravelSpecialTransfer,
        };
}
