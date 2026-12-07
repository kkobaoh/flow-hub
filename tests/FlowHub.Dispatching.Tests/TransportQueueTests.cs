using FlowHub.Dispatching.Domain;
using FlowHub.Map;
using FlowHub.Map.Contracts;
using FlowHub.Routing;
using FlowHub.Routing.Contracts;
using FlowHub.Traffic;
using FlowHub.Traffic.Contracts;
using FlowHub.Dispatching.Contracts;

namespace FlowHub.Dispatching.Tests;

public class TransportQueueTests
{
    private static readonly CarrierTypeId CarrierX = new("X");
    private static readonly ChargingPolicy Policy = new(20, 80);
    private static readonly DateTimeOffset BaseTime = new(2026, 11, 17, 9, 0, 0, TimeSpan.Zero);

    private static TransportRequest Request(string cargo, int neededInMinutes, TransportPriority? priority = null) => new(
        Requester: "ToolPlanning",
        CargoRefs: [cargo],
        Source: new TransferPoint(new PanelId("S"), "station-1"),
        Destination: new TransferPoint(new PanelId("D"), "device-1"),
        Carrier: CarrierX,
        Priority: priority ?? TransportPriority.Unranked,
        NeededBy: BaseTime.AddMinutes(neededInMinutes));

    private static AgvCandidate IdleAgv(string id) =>
        new(new AgvSerialNumber(id), new Pose("A", 0), IsIdle: true, BatteryPercent: 100, RecoveringCharge: false, Policy, CarrierX, CumulativeDistanceMm: 0);

    private static TimeSpan? AnyCost(AgvCandidate candidate, PanelId source) => TimeSpan.FromSeconds(10);

    [Fact]
    public void 頼まれた搬送には1から順に番号を付ける()
    {
        var queue = new TransportQueue();

        var first = queue.Add(Request("C-1", 10));
        var second = queue.Add(Request("C-2", 10));

        Assert.Equal(new TransportId(1), first.Id);
        Assert.Equal(new TransportId(2), second.Id);
    }

    [Fact]
    public void 必要時刻が早い搬送から割り当てる()
    {
        var queue = new TransportQueue();
        var later = queue.Add(Request("C-1", 30));
        var sooner = queue.Add(Request("C-2", 10));

        var assigned = queue.AssignWaiting([IdleAgv("AG0001")], AnyCost);

        Assert.Equal([sooner.Id], assigned.Select(a => a.Transport.Id));
        Assert.Equal(TransportStage.Waiting, later.Stage);
    }

    [Fact]
    public void 必要時刻が同じなら頼まれた順に割り当てる()
    {
        var queue = new TransportQueue();
        var first = queue.Add(Request("C-1", 10));
        queue.Add(Request("C-2", 10));

        var assigned = queue.AssignWaiting([IdleAgv("AG0001")], AnyCost);

        Assert.Equal([first.Id], assigned.Select(a => a.Transport.Id));
    }

    [Fact]
    public void 優先度を必要時刻より先に比べ順位の小さい搬送から割り当てる()
    {
        var queue = new TransportQueue();
        queue.Add(Request("C-1", 10, TransportPriority.Rank(2)));
        var urgent = queue.Add(Request("C-2", 30, TransportPriority.Rank(1)));

        var assigned = queue.AssignWaiting([IdleAgv("AG0001")], AnyCost);

        Assert.Equal([urgent.Id], assigned.Select(a => a.Transport.Id));
    }

    [Fact]
    public void 一番先の搬送はどの順位より先で順位のない搬送は順位のある搬送のあと()
    {
        var queue = new TransportQueue();
        var unranked = queue.Add(Request("C-1", 0));
        var ranked = queue.Add(Request("C-2", 20, TransportPriority.Rank(1)));
        var first = queue.Add(Request("C-3", 30, TransportPriority.First));

        Assert.Equal([first.Id, ranked.Id, unranked.Id], queue.Waiting.Select(t => t.Id));
    }

    [Fact]
    public void 優先度の順位は1以上()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => TransportPriority.Rank(0));
    }

    [Fact]
    public void AGVの1台には搬送を1つだけ割り当てる()
    {
        var queue = new TransportQueue();
        queue.Add(Request("C-1", 10));
        queue.Add(Request("C-2", 20));

        var assigned = queue.AssignWaiting([IdleAgv("AG0001"), IdleAgv("AG0002")], AnyCost);

        Assert.Equal(2, assigned.Count);
        Assert.NotEqual(assigned[0].Transport.AssignedAgv, assigned[1].Transport.AssignedAgv);
    }

    [Fact]
    public void 移動コストは搬送ごとの搬送元までで求める()
    {
        var queue = new TransportQueue();
        queue.Add(Request("C-1", 10) with { Source = new TransferPoint(new PanelId("S2"), "station-2") });
        var asked = new List<PanelId>();

        queue.AssignWaiting([IdleAgv("AG0001")], (candidate, source) =>
        {
            asked.Add(source);
            return TimeSpan.FromSeconds(10);
        });

        Assert.Equal([new PanelId("S2")], asked);
    }

    [Fact]
    public void 割り当てたときのコマンドを返す()
    {
        var queue = new TransportQueue();
        var transport = queue.Add(Request("C-1", 10));

        var assigned = queue.AssignWaiting([IdleAgv("AG0001")], AnyCost);

        Assert.Equal([new MoveAgv(new AgvSerialNumber("AG0001"), new PanelId("S"))], assigned.Single().Actions);
        Assert.Equal(TransportStage.MovingToSource, transport.Stage);
    }

    [Fact]
    public void 割り当てられるAGVがいなければ待ち行列に残す()
    {
        var queue = new TransportQueue();
        var transport = queue.Add(Request("C-1", 10));

        var assigned = queue.AssignWaiting([], AnyCost);

        Assert.Empty(assigned);
        Assert.Equal(TransportStage.Waiting, transport.Stage);
        Assert.Equal([transport], queue.Waiting);
    }

    [Fact]
    public void 割り当てた搬送は待ち行列から外れる()
    {
        var queue = new TransportQueue();
        queue.Add(Request("C-1", 10));

        queue.AssignWaiting([IdleAgv("AG0001")], AnyCost);

        Assert.Empty(queue.Waiting);
    }

    [Fact]
    public void 割り当て前の搬送は取りやめると待ち行列から外れる()
    {
        var queue = new TransportQueue();
        var transport = queue.Add(Request("C-1", 10));

        queue.Cancel(transport.Id);

        Assert.Empty(queue.Waiting);
        Assert.Equal(TransportStage.Canceled, transport.Stage);
    }

    [Fact]
    public void 待ち行列にない搬送は取りやめられない()
    {
        var queue = new TransportQueue();

        Assert.Throws<InvalidOperationException>(() => queue.Cancel(new TransportId(99)));
    }
}
