using FlowHub.Dispatching.Application;
using FlowHub.Dispatching.Contracts;
using FlowHub.Map.Contracts;
using FlowHub.Traffic.Contracts;
using static FlowHub.Dispatching.Tests.DispatchingServiceFixture;

namespace FlowHub.Dispatching.Tests;

/// <summary>配車の窓口のテスト：搬送の一覧と、割り当て済みの搬送の様子（画面に出す）。</summary>
public class DispatchingListingTests
{
    // ---- 搬送の一覧（画面に出す） ----

    [Fact]
    public async Task 搬送の一覧は待ち行列と割り当て済みの搬送を番号の順に出し終わったものは出さない()
    {
        var (service, traffic, _) = await Setup(A);
        var first = await service.RequestTransportAsync(Order(20), None); // AGV を割り当てる
        var second = await service.RequestTransportAsync(Order(10) with { CargoRefs = ["C-2", "C-3"] }, None); // AGV がいないので待つ

        Assert.Equal(
            [
                new TransportListing(first, "ToolPlanning", ["C-1"], new SourceTransferPoint(S, "station-1"), D, "device-1", Now.AddMinutes(20), new AssignedTo(Agv, AssignedTransportStage.MovingToSource, Paused: false)),
                new TransportListing(second, "ToolPlanning", ["C-2", "C-3"], new SourceTransferPoint(S, "station-1"), D, "device-1", Now.AddMinutes(10), new WaitingForAgv()),
            ],
            service.ListTransports());

        await service.CancelAsync(second, TransportCancelScope.AnyStage, None);
        await AdvanceToLoaded(service, traffic, first);
        await CompleteTransport(service, traffic, first);
        Assert.Empty(service.ListTransports());
    }

    // ---- 受け渡しの相手との、まだ終わっていない搬送（受け渡しパネルの変更を断るため） ----

    [Fact]
    public async Task 割り当て待ちも割り当てたあとも搬送元か搬送先の相手との搬送があるとわかり終われば消える()
    {
        var (service, traffic, _) = await Setup(A);
        var first = await service.RequestTransportAsync(Order(20), None); // AGV を割り当てる
        var second = await service.RequestTransportAsync(Order(10) with { DestinationEndpoint = "device-2" }, None); // AGV がいないので待つ

        Assert.True(service.HasTransportWith("station-1")); // 搬送元
        Assert.True(service.HasTransportWith("device-1")); // 割り当てた搬送の搬送先
        Assert.True(service.HasTransportWith("device-2")); // 割り当て待ちの搬送の搬送先
        Assert.False(service.HasTransportWith("device-9"));

        await service.CancelAsync(second, TransportCancelScope.AnyStage, None);
        await AdvanceToLoaded(service, traffic, first);
        await CompleteTransport(service, traffic, first);
        Assert.False(service.HasTransportWith("station-1"));
        Assert.False(service.HasTransportWith("device-1"));
        Assert.False(service.HasTransportWith("device-2"));
    }

    // ---- 割り当て済みの搬送の様子（画面に出す） ----

    [Fact]
    public async Task 割り当て済みの搬送の番号と搬送元と搬送先と段階がわかる()
    {
        var (service, traffic, _) = await Setup(A);
        Assert.Empty(service.ListAssignments());

        var id = await service.RequestTransportAsync(Order(), None);
        var moving = Assert.Single(service.ListAssignments());
        await AdvanceToLoaded(service, traffic, id);
        var carrying = Assert.Single(service.ListAssignments());

        Assert.Equal(new AgvAssignment(Agv, id, new SourceTransferPoint(S, "station-1"), D, "device-1", AssignedTransportStage.MovingToSource, Paused: false), moving);
        Assert.Equal(AssignedTransportStage.MovingToDestination, carrying.Stage);
    }

    [Fact]
    public async Task 運転を停止して一時停止した搬送は一時停止中とわかり終わった搬送は出さない()
    {
        var (service, traffic, _) = await Setup(A);
        var id = await service.RequestTransportAsync(Order(), None);

        await service.StopAsync(None);
        Assert.True(Assert.Single(service.ListAssignments()).Paused);

        await service.StartAsync(None);
        await AdvanceToLoaded(service, traffic, id);
        await CompleteTransport(service, traffic, id);
        Assert.Empty(service.ListAssignments());
    }
}
