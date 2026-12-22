using FlowHub.Dispatching.Domain;
using FlowHub.Map;
using FlowHub.Map.Contracts;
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
        new(new AgvSerialNumber(id), new KnownAgvPosition(new PanelId("A"), new Heading(0)), IsIdle: true, BatteryPercent: 100, RecoveringCharge: false, Policy, CarrierX, CumulativeDistanceMm: 0);

    private static TimeSpan? AnyCost(AgvCandidate candidate, PanelId source) => TimeSpan.FromSeconds(10);

    [Fact]
    public void 頼まれた搬送には1から順に番号を付ける()
    {
        var queue = new TransportQueue();

        var first = queue.Add(Request("C-1", 10), BaseTime);
        var second = queue.Add(Request("C-2", 10), BaseTime);

        Assert.Equal(new TransportId(1), first.Id);
        Assert.Equal(new TransportId(2), second.Id);
    }

    [Fact]
    public void 搬送は1か所にだけ持ち割り当て待ちは段階から決まる()
    {
        var queue = new TransportQueue();
        var first = queue.Add(Request("C-1", 10), BaseTime);
        var second = queue.Add(Request("C-2", 20), BaseTime);

        queue.AssignWaiting([IdleAgv("AG0001")], AnyCost);

        Assert.Equal([second], queue.Waiting); // 割り当てた搬送は、段階が進んだので割り当て待ちではない
        Assert.True(queue.TryGet(first.Id, out var found));
        Assert.Same(first, found);
        Assert.Equal([first, second], queue.All.OrderBy(t => t.Id.Value));

        queue.Cancel(second.Id);
        Assert.Empty(queue.Waiting);
        Assert.True(queue.TryGet(second.Id, out _)); // 取りやめた搬送も、忘れるまでは持つ

        queue.Forget(second.Id);
        Assert.False(queue.TryGet(second.Id, out _));
    }

    [Fact]
    public void 必要時刻が早い搬送から割り当てる()
    {
        var queue = new TransportQueue();
        var later = queue.Add(Request("C-1", 30), BaseTime);
        var sooner = queue.Add(Request("C-2", 10), BaseTime);

        var assigned = queue.AssignWaiting([IdleAgv("AG0001")], AnyCost);

        Assert.Equal([sooner.Id], assigned.Select(a => a.Transport.Id));
        Assert.Equal(TransportStage.Waiting, later.Stage);
    }

    [Fact]
    public void 必要時刻が同じなら頼まれた順に割り当てる()
    {
        var queue = new TransportQueue();
        var first = queue.Add(Request("C-1", 10), BaseTime);
        queue.Add(Request("C-2", 10), BaseTime);

        var assigned = queue.AssignWaiting([IdleAgv("AG0001")], AnyCost);

        Assert.Equal([first.Id], assigned.Select(a => a.Transport.Id));
    }

    [Fact]
    public void 優先度を必要時刻より先に比べ順位の小さい搬送から割り当てる()
    {
        var queue = new TransportQueue();
        queue.Add(Request("C-1", 10, TransportPriority.Rank(2)), BaseTime);
        var urgent = queue.Add(Request("C-2", 30, TransportPriority.Rank(1)), BaseTime);

        var assigned = queue.AssignWaiting([IdleAgv("AG0001")], AnyCost);

        Assert.Equal([urgent.Id], assigned.Select(a => a.Transport.Id));
    }

    [Fact]
    public void 一番先の搬送はどの順位より先で順位のない搬送は順位のある搬送のあと()
    {
        var queue = new TransportQueue();
        var unranked = queue.Add(Request("C-1", 0), BaseTime);
        var ranked = queue.Add(Request("C-2", 20, TransportPriority.Rank(1)), BaseTime);
        var first = queue.Add(Request("C-3", 30, TransportPriority.First), BaseTime);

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
        queue.Add(Request("C-1", 10), BaseTime);
        queue.Add(Request("C-2", 20), BaseTime);

        var assigned = queue.AssignWaiting([IdleAgv("AG0001"), IdleAgv("AG0002")], AnyCost);

        Assert.Equal(2, assigned.Count);
        Assert.NotEqual(assigned[0].Transport.AssignedAgv, assigned[1].Transport.AssignedAgv);
    }

    [Fact]
    public void 移動コストは搬送ごとの搬送元までで求める()
    {
        var queue = new TransportQueue();
        queue.Add(Request("C-1", 10) with { Source = new TransferPoint(new PanelId("S2"), "station-2") }, BaseTime);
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
        var transport = queue.Add(Request("C-1", 10), BaseTime);

        var assigned = queue.AssignWaiting([IdleAgv("AG0001")], AnyCost);

        Assert.Equal([new MoveAgv(new AgvSerialNumber("AG0001"), new PanelId("S"))], assigned.Single().Actions);
        Assert.Equal(TransportStage.MovingToSource, transport.Stage);
    }

    [Fact]
    public void 割り当てられるAGVがいなければ待ち行列に残す()
    {
        var queue = new TransportQueue();
        var transport = queue.Add(Request("C-1", 10), BaseTime);

        var assigned = queue.AssignWaiting([], AnyCost);

        Assert.Empty(assigned);
        Assert.Equal(TransportStage.Waiting, transport.Stage);
        Assert.Equal([transport], queue.Waiting);
    }

    [Fact]
    public void 割り当てた搬送は待ち行列から外れる()
    {
        var queue = new TransportQueue();
        queue.Add(Request("C-1", 10), BaseTime);

        queue.AssignWaiting([IdleAgv("AG0001")], AnyCost);

        Assert.Empty(queue.Waiting);
    }

    [Fact]
    public void 割り当て前の搬送は取りやめると待ち行列から外れる()
    {
        var queue = new TransportQueue();
        var transport = queue.Add(Request("C-1", 10), BaseTime);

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

    // ---- 急ぎの搬送への付け替え（docs/domain/dispatching.md「急ぎの搬送への付け替え」） ----

    /// <summary>搬送中で、付け替えてよい状態の AGV（走行中か待機中で、オート）。</summary>
    private static AgvCandidate BusyAgv(string id, long distanceMm = 0) => IdleAgv(id) with { IsIdle = false, Reassignable = true, CumulativeDistanceMm = distanceMm };

    /// <summary>AGV を割り当てて、搬送元へ移動の段階にした搬送。</summary>
    private static (TransportQueue Queue, Transport Running) Running(TransportPriority priority, string agv = "AG0001")
    {
        var queue = new TransportQueue();
        var running = queue.Add(Request("C-1", 10, priority), BaseTime);
        queue.AssignWaiting([IdleAgv(agv)], AnyCost);
        return (queue, running);
    }

    private static Dictionary<AgvSerialNumber, Transport> ActiveOf(params Transport[] transports) =>
        transports.ToDictionary(t => t.AssignedAgv!, t => t);

    [Fact]
    public void 待機中のAGVがいなければ優先度の高い搬送へ搬送元へ移動中のAGVを付け替え外した搬送を割り当て待ちに戻す()
    {
        var (queue, running) = Running(TransportPriority.Rank(3));
        var urgent = queue.Add(Request("C-2", 60, TransportPriority.Rank(1)), BaseTime);

        var assigned = Assert.Single(queue.AssignWaiting([BusyAgv("AG0001")], AnyCost, active: ActiveOf(running)));

        Assert.Equal((urgent.Id, running.Id), (assigned.Transport.Id, assigned.Released?.Id));
        Assert.Equal(new AgvSerialNumber("AG0001"), urgent.AssignedAgv);
        Assert.Equal([new MoveAgv(new AgvSerialNumber("AG0001"), new PanelId("S"))], assigned.Actions);
        Assert.Equal((TransportStage.Waiting, (AgvSerialNumber?)null), (running.Stage, running.AssignedAgv));
        Assert.Equal([running.Id], queue.Waiting.Select(t => t.Id));
    }

    [Fact]
    public void 同じ優先度なら必要時刻が早くても付け替えない()
    {
        var (queue, running) = Running(TransportPriority.Rank(1));
        queue.Add(Request("C-2", 0, TransportPriority.Rank(1)), BaseTime);

        Assert.Empty(queue.AssignWaiting([BusyAgv("AG0001")], AnyCost, active: ActiveOf(running)));
        Assert.Equal(TransportStage.MovingToSource, running.Stage);
    }

    [Fact]
    public void 一度付け替えられた搬送はもう外さない()
    {
        var (queue, running) = Running(TransportPriority.Unranked);
        var first = queue.Add(Request("C-2", 10, TransportPriority.Rank(2)), BaseTime);
        queue.AssignWaiting([BusyAgv("AG0001")], AnyCost, active: ActiveOf(running)); // running を外して first へ
        queue.AssignWaiting([IdleAgv("AG0002")], AnyCost); // 外した running を別の AGV へ
        queue.Add(Request("C-3", 10, TransportPriority.Rank(1)), BaseTime);

        var assigned = Assert.Single(queue.AssignWaiting([BusyAgv("AG0001"), BusyAgv("AG0002")], AnyCost, active: ActiveOf(first, running)));

        Assert.Equal(first.Id, assigned.Released?.Id); // running（AG0002）は外さず、first（AG0001）を外す
        Assert.Equal(TransportStage.MovingToSource, running.Stage);
    }

    [Fact]
    public void 搬送元に着いたあとと一時停止中の搬送は外さない()
    {
        var (queue, arrived) = Running(TransportPriority.Unranked);
        arrived.OnArrived(new PanelId("S")); // 搬送元でキャリアを下げる段階
        var paused = queue.Add(Request("C-2", 10), BaseTime);
        queue.AssignWaiting([IdleAgv("AG0002")], AnyCost);
        paused.Pause(PauseReason.AgvStopped);
        queue.Add(Request("C-3", 10, TransportPriority.Rank(1)), BaseTime);

        Assert.Empty(queue.AssignWaiting([BusyAgv("AG0001"), BusyAgv("AG0002")], AnyCost, active: ActiveOf(arrived, paused)));
    }

    [Fact]
    public void 付け替えの候補が複数あれば外す搬送の優先度が一番低いAGVを選び同じなら搬送元に近いAGVを選ぶ()
    {
        var queue = new TransportQueue();
        var rank2 = queue.Add(Request("C-1", 10, TransportPriority.Rank(2)), BaseTime);
        var unrankedFar = queue.Add(Request("C-2", 10), BaseTime);
        var unrankedNear = queue.Add(From("S3", "C-3", 10), BaseTime); // 搬送元ごとの上限にかからないように、別の搬送元
        queue.AssignWaiting([IdleAgv("AG0001"), IdleAgv("AG0002"), IdleAgv("AG0003")], AnyCost);
        var urgent = queue.Add(From("S4", "C-4", 10, TransportPriority.Rank(1)), BaseTime);
        TimeSpan? Cost(AgvCandidate agv, PanelId source) => agv.Id == unrankedNear.AssignedAgv ? TimeSpan.FromSeconds(5) : TimeSpan.FromSeconds(10);

        var assigned = Assert.Single(queue.AssignWaiting(
            [BusyAgv(rank2.AssignedAgv!.Value), BusyAgv(unrankedFar.AssignedAgv!.Value), BusyAgv(unrankedNear.AssignedAgv!.Value)],
            Cost,
            active: ActiveOf(rank2, unrankedFar, unrankedNear)));

        Assert.Equal((urgent.Id, unrankedNear.Id), (assigned.Transport.Id, assigned.Released?.Id));
    }

    [Fact]
    public void 付け替えてよい状態でないAGVやキャリアの種類が合わないAGVは付け替えない()
    {
        var (queue, running) = Running(TransportPriority.Unranked);
        queue.Add(Request("C-2", 10, TransportPriority.Rank(1)), BaseTime);

        Assert.Empty(queue.AssignWaiting([BusyAgv("AG0001") with { Reassignable = false }], AnyCost, active: ActiveOf(running)));
        Assert.Empty(queue.AssignWaiting([BusyAgv("AG0001") with { Carrier = new CarrierTypeId("Y") }], AnyCost, active: ActiveOf(running)));
    }

    private static TransportRequest From(string source, string cargo, int neededInMinutes, TransportPriority? priority = null) =>
        Request(cargo, neededInMinutes, priority) with { Source = new TransferPoint(new PanelId(source), $"station-{source}") };

    [Fact]
    public void 同じ搬送元へ同時に向かわせるのは2台までで残りは待たせ空いたAGVはほかの搬送元へ回す()
    {
        var queue = new TransportQueue();
        var first = queue.Add(Request("C-1", 10), BaseTime);
        var second = queue.Add(Request("C-2", 20), BaseTime);
        var third = queue.Add(Request("C-3", 30), BaseTime);
        var elsewhere = queue.Add(From("S2", "C-4", 40), BaseTime);

        var assigned = queue.AssignWaiting([IdleAgv("AG0001"), IdleAgv("AG0002"), IdleAgv("AG0003"), IdleAgv("AG0004")], AnyCost);

        Assert.Equal([first.Id, second.Id, elsewhere.Id], assigned.Select(a => a.Transport.Id));
        Assert.Equal([third], queue.Waiting);
        Assert.True(queue.IsCrowded(third));
        Assert.Empty(queue.AssignWaiting([IdleAgv("AG0004")], AnyCost)); // 前に割り当てたものも数える
    }

    [Fact]
    public void 搬送元で積み終えたら次の搬送を割り当てる()
    {
        var queue = new TransportQueue();
        var first = queue.Add(Request("C-1", 10), BaseTime);
        queue.Add(Request("C-2", 20), BaseTime);
        var third = queue.Add(Request("C-3", 30), BaseTime);
        queue.AssignWaiting([IdleAgv("AG0001"), IdleAgv("AG0002")], AnyCost);

        first.OnArrived(new PanelId("S"));
        first.OnCarrierLowered();
        first.OnTransferCompleted();
        Assert.True(queue.IsCrowded(third)); // キャリアを上げ終えるまでは、まだ搬送元にいる
        first.OnCarrierRaised();

        Assert.False(queue.IsCrowded(third));
        Assert.Equal([third.Id], queue.AssignWaiting([IdleAgv("AG0003")], AnyCost).Select(a => a.Transport.Id));
    }

    [Fact]
    public void 同じ搬送先へ同時に運ぶのは4台までで降ろし終えたら次を割り当てる()
    {
        var queue = new TransportQueue();
        var transports = Enumerable.Range(1, 5).Select(n => queue.Add(From($"S{n}", $"C-{n}", n), BaseTime)).ToArray(); // 搬送先は、どれも D
        var elsewhere = queue.Add(From("S6", "C-6", 6) with { Destination = new TransferPoint(new PanelId("D2"), "device-2") }, BaseTime);
        var agvs = Enumerable.Range(1, 6).Select(n => IdleAgv($"AG000{n}")).ToArray();

        var assigned = queue.AssignWaiting(agvs, AnyCost);

        Assert.Equal([.. transports[..4].Select(t => t.Id), elsewhere.Id], assigned.Select(a => a.Transport.Id));
        Assert.True(queue.IsCrowded(transports[4]));

        var first = transports[0];
        first.OnArrived(new PanelId("S1"));
        first.OnCarrierLowered();
        first.OnTransferCompleted();
        first.OnCarrierRaised();
        first.OnArrived(new PanelId("D"));
        first.OnCarrierLowered();
        first.OnTransferCompleted();
        Assert.True(queue.IsCrowded(transports[4])); // キャリアを上げ終えるまでは、まだ搬送先にいる
        first.OnCarrierRaised();

        Assert.Equal([transports[4].Id], queue.AssignWaiting([IdleAgv("AG0006")], AnyCost).Select(a => a.Transport.Id));
    }

    [Fact]
    public void 搬送元が上限なら急ぎの搬送は同じ搬送元へ向かっているAGVだけを付け替える()
    {
        var queue = new TransportQueue();
        var near = queue.Add(Request("C-1", 10), BaseTime);
        var alsoNear = queue.Add(Request("C-2", 10), BaseTime);
        var elsewhere = queue.Add(From("S2", "C-3", 10), BaseTime);
        queue.AssignWaiting([IdleAgv("AG0001"), IdleAgv("AG0002"), IdleAgv("AG0003")], AnyCost);
        var urgent = queue.Add(Request("C-4", 10, TransportPriority.Rank(1)), BaseTime);
        TimeSpan? Cost(AgvCandidate agv, PanelId source) => TimeSpan.FromSeconds(agv.Id == elsewhere.AssignedAgv ? 1 : 10); // 別の搬送元の AGV のほうが近い
        var active = ActiveOf(near, alsoNear, elsewhere);

        var assigned = Assert.Single(queue.AssignWaiting([IdleAgv("AG0004"), .. active.Keys.Select(agv => BusyAgv(agv.Value))], Cost, active: active));

        Assert.Equal((urgent.Id, near.Id), (assigned.Transport.Id, assigned.Released?.Id)); // 待機中の AG0004 も、向かわせると上限を超えるので使わない
        Assert.True(queue.IsCrowded(near));
    }

    [Fact]
    public void AGVがもう積んでいないAGV自身が搬送元の搬送だけを取りやめて待ち行列から外す()
    {
        var queue = new TransportQueue();
        var ordinary = queue.Add(Request("C-1", 10), BaseTime);
        var held = queue.Add(Request("C-2", 10) with { FromAgv = new AgvSerialNumber("AG0001"), LoadedBy = new TransportId(91) }, BaseTime);
        var unheld = queue.Add(Request("C-3", 10) with { FromAgv = new AgvSerialNumber("AG0002"), LoadedBy = new TransportId(92) }, BaseTime);

        var canceled = queue.CancelUnheld(request => request.FromAgv == new AgvSerialNumber("AG0001"));

        Assert.Equal([unheld.Id], canceled.Select(t => t.Id));
        Assert.Equal(TransportStage.Canceled, unheld.Stage);
        Assert.Equal([ordinary.Id, held.Id], queue.Waiting.Select(t => t.Id));
    }
}
