using FlowHub.Map.Contracts;
using FlowHub.Routing.Contracts;
using FlowHub.Traffic.Application;
using FlowHub.Traffic.Contracts;
using FlowHub.Traffic.Domain;

namespace FlowHub.Traffic.Tests;

/// <summary>
/// 位置リセットや頼み直しのあとに、行き先を取り違えたり、だまって止まったりしないことのテスト（ランダムな現場のテストで見つけた。2026-12-22）。
/// 十字路：N →(180度) M →(180度) S と、E →(270度) M →(270度) W が、M で交わる。
/// </summary>
public class LostDestinationTests
{
    private static readonly AgvSerialNumber Agv1 = new("AG0001");
    private static readonly AgvSerialNumber Agv2 = new("AG0002");
    private static readonly CancellationToken None = CancellationToken.None;

    private static PanelId P(string id) => new(id);

    private static TrafficService Create() => TrafficFactory.Create(TrafficFactory.Crossroads(), new IgnoringPublisher(), TrafficFactory.Clock());

    [Fact]
    public async Task 位置リセットの完了を待つ間に緊急停止した行き先のあるAGVがいてもほかのAGVを動かせる()
    {
        using var service = Create();
        await service.ReadyAgvAsync(Agv1, new Pose("N", 180));
        await service.ReadyAgvAsync(Agv2, new Pose("E", 270));
        await service.EmergencyStopAsync(Agv2, None);
        await service.MoveAgvAsync(Agv2, P("W"), MoveDeadline.None, "move-2", None);
        await service.ResetPositionAsync(Agv2, new KnownAgvPosition(P("E"), new Heading(270)), None);
        await service.EmergencyStopAsync(Agv2, None);

        // 位置リセットを待つ AGV は、緊急停止していても、動かせない障害物にする（全台の計画を立て直しても、失敗しない）
        await service.SetHasTransportAsync(Agv1, true, None);
        Assert.Equal(MoveResult.Started, await service.MoveAgvAsync(Agv1, P("S"), MoveDeadline.None, "move-1", None));
        Assert.Equal(AgvState.EmergencyStopped, service.GetAgv(Agv2).State);
    }

    [Fact]
    public async Task 行き先のあるAGVは位置リセットが済んだらリセットした位置から走り出す()
    {
        using var service = Create();
        await service.ReadyAgvAsync(Agv1, new Pose("N", 180));
        await service.MoveAgvAsync(Agv1, P("S"), MoveDeadline.None, "move-1", None);
        await service.EmergencyStopAsync(Agv1, None);
        await service.ResetPositionAsync(Agv1, new KnownAgvPosition(P("N"), new Heading(180)), None);
        var reset = (await service.HandleCommandRequestAsync(Agv1, 1, None)).OfType<PositionResetCommand>().Single();

        await service.HandlePositionResetCompletedAsync(Agv1, reset.Number, None);

        var motion = Assert.IsType<MotionCommand>(Assert.Single(await service.HandleCommandRequestAsync(Agv1, reset.Number, None)));
        Assert.Equal([new ForwardCommand(800, P("M")), new ForwardCommand(800, P("S"))], motion.Steps);
    }

    [Fact]
    public async Task 待っていた相手がそのパネルに着いて止まったら計画を立て直す()
    {
        // A →(180度。遠い) N →(180度) M と、E →(270度) M →(270度) W が、M で交わる。M の南（180度）に待機パネル P
        static Panel Normal(string id) => new(P(id), PanelType.Normal, HasChargingPin: false);
        static Connection Line(string from, string to, int heading, int distance = 800) => new(P(from), P(to), distance, new Heading(heading), OneWay: false);
        var map = TrafficFactory.MapOf(
            [Normal("A"), Normal("N"), Normal("M"), Normal("E"), Normal("W"), new Panel(P("P"), PanelType.Standby, HasChargingPin: false)],
            [Line("A", "N", 180, 8000), Line("N", "M", 180), Line("E", "M", 270), Line("M", "W", 270), Line("M", "P", 180)]);
        using var service = TrafficFactory.Create(map, new IgnoringPublisher(), TrafficFactory.Clock());
        await service.ReadyAgvAsync(Agv1, new Pose("A", 180));
        await service.ReadyAgvAsync(Agv2, new Pose("E", 270));

        // AG0001 は M まで行って止まる。M までの区間を渡したので、M は予約済み。AG0002 は、時刻の計画では先に M を通り抜けるが、予約を待つ
        await service.MoveAgvAsync(Agv1, P("M"), MoveDeadline.None, "move-1", None);
        var motion = Assert.IsType<MotionCommand>(Assert.Single(await service.HandleCommandRequestAsync(Agv1, 1, None)));
        await service.MoveAgvAsync(Agv2, P("W"), MoveDeadline.None, "move-2", None);
        Assert.Equal(AgvWaiting.For(Agv1, P("M")), service.GetAgv(Agv2).Waiting);

        await service.HandleMoveCompletedAsync(Agv1, motion.Number, MoveDirection.Forward, P("N"), None);
        await service.HandleMoveCompletedAsync(Agv1, motion.Number, MoveDirection.Forward, P("M"), None);

        // AG0001 は止まり続けるので、待っていても空かない。立て直して、AG0001 を待機パネルへどかす
        var aside = Assert.IsType<MotionCommand>(Assert.Single(await service.HandleCommandRequestAsync(Agv1, motion.Number, None)));
        Assert.Equal([new ForwardCommand(800, P("P"))], aside.Steps);
    }

