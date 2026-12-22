using FlowHub.Map.Contracts;
using FlowHub.Routing.Contracts;
using FlowHub.Traffic.Application;
using FlowHub.Traffic.Contracts;
using FlowHub.Traffic.Domain;

namespace FlowHub.Traffic.Tests;

/// <summary>
/// まだ AGV に渡していないコマンドがあるときに止まった AGV の、コマンドの取り下げと予約のテスト（ランダムな現場のテストで見つけた。2026-12-22）。
/// 十字路：N →(180度) M →(180度) S と、E →(270度) M →(270度) W が、M で交わる。
/// </summary>
public class StopWithPendingCommandTests
{
    private static readonly AgvSerialNumber Agv1 = new("AG0001");
    private static readonly AgvSerialNumber Agv2 = new("AG0002");
    private static readonly CancellationToken None = CancellationToken.None;

    private static PanelId P(string id) => new(id);

    private static TrafficService Create() => TrafficFactory.Create(TrafficFactory.Crossroads(), new IgnoringPublisher(), TrafficFactory.Clock());

    private static string[] Reserved(TrafficService service, AgvSerialNumber agv) => [.. service.GetAgv(agv).ReservedPanels.Select(p => p.Value).Order(StringComparer.Ordinal)];

    [Theory]
    [InlineData(AgvReportedError.CrossMissed, AgvState.Error)]
    [InlineData(AgvReportedError.BumperPressed, AgvState.EmergencyStopped)]
    public async Task まだ渡していないアラームクリアはAGVがエラーで止まったら渡さない(AgvReportedError kind, AgvState state)
    {
        using var service = Create();
        await service.ReadyAgvAsync(Agv1, new Pose("N", 180));
        await service.MoveAgvAsync(Agv1, P("S"), MoveDeadline.None, "move-1", None);
        var motion = Assert.IsType<MotionCommand>(Assert.Single(await service.HandleCommandRequestAsync(Agv1, 1, None)));
        await service.HandleAgvErrorAsync(Agv1, AgvReportedError.BumperPressed, None);
        await service.ClearAlarmAsync(Agv1, None);

        // 前の停止のためのアラームクリアを渡す前に、次のエラーが届いた。渡すと、人が確かめないまま続きを走り出す
        await service.HandleAgvErrorAsync(Agv1, kind, None);

        Assert.Empty(await service.HandleCommandRequestAsync(Agv1, motion.Number, None));
        Assert.Equal(state, service.GetAgv(Agv1).State);
    }

    [Fact]
    public async Task 渡す前に取り下げた区間の予約は経路が変わったら外す()
    {
        using var service = Create();
        await service.ReadyAgvAsync(Agv1, new Pose("N", 180));
        await service.ReadyAgvAsync(Agv2, new Pose("E", 270));
        await service.MoveAgvAsync(Agv1, P("S"), MoveDeadline.None, "move-1", None);
        await service.EmergencyStopAsync(Agv1, None); // N → M → S の区間は、まだ渡していないので取り下げる（予約は保つ）
        Assert.Equal(["M", "N", "S"], Reserved(service, Agv1));

        await service.MoveAgvAsync(Agv1, P("M"), MoveDeadline.None, "move-1b", None);

        Assert.Equal(["M", "N"], Reserved(service, Agv1));
    }

    [Fact]
    public async Task 渡す前に取り下げた区間の予約はサーバーを再起動したあとのアラームクリアで外す()
    {
        var numbers = new InMemoryCommandNumberStore();
        var travels = new InMemoryAgvTravelStore();
        TrafficService Start() => TrafficFactory.Create(TrafficFactory.Crossroads(), new IgnoringPublisher(), TrafficFactory.Clock(), commandNumbers: numbers, travels: travels);
        using (var before = Start())
        {
            await before.ReadyAgvAsync(Agv1, new Pose("N", 180));
            await before.MoveAgvAsync(Agv1, P("S"), MoveDeadline.None, "move-1", None);
            await before.EmergencyStopAsync(Agv1, None);
            await before.ClearAlarmAsync(Agv1, None);
        }

        using var after = Start();
        after.RegisterAgv(Agv1, TrafficFactory.Motion);
        var clear = (await after.HandleCommandRequestAsync(Agv1, 1, None)).OfType<AlarmClearCommand>().Single();
        await after.HandleAlarmClearedAsync(Agv1, clear.Number, None);

        Assert.Equal(["N"], Reserved(after, Agv1));
    }

    [Fact]
    public async Task 受け取っていなかった区間を取り下げたら今いるところから経路を求め直す()
    {
        using var service = Create();
        await service.ReadyAgvAsync(Agv1, new Pose("N", 180));
        await service.MoveAgvAsync(Agv1, P("W"), MoveDeadline.None, "move-1", None);
        Assert.Single(await service.HandleCommandRequestAsync(Agv1, 1, None)); // 渡した（M へ前進、270度へ回転）が、応答が失われた
        await service.StopAgvAsync(Agv1, "cancel", None);
        await service.MoveAgvAsync(Agv1, P("E"), MoveDeadline.None, "move-1b", None); // 渡した区間を終えた M からの経路になる

        var motion = Assert.IsType<MotionCommand>(Assert.Single(await service.HandleCommandRequestAsync(Agv1, 1, None)));

        // N にいるままなので、M へ前進するところから（M からの続きを渡すと、向きもパネルも合わない）
        Assert.Equal(new ForwardCommand(800, P("M")), motion.Steps[0]);
    }

    [Fact]
    public async Task 異常のAGVは経路を取りやめても予約を保つ()
    {
        using var service = Create();
        await service.ReadyAgvAsync(Agv1, new Pose("N", 180));
        await service.MoveAgvAsync(Agv1, P("S"), MoveDeadline.None, "move-1", None);
        var motion = Assert.IsType<MotionCommand>(Assert.Single(await service.HandleCommandRequestAsync(Agv1, 1, None)));
        await service.HandleAgvErrorAsync(Agv1, AgvReportedError.CrossMissed, None);
        await service.HandleMoveCompletedAsync(Agv1, motion.Number, MoveDirection.Forward, P("M"), None); // 止まる前に終えた動作

        await service.StopAgvAsync(Agv1, "cancel", None);

        Assert.Equal(["M", "N", "S"], Reserved(service, Agv1)); // 本当にどこにいるかわからないので、位置リセットまで外さない
    }
}
