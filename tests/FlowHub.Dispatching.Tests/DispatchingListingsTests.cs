using FlowHub.Dispatching.Contracts;
using FlowHub.Dispatching.Domain;
using FlowHub.Map.Contracts;
using FlowHub.Traffic.Contracts;

namespace FlowHub.Dispatching.Tests;

/// <summary>
/// 画面などへ出す一覧の作り方（<see cref="DispatchingListings"/>）のテスト。
/// </summary>
public class DispatchingListingsTests
{
    private static readonly ChargingPolicy Policy = new(20, 80);
    private static readonly AgvSerialNumber Ag1 = new("AG0001");
    private static readonly AgvSerialNumber Ag2 = new("AG0002");
    private static readonly DateTimeOffset NeededBy = new(2026, 12, 10, 9, 0, 0, TimeSpan.Zero);

    private static Transport NewTransport(long id, AgvSerialNumber? fromAgv = null) => new(
        new TransportId(id),
        new TransportRequest(
            "ToolPlanning",
            [$"C-{id}"],
            new TransferPoint(new PanelId("S"), "station-1"),
            new TransferPoint(new PanelId("D"), "device-1"),
            new CarrierTypeId("CT"),
            TransportPriority.Unranked,
            NeededBy,
            FromAgv: fromAgv));

    private static AgvDispatch AgvWith(AgvSerialNumber id, Transport? transport = null)
    {
        var agv = new AgvDispatch(id, new CarrierTypeId("CT"), Policy, new AgvCharging(id, Policy));
        if (transport is not null)
        {
            transport.Assign(id);
            agv.Assign(transport, released: null);
        }

        return agv;
    }

    [Fact]
    public void 割り当ての一覧はAGVのIDの順で割り当てている搬送だけを出す()
    {
        var ledger = new AgvLedger();
        ledger.Register(AgvWith(Ag2, NewTransport(1)));
        ledger.Register(AgvWith(new AgvSerialNumber("AG0003")));
        ledger.Register(AgvWith(Ag1, NewTransport(2)));

        var assignments = DispatchingListings.Assignments(ledger);

        Assert.Equal([Ag1, Ag2], assignments.Select(a => a.Agv));
        Assert.Equal(new TransportId(2), assignments[0].Transport);
        Assert.Equal(AssignedTransportStage.MovingToSource, assignments[0].Stage);
        Assert.Equal(new SourceTransferPoint(new PanelId("S"), "station-1"), assignments[0].Source);
        Assert.False(assignments[0].Paused);
    }

    [Fact]
    public void 搬送の一覧は割り当て待ちと割り当てたものを搬送の番号の順に出す()
    {
        var ledger = new AgvLedger();
        var assigned = NewTransport(2);
        ledger.Register(AgvWith(Ag1, assigned));
        assigned.Pause(PauseReason.AgvStopped);

        var listings = DispatchingListings.Transports(ledger, [NewTransport(3), NewTransport(1, fromAgv: Ag2)], transport => transport.Id.Value == 3);

        Assert.Equal([1L, 2L, 3L], listings.Select(l => l.Transport.Value));
        Assert.Equal(new WaitingForAgv(), listings[0].Progress);
        Assert.Contains(listings, listing => listing.Transport.Value == 3 && listing.Progress is WaitingForAgv { PanelCrowded: true });
        Assert.Equal(new SourceAgv(Ag2), listings[0].Source);
        Assert.Equal(new AssignedTo(Ag1, AssignedTransportStage.MovingToSource, Paused: true), listings[1].Progress);
        Assert.Equal("C-2", Assert.Single(listings[1].CargoRefs));
        Assert.Equal(NeededBy, listings[1].NeededBy);
    }

    [Fact]
    public void 許可を出してよいかは割り当てているAGVの様子と運転状態で決める()
    {
        var ledger = new AgvLedger();
        ledger.Register(AgvWith(Ag1, NewTransport(1)));

        Assert.Equal(TransferReadiness.NotTransferring, DispatchingListings.ReadinessOf(ledger, new TransportId(9), running: true));
        Assert.Equal(
            TransferReadinessRule.Of(true, new AssignedTo(Ag1, AssignedTransportStage.MovingToSource, false)),
            DispatchingListings.ReadinessOf(ledger, new TransportId(1), running: true));
        Assert.Equal(
            TransferReadinessRule.Of(false, new AssignedTo(Ag1, AssignedTransportStage.MovingToSource, false)),
            DispatchingListings.ReadinessOf(ledger, new TransportId(1), running: false));
    }
}