    [Fact]
    public async Task 順番待ちの間に今いるパネルへ頼み直したら着いたことを知らせる()
    {
        var events = new RecordingPublisher();
        using var service = TrafficFactory.Create(TrafficFactory.Crossroads(), events, TrafficFactory.Clock());
        await service.ReadyAgvAsync(Agv1, new Pose("N", 180));
        await service.ReadyAgvAsync(Agv2, new Pose("E", 270));
        await service.MoveAgvAsync(Agv2, P("W"), MoveDeadline.None, "move-2", None);
        await service.MoveAgvAsync(Agv1, P("S"), MoveDeadline.None, "move-1", None);
        Assert.IsType<WaitingForTurn>(service.GetAgv(Agv1).Waiting); // 経路はあるが、AG0002 が M を通るのを待っている

        Assert.Equal(MoveResult.AlreadyThere, await service.MoveAgvAsync(Agv1, P("N"), MoveDeadline.None, "move-1b", None));

        Assert.Equal([P("N")], events.Of<AgvArrived>().Select(arrived => arrived.Panel));
        Assert.Null(service.DestinationOf(Agv1));
    }

    [Fact]
    public async Task 行き先のパネルへ位置リセットしたら着いたことを知らせる()
    {
        var events = new RecordingPublisher();
        using var service = TrafficFactory.Create(TrafficFactory.Crossroads(), events, TrafficFactory.Clock());
        await service.ReadyAgvAsync(Agv1, new Pose("N", 180));
        await service.MoveAgvAsync(Agv1, P("M"), MoveDeadline.None, "move-1", None);
        await service.EmergencyStopAsync(Agv1, None);
        await service.ResetPositionAsync(Agv1, new KnownAgvPosition(P("M"), new Heading(180)), None); // 人が M まで動かした
        var reset = (await service.HandleCommandRequestAsync(Agv1, 1, None)).OfType<PositionResetCommand>().Single();

        await service.HandlePositionResetCompletedAsync(Agv1, reset.Number, None);

        Assert.Equal([P("M")], events.Of<AgvArrived>().Select(arrived => arrived.Panel));
        Assert.Null(service.DestinationOf(Agv1));
    }

    [Fact]
    public async Task 塞がれて待っている間に今いるパネルへ頼み直したら前の行き先へは走り出さない()
    {
        using var service = Create();
        await service.ReadyAgvAsync(Agv1, new Pose("N", 180));
        await service.ReadyAgvAsync(Agv2, new Pose("M", 270), control: ControlStatus.Locked);
        Assert.Equal(MoveResult.Waiting, await service.MoveAgvAsync(Agv1, P("S"), MoveDeadline.None, "move-1", None));

        Assert.Equal(MoveResult.AlreadyThere, await service.MoveAgvAsync(Agv1, P("N"), MoveDeadline.None, "move-2", None));

        // 塞いでいた AGV がどいても、N に止まったまま
        await service.ChangeControlStatusAsync(Agv2, ControlStatus.Auto, PositionReset.None, None);
        await service.MoveAgvAsync(Agv2, P("W"), MoveDeadline.None, "move-3", None);
        var motion = (await service.HandleCommandRequestAsync(Agv2, 1, None)).OfType<MotionCommand>().Single();
        await service.HandleMoveCompletedAsync(Agv2, motion.Number, MoveDirection.Forward, P("W"), None);
        Assert.Null(service.DestinationOf(Agv1));
        Assert.Empty(await service.HandleCommandRequestAsync(Agv1, 1, None));
    }
}
