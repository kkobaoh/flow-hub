using FlowHub.BuildingBlocks;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Map;
using FlowHub.Map.Contracts;
using FlowHub.Routing;
using FlowHub.Routing.Contracts;
using FlowHub.Traffic.Application;
using FlowHub.Traffic.Contracts;

namespace FlowHub.Traffic.Tests;

/// <summary>
/// AGV の様子（ほかのコンテキストから見えるもの）のテスト。
/// </summary>
public class AgvViewTests
{
    private static readonly AgvSerialNumber Agv = new("AG0001");
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly string[] Panels = ["N", "M", "S"];

    private sealed class FixedTimeProvider : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 11, 20, 9, 0, 0, TimeSpan.Zero);
    }

    private sealed class IgnoringPublisher : IEventPublisher
    {
        public Task PublishAsync<TEvent>(TEvent integrationEvent, CancellationToken cancellationToken)
            where TEvent : IIntegrationEvent => Task.CompletedTask;
    }

    /// <summary>
    /// N →(180度) M →(180度) S の通路。AGV は N で南（180度）を向いて待機中。
    /// N が行き止まりのパネルなら、M から入ってくる向き（北、0度）を向いている。
    /// </summary>
    /// <param name="startType">N の種類。</param>
    private static async Task<TrafficService> ReadyAsync(PanelType startType = PanelType.Normal)
    {
        var store = InMemoryMap.Create();
        store.Publish(MapSnapshot.Create(
            Panels.Select(id => new Panel(new PanelId(id), id == "N" ? startType : PanelType.Normal, false)),
            [
                new Connection(new PanelId("N"), new PanelId("M"), 800, new Heading(180), OneWay: false),
                new Connection(new PanelId("M"), new PanelId("S"), 800, new Heading(180), OneWay: false),
            ]).Snapshot!);
        var service = TrafficFactory.Create(store, new IgnoringPublisher(), new FixedTimeProvider());
        service.RegisterAgv(Agv, new MotionProfile(500, 250, 90));
        await service.ResetPositionAsync(Agv, new Pose("N", startType is PanelType.Transfer or PanelType.Standby ? 0 : 180), None);
        await service.HandleCommandRequestAsync(Agv, -1, None);
        await service.HandlePositionResetCompletedAsync(Agv, 1, None);
        return service;
    }

    [Fact]
    public async Task 止まっているAGVの止まれる最初の位置は今の位置()
    {
        var service = await ReadyAsync();

        Assert.Equal(AgvPosition.At(new PanelId("N"), new Heading(180)), service.GetAgv(Agv).StopsAt);
    }

    [Fact]
    public async Task 走っているAGVの止まれる最初の位置は渡した区間を走り終えたところ()
    {
        var service = await ReadyAsync();
        await service.MoveAgvAsync(Agv, new PanelId("S"), MoveDeadline.None, "move", None); // N → M → S を1つの区間で渡す

        var view = service.GetAgv(Agv);

        Assert.Equal(AgvPosition.At(new PanelId("N"), new Heading(180)), view.Position);
        Assert.Equal(AgvPosition.At(new PanelId("S"), new Heading(180)), view.StopsAt);
    }

    [Fact]
    public async Task 充電残量はまだ届いていなければわからず届いたら最後の値を持つ()
    {
        var service = await ReadyAsync();
        Assert.Equal(BatteryLevel.NotReported, service.GetAgv(Agv).Battery);

        await service.HandleBatteryChangedAsync(Agv, 57, AgvChargingReport.NotReported, None);
        await service.HandleBatteryChangedAsync(Agv, 55, AgvChargingReport.NotReported, None);

        Assert.Equal(BatteryLevel.Of(55), service.GetAgv(Agv).Battery);
    }

    [Fact]
    public async Task 充電しているかは届いた通知のものを持ち添えていなければわからない()
    {
        var service = await ReadyAsync();
        Assert.Equal(AgvChargingReport.NotReported, service.GetAgv(Agv).ChargingReport);

        await service.HandleBatteryChangedAsync(Agv, 57, AgvChargingReport.Charging, None);
        Assert.Equal(AgvChargingReport.Charging, service.GetAgv(Agv).ChargingReport);

        // 添えていない通知が来たら、前の値は使わない（docs/agv-protocol.md「充電残量の通知」）
        await service.HandleBatteryChangedAsync(Agv, 58, AgvChargingReport.NotReported, None);
        Assert.Equal(AgvChargingReport.NotReported, service.GetAgv(Agv).ChargingReport);
    }

    [Fact]
    public async Task キャリアを下げている途中かがわかる()
    {
        var service = await ReadyAsync(startType: PanelType.Transfer);
        Assert.False(service.GetAgv(Agv).CarrierMoving);

        await service.LowerCarrierAsync(Agv, "lower", None);

        var view = service.GetAgv(Agv);
        Assert.True(view.CarrierMoving);
        Assert.False(view.CarrierRaised);
    }

    [Fact]
    public async Task 登録したすべてのAGVの様子をIDの順に返す()
    {
        var service = await ReadyAsync();
        service.RegisterAgv(new AgvSerialNumber("AG0000"), new MotionProfile(500, 250, 90));

        var all = service.ListAgvs();

        Assert.Equal(["AG0000", "AG0001"], all.Select(a => a.Id.Value));
        Assert.Equal(AgvPosition.Unknown, all[0].Position); // 位置がわからない
        Assert.Equal(AgvState.Unregistered, all[0].State);
        Assert.Equal(AgvPosition.At(new PanelId("N"), new Heading(180)), all[1].Position);
    }

    [Fact]
    public async Task 予約しているパネルと今のパネルから行き先までの経路がわかる()
    {
        var service = await ReadyAsync();
        Assert.Equal([new PanelId("N")], service.GetAgv(Agv).ReservedPanels); // 止まっていても、いるパネルは予約している
        Assert.Empty(service.GetAgv(Agv).RoutePanels); // 行き先がなければ、経路はない

        await service.MoveAgvAsync(Agv, new PanelId("S"), MoveDeadline.None, "move", None);
        var view = service.GetAgv(Agv);

        Assert.Equal([new PanelId("N"), new PanelId("M"), new PanelId("S")], view.RoutePanels);
        Assert.Equal(["M", "N", "S"], view.ReservedPanels.Select(p => p.Value).Order());
    }
}
