using FlowHub.Dispatching.Application;
using FlowHub.Dispatching.Contracts;
using FlowHub.Map.Contracts;
using FlowHub.Traffic.Contracts;
using static FlowHub.Dispatching.Tests.DispatchingServiceFixture;

namespace FlowHub.Dispatching.Tests;

/// <summary>配車の窓口のテスト：急ぎの搬送への付け替え。</summary>
public class DispatchingReassignmentTests
{
    // ---- 急ぎの搬送への付け替え（docs/domain/dispatching.md「急ぎの搬送への付け替え」） ----

    [Fact]
    public async Task 優先度の高い搬送が来たら搬送元へ移動中のAGVを付け替え外した搬送は割り当て待ちに戻して知らせる()
    {
        var (service, traffic, events) = await Setup(A);
        var first = await service.RequestTransportAsync(Order(), None);
        traffic.SetAgv(A, AgvState.Moving); // 搬送元へ走っている

        var urgent = await service.RequestTransportAsync(Order(60) with { Priority = TransportPriority.Rank(1), SourcePanel = CP, SourceEndpoint = "station-2" }, None);

        Assert.Equal((Agv, CP), (traffic.Moves[^1].Agv, traffic.Moves[^1].To)); // 急ぎの搬送元へ行き先を変える
        Assert.Equal(
            [(first, (TransportProgress)new WaitingForAgv()), (urgent, new AssignedTo(Agv, AssignedTransportStage.MovingToSource, Paused: false))],
            service.ListTransports().Select(t => (t.Transport, t.Progress)));
        var reassigned = Assert.Single(events.Of<TransportReassigned>());
        Assert.Equal((Agv, first, urgent), (reassigned.Agv, reassigned.Released, reassigned.Transport));

        // 割り当てたことは、搬送ごとに知らせる（外した搬送は、割り当て待ちに戻しただけで、頼んだ側には知らせない）
        Assert.Equal([(first, Agv), (urgent, Agv)], events.Of<TransportAssigned>().Select(a => (a.Transport, a.Agv)));

        // 着いたら、急ぎの搬送を進める
        await service.OnAgvArrivedAsync(new AgvArrived(Meta(), Agv, CP), None);
        Assert.Equal([Agv], traffic.Lowers);
    }

    [Fact]
    public async Task 緊急停止中のAGVは付け替えない()
    {
        var (service, traffic, events) = await Setup(A);
        await service.RequestTransportAsync(Order(), None);
        traffic.SetAgv(A, AgvState.EmergencyStopped);

        await service.RequestTransportAsync(Order() with { Priority = TransportPriority.Rank(1) }, None);

        Assert.Single(traffic.Moves);
        Assert.Empty(events.Of<TransportReassigned>());
    }
}
