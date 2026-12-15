using FlowHub.BuildingBlocks;
using FlowHub.Map.Contracts;
using FlowHub.Routing;
using FlowHub.Routing.Contracts;
using FlowHub.Traffic.Application;
using FlowHub.Traffic.Contracts;
using FlowHub.Traffic.Domain;
using Microsoft.Extensions.Time.Testing;

namespace FlowHub.Traffic.Tests;

/// <summary>
/// 充電しているかの見分け方（docs/domain/dispatching.md「充電しているかの見分け方」）のテスト。
/// </summary>
/// <remarks>C（充電ピンのある待機パネル）→(180度) M →(180度) S の通路。</remarks>
public class ChargingStatusTests
{
    private static readonly AgvSerialNumber Agv = new("AG0001");
    private static readonly DateTimeOffset Start = new(2026, 12, 9, 9, 0, 0, TimeSpan.Zero);
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly TimeSpan Grace = TimeSpan.FromSeconds(30);

    private static IReadOnlyList<AgvChargingFailed> Failed(RecordingPublisher events) => [.. events.Published.OfType<AgvChargingFailed>()];

    private static async Task<(TrafficService Service, FakeTimeProvider Clock, RecordingPublisher Events)> ReadyAsync(string at)
    {
        var store = TrafficFactory.MapOf(
            [
                new Panel(new PanelId("C"), PanelType.Standby, HasChargingPin: true),
                new Panel(new PanelId("M"), PanelType.Normal, HasChargingPin: false),
                new Panel(new PanelId("S"), PanelType.Normal, HasChargingPin: false),
            ],
            [
                new Connection(new PanelId("C"), new PanelId("M"), 800, new Heading(180), OneWay: false),
                new Connection(new PanelId("M"), new PanelId("S"), 800, new Heading(180), OneWay: false),
            ]);
        var clock = new FakeTimeProvider(Start);
        var events = new RecordingPublisher();
        var service = TrafficFactory.Create(store, events, clock, planning: new TrafficPlanningOptions { ChargeStartGrace = Grace });
        await service.ReadyAgvAsync(Agv, new Pose(at, at == "C" ? 0 : 180));
        return (service, clock, events);
    }

    [Theory]
    [InlineData(AgvChargingReport.NotReported, 50, 60, AgvChargingStatus.Unknown)] // 改修前の AGV は、わからない
    [InlineData(AgvChargingReport.Charging, 50, null, AgvChargingStatus.Charging)]
    [InlineData(AgvChargingReport.NotCharging, 50, null, AgvChargingStatus.NotCharging)] // 充電ピンのあるパネルに止まっていない
    [InlineData(AgvChargingReport.NotCharging, 50, 29, AgvChargingStatus.NotCharging)] // 止まってから、まだ決まった時間がたっていない
    [InlineData(AgvChargingReport.NotCharging, 50, 30, AgvChargingStatus.Failed)] // ちょうど決まった時間
    [InlineData(AgvChargingReport.NotCharging, 100, 60, AgvChargingStatus.NotCharging)] // 満充電で止まっているのは正しい
    public void 充電ピンのあるパネルに止まって決まった時間たっても充電していなければ充電できていない(
        AgvChargingReport report, int battery, int? parkedSeconds, AgvChargingStatus expected)
    {
        var parked = parkedSeconds is { } seconds ? TimeSpan.FromSeconds(seconds) : (TimeSpan?)null;

        Assert.Equal(expected, ChargingJudge.Judge(report, battery, parked, Grace));
    }

    [Fact]
    public async Task 充電ピンのあるパネルで充電が始まらなければ決まった時間のあとに充電できていないにして1回だけ知らせる()
    {
        var (service, clock, events) = await ReadyAsync("C");
        await service.HandleBatteryChangedAsync(Agv, 50, AgvChargingReport.NotCharging, None);

        clock.Advance(TimeSpan.FromSeconds(29));
        Assert.Equal(AgvChargingStatus.NotCharging, service.GetAgv(Agv).Charging);
        Assert.Empty(Failed(events));

        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.True(SpinWait.SpinUntil(() => Failed(events).Count > 0, TimeSpan.FromSeconds(5)));
        Assert.Equal(AgvChargingStatus.Failed, service.GetAgv(Agv).Charging);
        var failed = Assert.Single(Failed(events));
        Assert.Equal((Agv, new PanelId("C")), (failed.Agv, failed.Panel));

        // 同じ残量の知らせがまた来ても、もう一度は知らせない
        await service.HandleBatteryChangedAsync(Agv, 49, AgvChargingReport.NotCharging, None);
        Assert.Single(Failed(events));
    }

    [Fact]
    public async Task 充電していると知らせたら解け止まったまま充電しなくなったらすぐにまた知らせる()
    {
        var (service, clock, events) = await ReadyAsync("C");
        await service.HandleBatteryChangedAsync(Agv, 50, AgvChargingReport.NotCharging, None);
        clock.Advance(Grace);
        Assert.True(SpinWait.SpinUntil(() => Failed(events).Count > 0, TimeSpan.FromSeconds(5)));

        await service.HandleBatteryChangedAsync(Agv, 51, AgvChargingReport.Charging, None);
        Assert.Equal(AgvChargingStatus.Charging, service.GetAgv(Agv).Charging);

        // 止まってから決まった時間はたっているので、すぐに充電できていないにする
        await service.HandleBatteryChangedAsync(Agv, 51, AgvChargingReport.NotCharging, None);
        Assert.Equal(AgvChargingStatus.Failed, service.GetAgv(Agv).Charging);
        Assert.Equal(2, Failed(events).Count);
    }

    [Fact]
    public async Task 充電ピンのないパネルと改修前のAGVでは充電できていないにしない()
    {
        var (normal, normalClock, normalEvents) = await ReadyAsync("M");
        await normal.HandleBatteryChangedAsync(Agv, 50, AgvChargingReport.NotCharging, None);
        var (old, oldClock, oldEvents) = await ReadyAsync("C");
        await old.HandleBatteryChangedAsync(Agv, 50, AgvChargingReport.NotReported, None);

        normalClock.Advance(TimeSpan.FromMinutes(5));
        oldClock.Advance(TimeSpan.FromMinutes(5));

        Assert.Equal(AgvChargingStatus.NotCharging, normal.GetAgv(Agv).Charging);
        Assert.Equal(AgvChargingStatus.Unknown, old.GetAgv(Agv).Charging);
        Assert.Empty(Failed(normalEvents));
        Assert.Empty(Failed(oldEvents));
    }

    [Fact]
    public async Task 充電ピンのあるパネルを離れたら止まっていた時間は数え直す()
    {
        var (service, clock, events) = await ReadyAsync("C");
        await service.HandleBatteryChangedAsync(Agv, 50, AgvChargingReport.NotCharging, None);
        clock.Advance(TimeSpan.FromSeconds(20));

        await service.MoveAgvAsync(Agv, new PanelId("M"), MoveDeadline.None, "move-1", None); // 走り出す
        clock.Advance(TimeSpan.FromSeconds(20));

        Assert.Equal(AgvChargingStatus.NotCharging, service.GetAgv(Agv).Charging);
        Assert.Empty(Failed(events));
    }
}
