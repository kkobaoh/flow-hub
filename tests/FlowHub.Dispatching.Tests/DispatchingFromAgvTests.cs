using FlowHub.Dispatching.Application;
using FlowHub.Dispatching.Contracts;
using FlowHub.Map.Contracts;
using FlowHub.Traffic.Contracts;
using static FlowHub.Dispatching.Tests.DispatchingServiceFixture;

namespace FlowHub.Dispatching.Tests;

/// <summary>配車の窓口のテスト：AGV 自身が搬送元の搬送。</summary>
public class DispatchingFromAgvTests
{
    // ---- AGV 自身が搬送元の搬送 ----

    /// <summary>積み込んだあとに取りやめて、ものを積んだまま止まっている AGV にする（取りやめた搬送の ID は 1）。</summary>
    private static async Task CanceledWhileLoaded(DispatchingService service, FakeTraffic traffic)
    {
        var id = await LoadedTransport(service, traffic);
        await service.CancelAsync(id, TransportCancelScope.AnyStage, None);
    }

    private static readonly TransportId LoadedBy = new(1);

    private static AgvTransportOrder FromAgvOrder() => new("ToolPlanning", ["C-1"], LoadedBy, D, "device-1", TransportPriority.First, Now.AddMinutes(10));

    [Fact]
    public async Task AGV自身が搬送元の搬送は積み込みを飛ばして搬送先へ向かい降ろしたら完了する()
    {
        var (service, traffic, events) = await Setup(A);
        await CanceledWhileLoaded(service, traffic);
        var lowersBefore = traffic.Lowers.Count;

        var id = await service.RequestFromAgvAsync(FromAgvOrder(), None);
        var moved = traffic.Moves[^1];
        traffic.SetAgv(D);
        await service.OnAgvArrivedAsync(new AgvArrived(Meta(), Agv, D), None);
        await service.OnCarrierLoweredAsync(new CarrierLowered(Meta(), Agv), None);
        await service.ReportTransferCompletedAsync(id, None);
        await service.OnCarrierRaisedAsync(new CarrierRaised(Meta(), Agv), None);

        Assert.Equal((Agv, D, $"transport:{id}"), moved);
        Assert.Equal(lowersBefore + 1, traffic.Lowers.Count); // 搬送先でだけ下げる
        var permission = events.Of<TransferPermissionRequested>().Last();
        Assert.Equal((id, "device-1", TransferSide.Unload), (permission.Transport, permission.Endpoint, permission.Side));
        Assert.Equal(id, events.Of<TransportCompleted>().Last().Transport);
    }

    [Fact]
    public async Task 積んだまま止まったAGVがどこで止まるかわからなければ推測せずに断り搬送を作らない()
    {
        var (service, traffic, _) = await Setup(A);
        await CanceledWhileLoaded(service, traffic);
        var before = service.ListTransports().Count;
        traffic.Agvs[Agv] = traffic.Agvs[Agv] with { StopsAt = AgvPosition.Unknown };

        var result = await service.RequestTransportFromAgvAsync(FromAgvOrder(), None);

        Assert.Equal(new AgvTransportRequestResult.Refused(AgvTransportRefusal.StopPositionUnknown), result);
        Assert.Equal(before, service.ListTransports().Count);
    }

    [Fact]
    public async Task 届けたらほかの搬送を割り当てられるようになる()
    {
        var (service, traffic, _) = await Setup(A);
        await CanceledWhileLoaded(service, traffic);
        var id = await service.RequestFromAgvAsync(FromAgvOrder(), None);
        await CompleteTransport(service, traffic, id);

        var next = await service.RequestTransportAsync(Order(), None);

        Assert.Equal((Agv, S, $"transport:{next}"), traffic.Moves[^1]);
    }

