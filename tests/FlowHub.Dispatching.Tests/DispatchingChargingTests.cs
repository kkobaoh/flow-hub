using FlowHub.Dispatching.Application;
using FlowHub.Dispatching.Contracts;
using FlowHub.Map.Contracts;
using FlowHub.Traffic.Contracts;
using static FlowHub.Dispatching.Tests.DispatchingServiceFixture;

namespace FlowHub.Dispatching.Tests;

/// <summary>配車の窓口のテスト：充電。</summary>
public class DispatchingChargingTests
{
    // ---- 充電 ----

    [Fact]
    public async Task 待機中に充電残量が下回ったら一番近い空いている充電ポートへ向かわせる()
    {
        var (service, traffic, _) = await Setup(A);

        await service.OnAgvBatteryChangedAsync(new AgvBatteryChanged(Meta(), Agv, 19), None);

        Assert.Equal([(Agv, CP, $"charge:{Agv}")], traffic.Moves);
        Assert.Equal([null], traffic.NeededBys); // 搬送のない移動なので、必要時刻はない
    }

    [Fact]
    public async Task 行ける充電ポートがなければ知らせる()
    {
        var (service, traffic, events) = await Setup(A);
        traffic.ReservedByOthers.Add(CP);

        await service.OnAgvBatteryChangedAsync(new AgvBatteryChanged(Meta(), Agv, 19), None);

        Assert.Empty(traffic.Moves);
        Assert.Equal(Agv, Assert.Single(events.Of<NoChargingPortAvailable>()).Agv);
    }

    [Fact]
    public async Task 充電中は割り当てず割り当てに戻す値まで回復したら割り当てる()
    {
        var (service, traffic, _) = await Setup(A);
        await service.OnAgvBatteryChangedAsync(new AgvBatteryChanged(Meta(), Agv, 19), None);
        traffic.SetAgv(CP);
        await service.OnAgvArrivedAsync(new AgvArrived(Meta(), Agv, CP), None);

        await service.RequestTransportAsync(Order(), None);
        Assert.Single(traffic.Moves); // 充電ポートへの移動だけ

        await service.OnAgvBatteryChangedAsync(new AgvBatteryChanged(Meta(), Agv, 80), None);
        Assert.Equal(S, traffic.Moves[^1].To);
    }

    [Fact]
    public async Task 搬送の途中で下回ったら搬送を終えてから充電ポートへ向かわせる()
    {
        var (service, traffic, _) = await Setup(A);
        var id = await LoadedTransport(service, traffic);

        await service.OnAgvBatteryChangedAsync(new AgvBatteryChanged(Meta(), Agv, 19), None);
        Assert.NotEqual(CP, traffic.Moves[^1].To);

        await CompleteTransport(service, traffic, id);
        Assert.Equal(CP, traffic.Moves[^1].To);
    }

    [Fact]
    public async Task 充電ポートへ向かう途中で異常になったら位置リセットのあとにもう一度探して向かわせる()
    {
        var (service, traffic, _) = await Setup(A);
        await service.OnAgvBatteryChangedAsync(new AgvBatteryChanged(Meta(), Agv, 19), None);
        await service.OnAgvFaultedAsync(new AgvFaulted(Meta(), Agv), None);

        traffic.SetAgv(A);
        await service.OnAgvPositionResetCompletedAsync(new AgvPositionResetCompleted(Meta(), Agv), None);

        Assert.Equal(2, traffic.Moves.Count(m => m.To == CP));
    }

    // ---- 積んだまま止まった AGV の充電（docs/domain/system.md「外部とのやり取りと、再起動の決まり」。2026-12-10 に決定） ----

    /// <summary>搬送元で積んでから取りやめて、積んだまま A で止まった AGV にする。</summary>
    private static async Task<(DispatchingService Service, FakeTraffic Traffic, RecordingPublisher Events)> LoadedAndStoppedAsync()
    {
        var (service, traffic, events) = await Setup(A);
        var id = await LoadedTransport(service, traffic);
        await service.CancelAsync(id, TransportCancelScope.AnyStage, None); // 搬送先へ向かう途中で取りやめた
        traffic.SetAgv(A);
        traffic.Moves.Clear();
        Assert.True(service.IsLoaded(Agv));
        return (service, traffic, events);
    }

    [Fact]
    public async Task 積んだまま止まったAGVの充電残量が下がったら充電を先にして積んだまま充電を待っていると知らせる()
    {
        var (service, traffic, events) = await LoadedAndStoppedAsync();

        await service.OnAgvBatteryChangedAsync(new AgvBatteryChanged(Meta(), Agv, 19), None);

        Assert.Equal([(Agv, CP, $"charge:{Agv}")], traffic.Moves);
        Assert.Equal(Agv, Assert.Single(events.Of<LoadedAgvWaitingForCharge>()).Agv);
    }

    [Fact]
    public async Task 積んだまま充電を待っている知らせは待ちはじめに1回だけ()
    {
        var (service, traffic, events) = await LoadedAndStoppedAsync();
        await service.OnAgvBatteryChangedAsync(new AgvBatteryChanged(Meta(), Agv, 19), None);
        traffic.SetAgv(CP);
        await service.OnAgvArrivedAsync(new AgvArrived(Meta(), Agv, CP), None);

        await service.OnAgvBatteryChangedAsync(new AgvBatteryChanged(Meta(), Agv, 15), None);
        await service.OnAgvBatteryChangedAsync(new AgvBatteryChanged(Meta(), Agv, 40), None);

        Assert.Single(events.Of<LoadedAgvWaitingForCharge>());
    }

    [Fact]
    public async Task 積んでいないAGVの充電では積んだまま充電を待っていると知らせない()
    {
        var (service, _, events) = await Setup(A);

        await service.OnAgvBatteryChangedAsync(new AgvBatteryChanged(Meta(), Agv, 19), None);

        Assert.Empty(events.Of<LoadedAgvWaitingForCharge>());
    }

    [Fact]
    public async Task 搬送の途中で下回り積んだまま搬送を終えたら充電を先にして積んだまま充電を待っていると知らせる()
    {
        var (service, traffic, events) = await Setup(A);
        var id = await LoadedTransport(service, traffic);
        await service.OnAgvBatteryChangedAsync(new AgvBatteryChanged(Meta(), Agv, 19), None); // 搬送を終えてから充電する
        Assert.Empty(events.Of<LoadedAgvWaitingForCharge>());

        await service.CancelAsync(id, TransportCancelScope.AnyStage, None); // 積んだまま止まった
        traffic.SetAgv(A);

        Assert.Equal(Agv, Assert.Single(events.Of<LoadedAgvWaitingForCharge>()).Agv);
    }
}
