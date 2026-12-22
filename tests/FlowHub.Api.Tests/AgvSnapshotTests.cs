using FlowHub.Api.Composition.Screens;
using FlowHub.Consumables;
using FlowHub.Consumables.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Map;
using FlowHub.Map.Contracts;
using FlowHub.Routing;
using FlowHub.Routing.Contracts;
using FlowHub.Traffic;
using FlowHub.Traffic.Contracts;

namespace FlowHub.Api.Tests;

/// <summary>
/// 画面へ送る AGV の様子の組み立てと比べ方のテスト。
/// </summary>
public class AgvSnapshotTests
{
    private static readonly AgvSerialNumber Agv1 = new("AG0001");

    private static AgvView View() =>
        new(Agv1, AgvPosition.At(new PanelId("P3"), new Heading(90)), AgvState.Moving, CarrierRaised: true, CumulativeDistanceMm: 0)
        {
            ReservedPanels = [new PanelId("P3"), new PanelId("P4")],
            RoutePanels = [new PanelId("P3"), new PanelId("P4"), new PanelId("D1")],
        };

    [Fact]
    public void 予約しているパネルと経路と割り当て済みの搬送を入れる()
    {
        var assignment = new AgvAssignment(
            Agv1,
            new TransportId(12),
            new SourceTransferPoint(new PanelId("ST"), "station:ST0001"),
            new PanelId("D1"),
            "device:AA0001",
            AssignedTransportStage.MovingToDestination,
            Paused: true);

        var snapshot = AgvSnapshot.From(View(), assignment, TransferEndpointNames.DisplayName);

        Assert.Equal(["P3", "P4"], snapshot.ReservedPanels);
        Assert.Equal(["P3", "P4", "D1"], snapshot.Route);
        Assert.Equal(new AgvTransportSnapshot(12, "ST0001", "AA0001", "movingToDestination", Paused: true), snapshot.Transport);
    }

    [Fact]
    public void ものを積んだまま止まっていたAGVが搬送元ならAGVの名前を搬送元にする()
    {
        var assignment = new AgvAssignment(Agv1, new TransportId(13), new SourceAgv(Agv1), new PanelId("D1"), "device:AA0001", AssignedTransportStage.Interrupted, Paused: false);

        var snapshot = AgvSnapshot.From(View(), assignment, TransferEndpointNames.DisplayName);

        Assert.Equal(new AgvTransportSnapshot(13, "AG0001", "AA0001", "interrupted", Paused: false), snapshot.Transport);
    }

    [Fact]
    public void 割り当て済みの搬送がなければ搬送はない()
    {
        Assert.Null(AgvSnapshot.From(View(), assignment: null, TransferEndpointNames.DisplayName).Transport);
    }

    [Theory]
    [InlineData(AgvChargingStatus.Charging, "charging")]
    [InlineData(AgvChargingStatus.Failed, "failed")]
    [InlineData(AgvChargingStatus.NotCharging, "unknown")] // 画面では、充電していないのと、わからないのを分けない（どちらも黄）
    [InlineData(AgvChargingStatus.Unknown, "unknown")]
    public void 充電しているかを入れ変わったら違う様子とみなす(AgvChargingStatus charging, string expected)
    {
        var snapshot = AgvSnapshot.From(View() with { Charging = charging }, assignment: null, TransferEndpointNames.DisplayName);
        var other = AgvSnapshot.From(View() with { Charging = charging == AgvChargingStatus.Failed ? AgvChargingStatus.Charging : AgvChargingStatus.Failed }, assignment: null, TransferEndpointNames.DisplayName);

        Assert.Equal(expected, snapshot.Charging);
        Assert.NotEqual(snapshot, other);
    }

    [Fact]
    public void 通信が切れているおそれを入れ変わったら違う様子とみなす()
    {
        var lost = AgvSnapshot.From(View() with { ContactMaybeLost = true }, assignment: null, TransferEndpointNames.DisplayName);
        var reachable = AgvSnapshot.From(View(), assignment: null, TransferEndpointNames.DisplayName);

        Assert.True(lost.ContactMaybeLost);
        Assert.False(reachable.ContactMaybeLost);
        Assert.NotEqual(lost, reachable);
    }

    [Theory]
    [InlineData(ManualActivity.None, "none")]
    [InlineData(ManualActivity.Destination, "destination")]
    [InlineData(ManualActivity.Steps, "steps")]
    public void マニュアルで走らせているものを入れ変わったら違う様子とみなす(ManualActivity manual, string expected)
    {
        var snapshot = AgvSnapshot.From(View() with { Manual = manual }, assignment: null, TransferEndpointNames.DisplayName);
        var other = AgvSnapshot.From(View() with { Manual = manual == ManualActivity.None ? ManualActivity.Steps : ManualActivity.None }, assignment: null, TransferEndpointNames.DisplayName);

        Assert.Equal(expected, snapshot.Manual);
        Assert.NotEqual(snapshot, other);
    }

    [Fact]
    public void 走る途中で待っているわけを入れ変わったら違う様子とみなす()
    {
        var none = AgvSnapshot.From(View(), assignment: null, TransferEndpointNames.DisplayName);
        var blocked = AgvSnapshot.From(View() with { Waiting = AgvWaiting.Blocked }, assignment: null, TransferEndpointNames.DisplayName);
        var turn = AgvSnapshot.From(View() with { Waiting = AgvWaiting.For(new AgvSerialNumber("AG0002"), new PanelId("P5")) }, assignment: null, TransferEndpointNames.DisplayName);

        Assert.Equal(new AgvWaitingSnapshot("none", null, null), none.Waiting);
        Assert.Equal(new AgvWaitingSnapshot("blocked", null, null), blocked.Waiting);
        Assert.Equal(new AgvWaitingSnapshot("turn", "AG0002", "P5"), turn.Waiting);
        Assert.NotEqual(none, blocked);
        Assert.NotEqual(blocked, turn);
    }

    [Fact]
    public void 並びの中身が同じなら同じ様子とみなす()
    {
        var a = AgvSnapshot.From(View(), assignment: null, TransferEndpointNames.DisplayName);
        var b = AgvSnapshot.From(View(), assignment: null, TransferEndpointNames.DisplayName);
        var moved = AgvSnapshot.From(View() with { RoutePanels = [new PanelId("P4"), new PanelId("D1")] }, assignment: null, TransferEndpointNames.DisplayName);

        Assert.Equal(a, b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
        Assert.NotEqual(a, moved);
    }
}
