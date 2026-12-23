using FlowHub.BuildingBlocks;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Dispatching.Application;
using FlowHub.Map;
using FlowHub.Map.Contracts;
using FlowHub.Traffic;
using FlowHub.Traffic.Contracts;
using FlowHub.Dispatching.Contracts;
using Microsoft.Extensions.Time.Testing;

namespace FlowHub.Dispatching.Tests;

/// <summary>
/// 行ける充電ポートがなくて待っている AGV を、充電ポートが空いたら向かわせることのテスト。
/// </summary>
/// <remarks>
/// 通常パネル A1 と A2 に、充電ピンのある待機パネル CP1（A1 の西）と CP2（A2 の東）がつながる。
/// </remarks>
public class DispatchingChargingPortTests
{
    private static readonly AgvSerialNumber Agv1 = new("AG0001");
    private static readonly AgvSerialNumber Agv2 = new("AG0002");
    private static readonly CarrierTypeId CarrierX = new("X");
    private static readonly PanelId A1 = new("A1");
    private static readonly PanelId A2 = new("A2");
    private static readonly PanelId CP1 = new("CP1");
    private static readonly PanelId CP2 = new("CP2");
    private static readonly DateTimeOffset Now = new(2026, 11, 20, 9, 0, 0, TimeSpan.Zero);
    private static readonly CancellationToken None = CancellationToken.None;

    private static IMapEditor Map() =>
        TestSetup.PublishedMap(
            [
                new Panel(A1, PanelType.Normal, false),
                new Panel(A2, PanelType.Normal, false),
                new Panel(CP1, PanelType.Standby, true),
                new Panel(CP2, PanelType.Standby, true),
            ],
            [
                new Connection(A1, A2, 800, new Heading(90), false),
                new Connection(A1, CP1, 800, new Heading(270), false),
                new Connection(A2, CP2, 800, new Heading(90), false),
            ]);

    /// <summary>AG0001 は A1、AG0002 は A2 にいる。充電ポートは、どちらもほかの AGV が予約している。</summary>
    private static (DispatchingService Service, FakeTraffic Traffic, RecordingPublisher Events) Setup()
    {
        var traffic = new FakeTraffic();
        traffic.Set(Agv1, A1);
        traffic.Set(Agv2, A2);
        traffic.ReservedByOthers.UnionWith([CP1, CP2]);
        var events = new RecordingPublisher();
        var service = new DispatchingService(traffic, Map(), events, new FakeTimeProvider(Now));
        service.RegisterAgv(Agv1, CarrierX, goChargeBelowPercent: 20, resumeAtPercent: 80);
        service.RegisterAgv(Agv2, CarrierX, goChargeBelowPercent: 20, resumeAtPercent: 80);
        return (service, traffic, events);
    }

    private static EventMetadata Meta() => TestSetup.Meta(Now);

    private static Task LowBatteryAsync(DispatchingService service, AgvSerialNumber agv, int percent) =>
        service.OnAgvBatteryChangedAsync(new AgvBatteryChanged(Meta(), agv, percent), None);

    private static Task ReleasedAsync(DispatchingService service, FakeTraffic traffic, PanelId port)
    {
        traffic.ReservedByOthers.Remove(port);
        return service.OnChargingPortReleasedAsync(new ChargingPortReleased(Meta(), port), None);
    }

    private static PanelId[] ChargingMovesOf(FakeTraffic traffic, AgvSerialNumber agv) =>
        traffic.Moves.Where(m => m.Agv == agv && m.CorrelationId == $"charge:{agv}").Select(m => m.To).ToArray();

    [Fact]
    public async Task 充電ポートが空いたら待っていたAGVを向かわせる()
    {
        var (service, traffic, events) = Setup();
        await LowBatteryAsync(service, Agv1, 10);
        var waiting = events.Published.OfType<NoChargingPortAvailable>().Count();

        await ReleasedAsync(service, traffic, CP1);

        Assert.Equal(1, waiting);
        Assert.Equal([CP1], ChargingMovesOf(traffic, Agv1));
    }

    [Fact]
    public async Task 待っているAGVが複数なら充電残量が少ないAGVから向かわせる()
    {
        var (service, traffic, _) = Setup();
        await LowBatteryAsync(service, Agv1, 15);
        await LowBatteryAsync(service, Agv2, 10);

        await ReleasedAsync(service, traffic, CP1);

        Assert.Equal([CP1], ChargingMovesOf(traffic, Agv2));
        Assert.Empty(ChargingMovesOf(traffic, Agv1)); // AG0002 が向かっている CP1 は使っているので、待ったまま
    }

