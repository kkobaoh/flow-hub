using FlowHub.Dispatching.Contracts;
using FlowHub.Dispatching.Domain;
using FlowHub.Map.Contracts;
using FlowHub.Traffic.Contracts;

namespace FlowHub.Dispatching.Tests;

/// <summary>
/// 配車が動かす AGV の台帳（<see cref="AgvLedger"/>）のテスト。
/// </summary>
public class AgvLedgerTests
{
    private static readonly ChargingPolicy Policy = new(20, 80);
    private static readonly AgvSerialNumber Ag1 = new("AG0001");
    private static readonly AgvSerialNumber Ag2 = new("AG0002");

    private static AgvDispatch NewAgv(AgvSerialNumber id) => new(id, new CarrierTypeId("CT"), Policy, new AgvCharging(id, Policy));

    private static Transport AssignedTransport(long id, AgvSerialNumber agv)
    {
        var transport = new Transport(
            new TransportId(id),
            new TransportRequest(
                "ToolPlanning",
                ["C-1"],
                new TransferPoint(new PanelId("S"), "station-1"),
                new TransferPoint(new PanelId("D"), "device-1"),
                new CarrierTypeId("CT"),
                TransportPriority.Unranked,
                new DateTimeOffset(2026, 12, 10, 9, 0, 0, TimeSpan.Zero)));
        transport.Assign(agv);
        return transport;
    }

    [Fact]
    public void 登録したAGVを登録した順に引ける()
    {
        var ledger = new AgvLedger();
        ledger.Register(NewAgv(Ag2));
        ledger.Register(NewAgv(Ag1));

        Assert.Equal([Ag2, Ag1], ledger.All.Select(agv => agv.Id));
        Assert.Equal(Ag1, ledger.Get(Ag1).Id);
        Assert.True(ledger.TryGet(Ag2, out var found));
        Assert.Equal(Ag2, found.Id);
    }

    [Fact]
    public void 同じAGVは2度登録できない()
    {
        var ledger = new AgvLedger();
        ledger.Register(NewAgv(Ag1));

        Assert.Throws<InvalidOperationException>(() => ledger.Register(NewAgv(Ag1)));
    }

    [Fact]
    public void 登録していないAGVを引くと例外にする()
    {
        var ledger = new AgvLedger();

        Assert.Throws<InvalidOperationException>(() => ledger.Get(Ag1));
        Assert.False(ledger.TryGet(Ag1, out _));
    }

    [Fact]
    public void 搬送を割り当てているか積んだまま止まっているAGVは外さない()
    {
        var ledger = new AgvLedger();
        var busy = NewAgv(Ag1);
        busy.Assign(AssignedTransport(1, Ag1), released: null);
        var loaded = NewAgv(Ag2);
        loaded.FinishTransport(stillLoaded: true);
        ledger.Register(busy);
        ledger.Register(loaded);

        Assert.Equal(AgvRemovalResult.HasTransport, ledger.Unregister(Ag1));
        Assert.Equal(AgvRemovalResult.Loaded, ledger.Unregister(Ag2));
        Assert.Equal(AgvRemovalResult.NotFound, ledger.Unregister(new AgvSerialNumber("AG0003")));
        Assert.Equal(2, ledger.All.Count);
    }

    [Fact]
    public void 空いているAGVは外す()
    {
        var ledger = new AgvLedger();
        ledger.Register(NewAgv(Ag1));

        Assert.Equal(AgvRemovalResult.Unregistered, ledger.Unregister(Ag1));
        Assert.Empty(ledger.All);
    }

    [Fact]
    public void 搬送を割り当てているAGVを搬送から引ける()
    {
        var ledger = new AgvLedger();
        var agv = NewAgv(Ag1);
        var transport = AssignedTransport(7, Ag1);
        agv.Assign(transport, released: null);
        ledger.Register(agv);
        ledger.Register(NewAgv(Ag2));

        Assert.Same(agv, ledger.HolderOf(new TransportId(7)));
        Assert.Null(ledger.HolderOf(new TransportId(8)));
        Assert.Equal([Ag1], ledger.Assigned.Select(a => a.Id));
    }

    [Fact]
    public void ほかのAGVが向かっている充電ポートは使っているものとみなす()
    {
        var ledger = new AgvLedger();
        var going = NewAgv(Ag1);
        going.Charging.OnBatteryChanged(10, new AgvSituation(false, false));
        going.Charging.GoTo(new PanelId("CP"));
        ledger.Register(going);
        ledger.Register(NewAgv(Ag2));

        Assert.True(ledger.IsPortTargetedByOther(Ag2, new PanelId("CP")));
        Assert.False(ledger.IsPortTargetedByOther(Ag1, new PanelId("CP"))); // 自分自身は除く
        Assert.False(ledger.IsPortTargetedByOther(Ag2, new PanelId("CP2")));
    }

