using FlowHub.Map.Contracts;
using FlowHub.Routing.Contracts;
using FlowHub.Traffic.Contracts;
using FlowHub.Traffic.Domain;

namespace FlowHub.Traffic.Tests;

/// <summary>全台の計画での役（動かすか、障害物にするか）と、計画する順番のテスト。</summary>
public class FleetPlanOrderTests
{
    private const long NoneReceived = -1;
    private static readonly MotionProfile Motion = new(500, 250, 90);
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 9, 0, 0, TimeSpan.Zero);

    /// <summary>位置リセット待ち（まだコマンドを受け取っていない）の AGV。</summary>
    private static AgvOperation Resetting(string id, ControlStatus control = ControlStatus.Auto)
    {
        var travel = new AgvTravel(new AgvSerialNumber(id), new PanelReservations());
        travel.ResetPosition(new Pose("T", 0));
        return new AgvOperation(travel, Motion) { Control = control };
    }

    /// <summary>位置リセットを終えて、待機中の AGV。</summary>
    private static AgvOperation Idle(string id, ControlStatus control = ControlStatus.Auto)
    {
        var agv = Resetting(id, control);
        agv.Travel.OnCommandRequest(NoneReceived);
        agv.Travel.OnPositionResetCompleted(1);
        return agv;
    }

    /// <summary>行き先のある、待機中の AGV。</summary>
    private static AgvOperation Heading(string id, DateTimeOffset? neededBy, long requestOrder)
    {
        var agv = Idle(id);
        agv.Destination = new PanelId("S");
        agv.NeededBy = neededBy;
        agv.RequestOrder = requestOrder;
        return agv;
    }

    [Fact]
    public void システムが動かす待機中のAGVは計画で動かす()
    {
        Assert.Equal(PlanningRole.Participant, FleetPlanOrder.RoleOf(Idle("AG0001")));
        Assert.Equal(PlanningRole.Participant, FleetPlanOrder.RoleOf(Idle("AG0001", ControlStatus.AssignmentPaused)));
    }

    [Fact]
    public void マニュアルの行き先は計画で動かし1つずつの動作やロックは人が動かすものとして障害物にする()
    {
        var moving = Idle("AG0001", ControlStatus.Manual);
        moving.SetManualDestination(new PanelId("S"), arrivalHeading: null);

        Assert.Equal(PlanningRole.Participant, FleetPlanOrder.RoleOf(moving));
        Assert.Equal(PlanningRole.HeldByPerson, FleetPlanOrder.RoleOf(Idle("AG0001", ControlStatus.Manual)));
        Assert.Equal(PlanningRole.HeldByPerson, FleetPlanOrder.RoleOf(Idle("AG0001", ControlStatus.Locked)));
    }

    [Fact]
    public void 切り離しから戻す位置リセット待ちは人が動かすものとして障害物にする()
    {
        var agv = Resetting("AG0001", ControlStatus.Detached);
        agv.PendingControl = ControlStatus.Auto;

        Assert.Equal(PlanningRole.HeldByPerson, FleetPlanOrder.RoleOf(agv));
    }

    [Fact]
    public void 逃がしているAGVは障害物にする()
    {
        var agv = Idle("AG0001");
        agv.EscapingTo = new PanelId("W");

        Assert.Equal(PlanningRole.Escaping, FleetPlanOrder.RoleOf(agv));
    }

    [Fact]
    public void 位置リセット待ちは障害物にするが止まっているとは扱わない()
    {
        Assert.Equal(PlanningRole.ResettingPosition, FleetPlanOrder.RoleOf(Resetting("AG0001")));
    }

    [Fact]
    public void 異常と長引いた緊急停止は止まっている障害物にし長引いていない緊急停止は計画で動かす()
    {
        var faulted = Idle("AG0001");
        faulted.Travel.OnAgvError(AgvReportedError.CrossMissed);
        var stopped = Idle("AG0002");
        stopped.Travel.EmergencyStop();

        Assert.Equal(PlanningRole.Stopped, FleetPlanOrder.RoleOf(faulted));
        Assert.Equal(PlanningRole.Participant, FleetPlanOrder.RoleOf(stopped));

        stopped.StoppedLong = true;
        Assert.Equal(PlanningRole.Stopped, FleetPlanOrder.RoleOf(stopped));
    }

    [Fact]
    public void 計画で動かす役だけが障害物でない()
    {
        Assert.False(FleetPlanOrder.IsObstacle(PlanningRole.Participant));
        Assert.True(FleetPlanOrder.IsObstacle(PlanningRole.HeldByPerson));
        Assert.True(FleetPlanOrder.IsObstacle(PlanningRole.Escaping));
        Assert.True(FleetPlanOrder.IsObstacle(PlanningRole.ResettingPosition));
        Assert.True(FleetPlanOrder.IsObstacle(PlanningRole.Stopped));
    }

    [Fact]
    public void 想定していない役は例外にする()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => FleetPlanOrder.IsObstacle((PlanningRole)99));
    }

    [Fact]
    public void マニュアルの行き先を一番先に計画し行き先のないAGVは最後にする()
    {
        var manual = Idle("AG0009", ControlStatus.Manual);
        manual.SetManualDestination(new PanelId("S"), arrivalHeading: null);
        var noDestination = Idle("AG0001");
        var transport = Heading("AG0005", Now, requestOrder: 1);

        var ordered = FleetPlanOrder.Order([noDestination, transport, manual]);

        Assert.Equal([manual, transport, noDestination], ordered);
    }

    [Fact]
    public void 行き先のあるAGVは必要時刻の早い順で必要時刻のない移動はそのあと()
    {
        var later = Heading("AG0001", Now.AddMinutes(10), requestOrder: 1);
        var earlier = Heading("AG0002", Now, requestOrder: 2);
        var noDeadline = Heading("AG0003", neededBy: null, requestOrder: 0);

        var ordered = FleetPlanOrder.Order([noDeadline, later, earlier]);

        Assert.Equal([earlier, later, noDeadline], ordered);
    }

    [Fact]
    public void 必要時刻が同じなら頼まれた順で頼まれた順も同じならIDの順()
    {
        var second = Heading("AG0001", Now, requestOrder: 2);
        var firstB = Heading("AG0003", Now, requestOrder: 1);
        var firstA = Heading("AG0002", Now, requestOrder: 1);

        var ordered = FleetPlanOrder.Order([second, firstB, firstA]);

        Assert.Equal([firstA, firstB, second], ordered);
    }
}