    [Fact]
    public async Task 行ける充電ポートがないまま探し直してもまた知らせることはしない()
    {
        var (service, traffic, events) = Setup();
        await LowBatteryAsync(service, Agv1, 15);
        await LowBatteryAsync(service, Agv2, 10);

        await ReleasedAsync(service, traffic, CP1); // AG0002 が使い、AG0001 は探し直して、また待つ
        Assert.Single(events.Published.OfType<NoChargingPortAvailable>(), e => e.Agv == Agv1);

        traffic.NextMoveResult = MoveResult.NoRoute; // 空いたポートへ行けなかったときも、待ったまま
        await ReleasedAsync(service, traffic, CP2);
        Assert.Single(events.Published.OfType<NoChargingPortAvailable>(), e => e.Agv == Agv1);
    }

    [Fact]
    public async Task 充電残量が同じなら空いた充電ポートに近いAGVから向かわせる()
    {
        var (service, traffic, _) = Setup();
        traffic.Costs[(Agv1, CP1)] = TimeSpan.FromSeconds(8);
        traffic.Costs[(Agv2, CP1)] = TimeSpan.FromSeconds(3);
        await LowBatteryAsync(service, Agv1, 10);
        await LowBatteryAsync(service, Agv2, 10);

        await ReleasedAsync(service, traffic, CP1);

        Assert.Equal([CP1], ChargingMovesOf(traffic, Agv2));
        Assert.Empty(ChargingMovesOf(traffic, Agv1));
    }

    [Fact]
    public async Task ほかのAGVが向かっている充電ポートには向かわせない()
    {
        var (service, traffic, events) = Setup();
        traffic.ReservedByOthers.Remove(CP1);
        await LowBatteryAsync(service, Agv2, 10); // CP1 へ向かう（まだ予約していない）

        await LowBatteryAsync(service, Agv1, 10);

        Assert.Equal([CP1], ChargingMovesOf(traffic, Agv2));
        Assert.Empty(ChargingMovesOf(traffic, Agv1));
        Assert.Equal(Agv1, Assert.Single(events.Published.OfType<NoChargingPortAvailable>()).Agv);
    }

    [Fact]
    public async Task 充電ポートへの経路が見つからなければ行ける充電ポートがないときと同じく待たせて知らせる()
    {
        var (service, traffic, events) = Setup();
        traffic.ReservedByOthers.Remove(CP1);
        traffic.NextMoveResult = MoveResult.NoRoute;
        await LowBatteryAsync(service, Agv1, 10);
        traffic.NextMoveResult = MoveResult.Started;

        await ReleasedAsync(service, traffic, CP2); // 待っているので、もう一度探す

        Assert.Equal(Agv1, Assert.Single(events.Published.OfType<NoChargingPortAvailable>()).Agv);
        Assert.Equal(2, ChargingMovesOf(traffic, Agv1).Length);
        Assert.Empty(events.Published.OfType<MoveBlocked>());
    }

    [Fact]
    public async Task 交通整理が計画に入らないAGVだと断ったら充電ポートがないとは知らせずわけを知らせる()
    {
        var (service, traffic, events) = Setup();
        traffic.ReservedByOthers.Remove(CP1);
        traffic.NextMoveResult = MoveResult.NotSystemControlled;

        await LowBatteryAsync(service, Agv1, 10);

        Assert.Empty(events.Published.OfType<NoChargingPortAvailable>());
        var refused = Assert.Single(events.Published.OfType<AgvMoveRefused>());
        Assert.Equal((Agv1, CP1), (refused.Agv, refused.Destination));
    }

    [Fact]
    public async Task 停止中は充電ポートが空いても向かわせずスタートしたら向かわせる()
    {
        var (service, traffic, _) = Setup();
        await LowBatteryAsync(service, Agv1, 10);
        await service.StopAsync(None);

        await ReleasedAsync(service, traffic, CP1);
        var whileStopped = ChargingMovesOf(traffic, Agv1);
        await service.StartAsync(None);

        Assert.Empty(whileStopped);
        Assert.Equal([CP1], ChargingMovesOf(traffic, Agv1));
    }
}