    [Fact]
    public void 積んだまま止まったAGVを積んだ搬送から引ける()
    {
        var ledger = new AgvLedger();
        var loadedBy = new TransportId(3);

        ledger.RememberCargo(loadedBy, Ag1);
        Assert.True(ledger.TryGetCargoHolder(loadedBy, out var holder));
        Assert.Equal(Ag1, holder);

        ledger.ForgetCargo(loadedBy);
        Assert.False(ledger.TryGetCargoHolder(loadedBy, out _));
    }

    [Fact]
    public void 外したAGVを指す積んだ覚えは残さない()
    {
        var ledger = new AgvLedger();
        ledger.Register(NewAgv(Ag1));
        ledger.RememberCargo(new TransportId(3), Ag1);

        Assert.Equal(AgvRemovalResult.Unregistered, ledger.Unregister(Ag1));
        Assert.False(ledger.TryGetCargoHolder(new TransportId(3), out _));
    }

    [Fact]
    public void 搬送を終えて積んでいなければそのAGVを指す積んだ覚えをすべて消す()
    {
        var ledger = new AgvLedger();
        ledger.Register(NewAgv(Ag1));
        ledger.Register(NewAgv(Ag2));
        ledger.RememberCargo(new TransportId(3), Ag1);
        ledger.RememberCargo(new TransportId(4), Ag2);
        var transport = AssignedTransport(5, Ag1);
        ledger.Get(Ag1).Assign(transport, null);

        ledger.FinishTransport(Ag1, new TransportId(3), stillLoaded: false);

        Assert.False(ledger.Get(Ag1).Loaded);
        Assert.False(ledger.TryGetCargoHolder(new TransportId(3), out _));
        Assert.True(ledger.TryGetCargoHolder(new TransportId(4), out var other)); // ほかの AGV の覚えは残す
        Assert.Equal(Ag2, other);
    }

    [Fact]
    public void 搬送を終えて積んだままなら積んだ搬送で覚える()
    {
        var ledger = new AgvLedger();
        ledger.Register(NewAgv(Ag1));
        var transport = AssignedTransport(5, Ag1);
        ledger.Get(Ag1).Assign(transport, null);

        ledger.FinishTransport(Ag1, new TransportId(5), stillLoaded: true);

        Assert.True(ledger.Get(Ag1).Loaded);
        Assert.Null(ledger.Get(Ag1).Active);
        Assert.True(ledger.TryGetCargoHolder(new TransportId(5), out var holder));
        Assert.Equal(Ag1, holder);
    }

    private static TransportRequest FromAgv(AgvSerialNumber agv, long loadedBy) => new(
        "ToolPlanning",
        ["C-1"],
        new TransferPoint(new PanelId("A"), $"agv:{agv}"),
        new TransferPoint(new PanelId("D"), "device-1"),
        new CarrierTypeId("CT"),
        TransportPriority.Unranked,
        new DateTimeOffset(2026, 12, 10, 9, 0, 0, TimeSpan.Zero),
        FromAgv: agv,
        LoadedBy: new TransportId(loadedBy));

    [Fact]
    public void AGV自身が搬送元の頼みはそのものを積んだまま止まっているAGVのときだけまだ積んでいるとする()
    {
        var ledger = new AgvLedger();
        ledger.Register(NewAgv(Ag1));
        ledger.Register(NewAgv(Ag2));
        ledger.Get(Ag1).Assign(AssignedTransport(5, Ag1), null);
        ledger.FinishTransport(Ag1, new TransportId(5), stillLoaded: true);

        Assert.True(ledger.StillHolds(FromAgv(Ag1, 5)));
        Assert.False(ledger.StillHolds(FromAgv(Ag2, 5))); // 積んだのは別の AGV
        Assert.False(ledger.StillHolds(FromAgv(Ag1, 6))); // 別の搬送で積んだもの
        Assert.False(ledger.StillHolds(FromAgv(new AgvSerialNumber("AG0009"), 5))); // 登録していない AGV

        ledger.Get(Ag1).Assign(AssignedTransport(7, Ag1), null);
        ledger.FinishTransport(Ag1, new TransportId(5), stillLoaded: false); // 降ろした（積んでいない）

        Assert.False(ledger.StillHolds(FromAgv(Ag1, 5)));
    }
}
