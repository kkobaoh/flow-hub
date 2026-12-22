using FlowHub.Map.Contracts;
using FlowHub.PathPlanning.Contracts;
using FlowHub.Routing.Contracts;
using FlowHub.Traffic.Contracts;
using FlowHub.Traffic.Domain;

namespace FlowHub.Traffic.Tests;

/// <summary>AGV ごとの交通整理での扱い（だれが動かすか、全台の計画でどう扱うか）と、待ちのグラフのテスト。</summary>
public class AgvOperationTests
{
    private const long NoneReceived = -1;
    private static readonly AgvSerialNumber Agv1 = new("AG0001");
    private static readonly AgvSerialNumber Agv2 = new("AG0002");
    private static readonly MotionProfile Motion = new(500, 250, 90);

    /// <summary>位置リセット待ち（まだコマンドを受け取っていない）の AGV。</summary>
    private static AgvOperation Resetting(AgvSerialNumber id, PanelReservations? reservations = null)
    {
        var travel = new AgvTravel(id, reservations ?? new PanelReservations());
        travel.ResetPosition(new Pose("T", 0));
        return new AgvOperation(travel, Motion);
    }

    /// <summary>位置リセットを終えて、待機中の AGV。</summary>
    private static AgvOperation Idle(AgvSerialNumber id, ControlStatus control = ControlStatus.Auto)
    {
        var agv = Resetting(id);
        agv.Travel.OnCommandRequest(NoneReceived);
        agv.Travel.OnPositionResetCompleted(1);
        agv.Control = control;
        return agv;
    }

    [Fact]
    public void システムが動かすのはオートか割り当て停止のときだけ()
    {
        Assert.True(Idle(Agv1, ControlStatus.Auto).IsSystemControlled);
        Assert.True(Idle(Agv1, ControlStatus.AssignmentPaused).IsSystemControlled);
        Assert.False(Idle(Agv1, ControlStatus.Manual).IsSystemControlled);
        Assert.False(Idle(Agv1, ControlStatus.Detached).IsSystemControlled);
    }

    [Fact]
    public void マニュアルは行き先があれば行き先へ走らせなければ1つずつ動かしている()
    {
        var agv = Idle(Agv1, ControlStatus.Manual);
        Assert.True(agv.IsManualStepping);
        Assert.False(agv.IsManualMoving);
        Assert.Equal(ManualActivity.None, agv.ManualActivity); // 動作を渡していない

        agv.SetManualDestination(new PanelId("S"), arrivalHeading: 90);
        Assert.True(agv.IsManualMoving);
        Assert.False(agv.IsManualStepping);
        Assert.Equal(ManualActivity.Destination, agv.ManualActivity);
        Assert.Equal(ManualActivity.None, Idle(Agv1).ManualActivity); // オートなら、マニュアルで走らせていない
    }

    [Fact]
    public void 行き先を設定し直すと着いたときの向きも消える()
    {
        var agv = Idle(Agv1, ControlStatus.Manual);
        agv.SetManualDestination(new PanelId("S"), arrivalHeading: 90);
        Assert.Equal(90, agv.ArrivalHeading);

        agv.Destination = new PanelId("N");

        Assert.Null(agv.ArrivalHeading);
    }

    [Fact]
    public void 行き先を捨てると逃がす先と計画の結果も消える()
    {
        var agv = Idle(Agv1);
        agv.Destination = new PanelId("S");
        agv.EscapingTo = new PanelId("W");

        agv.DropDestination();

        Assert.Null(agv.Destination);
        Assert.Null(agv.EscapingTo);
        Assert.Null(agv.PlanStatus);
    }

    [Fact]
    public void 切り離し中で戻す操作を受けていなければ計画にもコマンドにも入れない()
    {
        var agv = Idle(Agv1, ControlStatus.Detached);
        Assert.True(agv.IsDetachedForGood);

        agv.PendingControl = ControlStatus.Auto;
        Assert.False(agv.IsDetachedForGood);
    }

    [Fact]
    public void 計画で障害物にするのはシステムが動かさないか逃がしているか止まっているAGV()
    {
        Assert.False(Idle(Agv1).IsFixedInPlan);
        Assert.True(Idle(Agv1, ControlStatus.Manual).IsFixedInPlan); // 1つずつ動かしている
        Assert.True(Resetting(Agv1).IsObstacle); // 位置リセット待ち
        Assert.True(Resetting(Agv1).IsFixedInPlan);

        var moving = Idle(Agv1, ControlStatus.Manual);
        moving.SetManualDestination(new PanelId("S"), arrivalHeading: null);
        Assert.False(moving.IsFixedInPlan); // マニュアルの行き先は、計画する

        var escaping = Idle(Agv1);
        escaping.EscapingTo = new PanelId("W");
        Assert.True(escaping.IsFixedInPlan);
    }

    [Fact]
    public void どかしてよいのは行き先がなく待機中でキャリアが上がっていて充電ピンにいないAGV()
    {
        var agv = Idle(Agv1);

        Assert.True(agv.CanBeMovedAside(onChargingPin: false));
        Assert.False(agv.CanBeMovedAside(onChargingPin: true));
        Assert.False(Resetting(Agv1).CanBeMovedAside(onChargingPin: false));

        agv.Destination = new PanelId("S");
        Assert.False(agv.CanBeMovedAside(onChargingPin: false));
    }