    [Fact]
    public async Task 割り当て停止のあいだは積んだまま待ちオートに戻したら向かう()
    {
        var (service, traffic, _) = await Setup(A);
        await CanceledWhileLoaded(service, traffic);
        await service.ChangeControlStatusAsync(Agv, ControlStatus.AssignmentPaused, PositionReset.None, None);

        var id = await service.RequestFromAgvAsync(FromAgvOrder(), None);
        var whilePaused = traffic.Moves.Count(m => m.CorrelationId == $"transport:{id}");
        await service.ChangeControlStatusAsync(Agv, ControlStatus.Auto, PositionReset.None, None);

        Assert.Equal(0, whilePaused);
        Assert.Equal((Agv, D, $"transport:{id}"), traffic.Moves[^1]);
    }

    [Fact]
    public async Task 積んだまま止まっていないAGVを搬送元にした頼みは受け付けない()
    {
        var (service, _, _) = await Setup(A);

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.RequestFromAgvAsync(FromAgvOrder(), None));
    }

    [Fact]
    public async Task 同じAGVを搬送元にした頼みは1つだけ受け付ける()
    {
        var (service, traffic, _) = await Setup(A);
        await CanceledWhileLoaded(service, traffic);
        await service.ChangeControlStatusAsync(Agv, ControlStatus.AssignmentPaused, PositionReset.None, None);
        await service.RequestFromAgvAsync(FromAgvOrder(), None);

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.RequestFromAgvAsync(FromAgvOrder(), None));
    }

    [Fact]
    public async Task AGV自身が搬送元の搬送をまた積んだまま取りやめたらほかの搬送は割り当てない()
    {
        var (service, traffic, events) = await Setup(A);
        await CanceledWhileLoaded(service, traffic);
        var id = await service.RequestFromAgvAsync(FromAgvOrder(), None);

        await service.CancelAsync(id, TransportCancelScope.AnyStage, None);
        var moves = traffic.Moves.Count;
        await service.RequestTransportAsync(Order(), None);

        Assert.True(events.Of<TransportCanceled>().Last().Loaded);
        Assert.Equal(moves, traffic.Moves.Count);
    }

    [Fact]
    public async Task 降ろしたあとも積んだままと頼まれたら完了しても積んだままとして扱う()
    {
        var (service, traffic, _) = await Setup(A);
        await CanceledWhileLoaded(service, traffic);
        var id = await service.RequestFromAgvAsync(FromAgvOrder() with { CargoRemains = true }, None);
        await CompleteTransport(service, traffic, id);
        var moves = traffic.Moves.Count;

        await service.RequestTransportAsync(Order(), None); // ほかの搬送は割り当てない
        var assignedOther = traffic.Moves.Count > moves;
        var back = await service.RequestFromAgvAsync(FromAgvOrder() with { DestinationPanel = S, DestinationEndpoint = "station-1" }, None);

        Assert.False(assignedOther);
        Assert.Equal((Agv, S, $"transport:{back}"), traffic.Moves[^1]); // 残りを返す
    }

    [Fact]
    public async Task 届け終えた搬送で積んだものを指した頼みは同じAGVがまた積んでも受け付けない()
    {
        var (service, traffic, _) = await Setup(A);
        await CanceledWhileLoaded(service, traffic); // 搬送 1 で積んだ
        var delivered = await service.RequestFromAgvAsync(FromAgvOrder(), None); // 搬送 2
        await CompleteTransport(service, traffic, delivered);
        traffic.SetAgv(A);
        var again = await LoadedTransport(service, traffic); // 搬送 3 で、また積んだ
        await service.CancelAsync(again, TransportCancelScope.AnyStage, None);

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.RequestFromAgvAsync(FromAgvOrder(), None));
        Assert.NotEqual(default, await service.RequestFromAgvAsync(FromAgvOrder() with { LoadedBy = again }, None));
    }

    /// <summary>
    /// AGV 自身を搬送元にした搬送（搬送 2）を、搬送先の受け渡しの途中で中断させてから取りやめる（AGV は積んでいないことになる）。
    /// </summary>
    private static async Task CanceledFromAgvDuringUnload(DispatchingService service, FakeTraffic traffic)
    {
        var id = await service.RequestFromAgvAsync(FromAgvOrder(), None);
        traffic.SetAgv(D, AgvState.Moving);
        await service.OnAgvArrivedAsync(new AgvArrived(Meta(), Agv, D), None);
        await service.OnCarrierLoweredAsync(new CarrierLowered(Meta(), Agv), None); // 許可を頼んだ
        await service.OnAgvFaultedAsync(new AgvFaulted(Meta(), Agv), None);
        traffic.SetAgv(D, AgvState.Idle, carrierRaised: false);
        await service.CancelInterruptedAsync(id, None);
    }

    [Fact]
    public async Task AGV自身が搬送元の搬送を取りやめて積んでいなければ積んだまま止まった覚えを消す()
    {
        var (service, traffic, events) = await Setup(A);
        await CanceledWhileLoaded(service, traffic); // 搬送 1 で積んだ
        await CanceledFromAgvDuringUnload(service, traffic); // 搬送 2 は、受け渡しの途中で取りやめた（積んでいない）
        traffic.SetAgv(A);
        var again = await LoadedTransport(service, traffic); // 搬送 3 で、また積んだ
        await service.CancelAsync(again, TransportCancelScope.AnyStage, None);

        Assert.False(events.Of<TransportCanceled>().Single(c => c.Transport != LoadedBy && c.Transport != again).Loaded);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.RequestFromAgvAsync(FromAgvOrder(), None));
        Assert.NotEqual(default, await service.RequestFromAgvAsync(FromAgvOrder() with { LoadedBy = again }, None));
    }

    [Fact]
    public async Task AGV自身が搬送元の搬送を取りやめて積んでいなければ積んだものからの距離は測れない()
    {
        var (service, traffic, _) = await Setup(A);
        await CanceledWhileLoaded(service, traffic);
        await CanceledFromAgvDuringUnload(service, traffic);

        Assert.Equal(TravelDistance.Unreachable, await service.EstimateDistanceAsync(DistanceStart.FromAgvHolding(LoadedBy), S, None));
    }

    [Fact]
    public async Task 一部だけ降ろして完了したAGVは積んだまま止まったAGVとして積んだものからの距離を測れる()
    {
        var (service, traffic, _) = await Setup(A);
        await CanceledWhileLoaded(service, traffic);
        var id = await service.RequestFromAgvAsync(FromAgvOrder() with { CargoRemains = true }, None);
        await CompleteTransport(service, traffic, id);

        Assert.True(service.IsLoaded(Agv));
        Assert.NotEqual(TravelDistance.Unreachable, await service.EstimateDistanceAsync(DistanceStart.FromAgvHolding(LoadedBy), S, None));
    }

    [Fact]
    public async Task AGV自身が搬送元の搬送が中断しているあいだは同じAGVを搬送元にした2つめを受け付けない()
    {
        var (service, traffic, _) = await Setup(A);
        await CanceledWhileLoaded(service, traffic); // 搬送 1 で積んだ
        await service.RequestFromAgvAsync(FromAgvOrder(), None); // 搬送 2
        traffic.SetAgv(D, AgvState.Moving);
        await service.OnAgvArrivedAsync(new AgvArrived(Meta(), Agv, D), None);
        await service.OnCarrierLoweredAsync(new CarrierLowered(Meta(), Agv), None); // 許可を頼んだ
        await service.OnAgvFaultedAsync(new AgvFaulted(Meta(), Agv), None); // 中断

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.RequestFromAgvAsync(FromAgvOrder(), None));
    }

    [Fact]
    public async Task AGV自身が搬送元の搬送を積んだまま取りやめたら積んだまま止まった覚えを残す()
    {
        var (service, traffic, _) = await Setup(A);
        await CanceledWhileLoaded(service, traffic);
        var id = await service.RequestFromAgvAsync(FromAgvOrder(), None);
        await service.CancelAsync(id, TransportCancelScope.AnyStage, None); // 搬送先へ向かう途中で取りやめた（積んだまま）

        Assert.NotEqual(default, await service.RequestFromAgvAsync(FromAgvOrder(), None));
    }
}