    [Fact]
    public void 搬送のあるAGVは行き先がなく待機中でもどかさない()
    {
        // 搬送元や搬送先に着いてから、キャリアを下げるまでの間など（docs/domain/traffic.md「搬送も移動もない AGV」）
        var agv = Idle(Agv1);
        agv.HasTransport = true;

        Assert.False(agv.CanBeMovedAside(onChargingPin: false));
    }

    [Fact]
    public void ほかのコンテキストに見せる状態は走行の状態から決まる()
    {
        Assert.Equal(AgvState.ResettingPosition, Resetting(Agv1).State);
        Assert.Equal(AgvState.Idle, Idle(Agv1).State);
        Assert.Equal(AgvState.Unregistered, new AgvOperation(new AgvTravel(Agv1, new PanelReservations()), Motion).State);
    }

    [Fact]
    public void 無視した通知だけにわけを付ける()
    {
        Assert.Null(ReportJudgement.IgnoredReasonOf(NotificationOutcome.Accepted));
        Assert.Null(ReportJudgement.IgnoredReasonOf(NotificationOutcome.Logged));
        Assert.Null(ReportJudgement.IgnoredReasonOf(NotificationOutcome.Fault));
        Assert.Equal(IgnoredReportReason.Meaningless, ReportJudgement.IgnoredReasonOf(NotificationOutcome.Rejected));
        Assert.Equal(IgnoredReportReason.Duplicate, ReportJudgement.IgnoredReasonOf(NotificationOutcome.IgnoredDuplicate));
        Assert.Equal(IgnoredReportReason.Stale, ReportJudgement.IgnoredReasonOf(NotificationOutcome.IgnoredStale));
        Assert.Equal(IgnoredReportReason.Unexpected, ReportJudgement.IgnoredReasonOf(NotificationOutcome.IgnoredUnexpected));
        Assert.Equal(IgnoredReportReason.InError, ReportJudgement.IgnoredReasonOf(NotificationOutcome.IgnoredInError));
        Assert.Equal(IgnoredReportReason.Detached, ReportJudgement.IgnoredReasonOf(NotificationOutcome.IgnoredDetached));
    }

    [Fact]
    public void 待っていないAGVだけなら待ちのグラフは空()
    {
        var reservations = new PanelReservations();

        Assert.Empty(WaitGraphs.Of([Idle(Agv1), Idle(Agv2)], reservations, gate: null));
    }

    [Fact]
    public void 塞がれていて計画が立たないAGVは塞いでいるAGVを待っている()
    {
        // 行き止まりの2台が、互いに相手のいるパネルを行き先にしている（docs/domain/traffic.md「保険：デッドロックを検出して解消する」）
        var agv1 = Idle(Agv1);
        agv1.Destination = new PanelId("S");
        agv1.SetPlanResult(PlanStatus.Blocked, [Agv2]);
        var agv2 = Idle(Agv2);
        agv2.Destination = new PanelId("W");
        agv2.SetPlanResult(PlanStatus.Blocked, [Agv1]);

        var graph = WaitGraphs.Of([agv1, agv2], new PanelReservations(), gate: null);

        Assert.Equal([Agv2], graph[Agv1]);
        Assert.Equal([Agv1], graph[Agv2]);
        Assert.Equal([Agv1, Agv2], WaitCycles.Find(graph));
    }

    [Fact]
    public void 塞がれていて待機パネルへ退く途中で順番を待っていれば区間のパネルの相手を待っている()
    {
        var reservations = new PanelReservations();
        var agv1 = Resetting(Agv1, reservations);
        agv1.Travel.OnCommandRequest(NoneReceived);
        agv1.Travel.OnPositionResetCompleted(1);
        agv1.Destination = new PanelId("S");
        agv1.SetPlanResult(PlanStatus.Blocked, [Agv2]);
        var agv3 = new AgvSerialNumber("AG0003");
        Assert.True(reservations.TryReserve(agv3, [new PanelId("P")]).Succeeded);
        agv1.Travel.SetRoute([new TravelSection([new ForwardCommand(800, new PanelId("P"))], [new PanelId("T"), new PanelId("P")], new Pose("P", 0))], dispatchNow: true);

        var graph = WaitGraphs.Of([agv1], reservations, gate: null);

        Assert.Equal([agv3], graph[Agv1]);
    }

    [Fact]
    public void 塞いでいる相手は塞がれていて行けないときだけ持つ()
    {
        var agv = Idle(Agv1);
        agv.Destination = new PanelId("S");
        agv.SetPlanResult(PlanStatus.Blocked, [Agv2]);

        agv.SetPlanResult(PlanStatus.Planned, [Agv2]);
        Assert.Empty(agv.BlockedBy);

        agv.SetPlanResult(PlanStatus.Blocked, [Agv2]);
        agv.DropDestination();
        Assert.Null(agv.PlanStatus);
        Assert.Empty(agv.BlockedBy);
    }

    [Fact]
    public void 寄り道は新しく始まったときだけ知らせ行き先を捨てたら忘れる()
    {
        var agv = Idle(Agv1);
        agv.Destination = new PanelId("S");
        var viaW = new DetourVia("W", "わけ");

        Assert.True(agv.ChangeDetour(viaW));
        Assert.False(agv.ChangeDetour(new DetourVia("W", "立て直しても同じ"))); // 同じ待機パネルへの寄り道が続いている
        Assert.True(agv.ChangeDetour(new DetourVia("E", "別の待機パネル")));
        Assert.False(agv.ChangeDetour(new NoDetour()));

        agv.ChangeDetour(viaW);
        agv.DropDestination();
        Assert.True(agv.ChangeDetour(viaW)); // 忘れているので、また新しい寄り道
    }
}
