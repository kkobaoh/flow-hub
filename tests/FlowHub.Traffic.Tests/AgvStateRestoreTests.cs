using FlowHub.Map;
using FlowHub.Map.Contracts;
using FlowHub.Routing.Contracts;
using FlowHub.Traffic.Application;
using FlowHub.Traffic.Contracts;
using FlowHub.Traffic.Domain;

namespace FlowHub.Traffic.Tests;

/// <summary>
/// サーバーを再起動したとき、AGV の状態（異常、緊急停止中、位置リセット待ちの段階）、キャリアの状態、待っているコマンドも戻すことのテスト
/// （docs/domain/system.md「外部とのやり取りと、再起動の決まり」。2026-12-11 に決定。C7）。異常だった AGV を「待機中」として戻さない（基本の原則2）。
/// </summary>
/// <remarks>十字路：N →(180度) M →(180度) S と、E →(270度) M →(270度) W が、M で交わる。受け渡しの道：T（受け渡しパネル）→(180度) U。</remarks>
public class AgvStateRestoreTests
{
    private static readonly AgvSerialNumber Agv1 = new("AG0001");
    private static readonly AgvSerialNumber Agv2 = new("AG0002");
    private static readonly CancellationToken None = CancellationToken.None;

    private static PanelId P(string id) => new(id);

    /// <summary>再起動しても残る保存場所（番号と走行）。同じものを渡して作り直すと「再起動した」になる。</summary>
    private sealed class Stores(IMapEditor map)
    {
        public InMemoryCommandNumberStore Numbers { get; } = new();

        public InMemoryAgvTravelStore Travels { get; } = new();

        /// <summary>コントロールステータスの保存場所（<see cref="StartWith"/> で使う）。</summary>
        public InMemoryControlStatusStore Controls { get; } = new();

        public TrafficService Start() =>
            TrafficFactory.Create(map, new IgnoringPublisher(), TrafficFactory.Clock(), commandNumbers: Numbers, travels: Travels);

        /// <summary>時計を指定し、コントロールステータスも残して起動する（AGV は登録しない）。</summary>
        public TrafficService StartWith(TimeProvider clock) =>
            TrafficFactory.Create(map, new IgnoringPublisher(), clock, commandNumbers: Numbers, controlStatuses: Controls, travels: Travels);

        /// <summary>再起動して、AG0001 を登録し直す。</summary>
        public TrafficService Restart()
        {
            var service = Start();
            service.RegisterAgv(Agv1, TrafficFactory.Motion);
            return service;
        }
    }

    private static Stores Crossroads() => new(TrafficFactory.Crossroads());

    /// <summary>受け渡しパネル T から U へ下る道。</summary>
    private static Stores TransferLine() => new(TrafficFactory.MapOf(
        [new Panel(P("T"), PanelType.Transfer, false), new Panel(P("U"), PanelType.Normal, false)],
        [new Connection(P("T"), P("U"), 800, new Heading(180), OneWay: false)]));

    /// <summary>AG0001 を N から S へ向かわせ、渡した区間（N → M → S）の最初の前進（M に着いた）まで走らせる。</summary>
    private static async Task<MotionCommand> RunHalfwayAsync(TrafficService service)
    {
        await service.ReadyAgvAsync(Agv1, new Pose("N", 180));
        await service.MoveAgvAsync(Agv1, P("S"), MoveDeadline.None, "transport-1", None);
        var motion = (await service.HandleCommandRequestAsync(Agv1, 1, None)).OfType<MotionCommand>().Single();
        Assert.Equal(NotificationOutcome.Accepted, await service.HandleMoveCompletedAsync(Agv1, motion.Number, MoveDirection.Forward, P("M"), None));
        return motion;
    }

    [Fact]
    public async Task 異常だったAGVは待機中でなく異常のまま戻す()
    {
        var stores = Crossroads();
        using (var before = stores.Start())
        {
            await before.ReadyAgvAsync(Agv1, new Pose("N", 180));
            await before.HandleAgvErrorAsync(Agv1, AgvReportedError.CrossMissed, None);
            Assert.Equal(AgvState.Error, before.GetAgv(Agv1).State);
        }

        using var after = stores.Restart();

        Assert.Equal(AgvState.Error, after.GetAgv(Agv1).State);
    }

    [Fact]
    public async Task 緊急停止中のAGVは緊急停止中のまま戻りアラームクリアの完了で続きを走れる()
    {
        var stores = Crossroads();
        MotionCommand motion;
        EmergencyStopCommand stop;
        using (var before = stores.Start())
        {
            motion = await RunHalfwayAsync(before);
            await before.EmergencyStopAsync(Agv1, None);
            stop = Assert.IsType<EmergencyStopCommand>(Assert.Single(await before.HandleCommandRequestAsync(Agv1, motion.Number, None)));
            Assert.Empty(await before.HandleCommandRequestAsync(Agv1, stop.Number, None)); // 受け取った
        }

        using var after = stores.Restart();
        Assert.Equal(AgvState.EmergencyStopped, after.GetAgv(Agv1).State);

        await after.ClearAlarmAsync(Agv1, None);
        var clear = Assert.IsType<AlarmClearCommand>(Assert.Single(await after.HandleCommandRequestAsync(Agv1, stop.Number, None)));
        Assert.Equal(NotificationOutcome.Accepted, await after.HandleAlarmClearedAsync(Agv1, clear.Number, None));
        Assert.Equal(AgvState.Moving, after.GetAgv(Agv1).State);

        Assert.Equal(NotificationOutcome.Accepted, await after.HandleMoveCompletedAsync(Agv1, motion.Number, MoveDirection.Forward, P("S"), None));
        Assert.Equal(AgvState.Idle, after.GetAgv(Agv1).State);
    }

    [Fact]
    public async Task 再起動の前に出したアラームクリアの完了を再起動のあとに受け付ける()
    {
        var stores = Crossroads();
        AlarmClearCommand clear;
        using (var before = stores.Start())
        {
            var motion = await RunHalfwayAsync(before);
            await before.EmergencyStopAsync(Agv1, None);
            await before.ClearAlarmAsync(Agv1, None);
            clear = (await before.HandleCommandRequestAsync(Agv1, motion.Number, None)).OfType<AlarmClearCommand>().Single();
        }

        using var after = stores.Restart();
        Assert.Equal(AgvState.EmergencyStopped, after.GetAgv(Agv1).State);

        Assert.Equal(NotificationOutcome.Accepted, await after.HandleAlarmClearedAsync(Agv1, clear.Number, None));
        Assert.Equal(AgvState.Moving, after.GetAgv(Agv1).State);
    }

    [Fact]
    public async Task 位置リセット待ちのAGVは位置リセット待ちのまま戻りその番号の完了を受けられる()
    {
        var stores = Crossroads();
        PositionResetCommand reset;
        using (var before = stores.Start())
        {
            before.RegisterAgv(Agv1, TrafficFactory.Motion);
            Assert.True(await before.ResetPositionAsync(Agv1, new KnownAgvPosition(new PanelId("E"), new Heading(270)), None));
            reset = (await before.HandleCommandRequestAsync(Agv1, -1, None)).OfType<PositionResetCommand>().Single();
        }

        using var after = stores.Restart();
        Assert.Equal(AgvState.ResettingPosition, after.GetAgv(Agv1).State);

        Assert.Equal(NotificationOutcome.Accepted, await after.HandlePositionResetCompletedAsync(Agv1, reset.Number, None));
        Assert.Equal(AgvState.Idle, after.GetAgv(Agv1).State);
    }

    [Fact]
    public async Task まだ渡していない位置リセットは再起動のあとに同じ番号で渡す()
    {
        var stores = Crossroads();
        using (var before = stores.Start())
        {
            before.RegisterAgv(Agv1, TrafficFactory.Motion);
            Assert.True(await before.ResetPositionAsync(Agv1, new KnownAgvPosition(new PanelId("E"), new Heading(270)), None)); // 番号 1。AGV が取りに来る前に再起動する
        }

        using var after = stores.Restart();

        var reset = Assert.IsType<PositionResetCommand>(Assert.Single(await after.HandleCommandRequestAsync(Agv1, -1, None)));
        Assert.Equal((1L, new Pose("E", 270)), (reset.Number, reset.Position));
        Assert.Equal(NotificationOutcome.Accepted, await after.HandlePositionResetCompletedAsync(Agv1, reset.Number, None));
    }

    [Fact]
    public async Task まだ渡していない緊急停止は再起動のあとに同じ番号で渡す()
    {
        var stores = Crossroads();
        MotionCommand motion;
        using (var before = stores.Start())
        {
            motion = await RunHalfwayAsync(before);
            await before.EmergencyStopAsync(Agv1, None);
        }

        using var after = stores.Restart();

        var stop = Assert.IsType<EmergencyStopCommand>(Assert.Single(await after.HandleCommandRequestAsync(Agv1, motion.Number, None)));
        Assert.Equal(motion.Number + 1, stop.Number);
    }

    [Fact]
    public async Task 待っているコマンドを残す前の形の走行は渡した区間を渡したものとして戻す()
    {
        var stores = Crossroads();
        stores.Numbers.Save(Agv1, 3);
        stores.Travels.SaveTravels(new Dictionary<AgvSerialNumber, string>
        {
            [Agv1] = """
                {"Position":{"Node":"N","Heading":180},"Reserved":["M","N","S"],
                 "Active":{"Number":2,"Commands":[{"Kind":"forward","DistanceMm":800,"To":"M"},{"Kind":"forward","DistanceMm":800,"To":"S"}],
                           "Panels":["N","M","S"],"End":{"Node":"S","Heading":180},
                           "Remaining":[{"Kind":"forward","DistanceMm":800,"To":"M"},{"Kind":"forward","DistanceMm":800,"To":"S"}]},
                 "StaleBelow":1}
                """,
        });

        using var after = stores.Restart();

        Assert.Equal((AgvState.Moving, true), (after.GetAgv(Agv1).State, after.GetAgv(Agv1).CarrierRaised));
        var motion = Assert.IsType<MotionCommand>(Assert.Single(await after.HandleCommandRequestAsync(Agv1, 1, None)));
        Assert.Equal(2, motion.Number);
    }

    [Fact]
    public async Task 下がっているキャリアは下がったまま戻す()
    {
        var stores = TransferLine();
        using (var before = stores.Start())
        {
            await before.ReadyAgvAsync(Agv1, new Pose("T", 0));
            await before.LowerCarrierAsync(Agv1, "transport-1", None);
            var lower = (await before.HandleCommandRequestAsync(Agv1, 1, None)).OfType<LowerCarrierCommand>().Single();
            Assert.Equal(NotificationOutcome.Accepted, await before.HandleCarrierLoweredAsync(Agv1, lower.Number, None));
        }

        using var after = stores.Restart();

        var view = after.GetAgv(Agv1);
        Assert.Equal((false, false, AgvState.Idle), (view.CarrierRaised, view.CarrierMoving, view.State));
        await after.RaiseCarrierAsync(Agv1, "transport-1", None); // 下がっているので上げられる
        Assert.True(after.GetAgv(Agv1).CarrierMoving);
    }

    [Fact]
    public async Task 下げている途中のキャリアは再起動のあとに下がった完了を受けられる()
    {
        var stores = TransferLine();
        LowerCarrierCommand lower;
        using (var before = stores.Start())
        {
            await before.ReadyAgvAsync(Agv1, new Pose("T", 0));
            await before.LowerCarrierAsync(Agv1, "transport-1", None);
            lower = (await before.HandleCommandRequestAsync(Agv1, 1, None)).OfType<LowerCarrierCommand>().Single();
        }

        using var after = stores.Restart();
        Assert.True(after.GetAgv(Agv1).CarrierMoving);

        Assert.Equal(NotificationOutcome.Accepted, await after.HandleCarrierLoweredAsync(Agv1, lower.Number, None));
        var view = after.GetAgv(Agv1);
        Assert.Equal((false, false), (view.CarrierRaised, view.CarrierMoving));
    }

    [Fact]
    public async Task 緊急停止で取り下げたキャリアのコマンドは再起動のあともアラームクリアのあとに渡し直す()
    {
        var stores = TransferLine();
        using (var before = stores.Start())
        {
            await before.ReadyAgvAsync(Agv1, new Pose("T", 0));
            await before.LowerCarrierAsync(Agv1, "transport-1", None); // 番号 2（まだ渡していない）
            await before.EmergencyStopAsync(Agv1, None); // 番号 3。下げるコマンドを取り下げる
        }

        using var after = stores.Restart();
        Assert.Equal(AgvState.EmergencyStopped, after.GetAgv(Agv1).State);

        var stop = Assert.IsType<EmergencyStopCommand>(Assert.Single(await after.HandleCommandRequestAsync(Agv1, 1, None)));
        await after.ClearAlarmAsync(Agv1, None);
        var clear = Assert.IsType<AlarmClearCommand>(Assert.Single(await after.HandleCommandRequestAsync(Agv1, stop.Number, None)));
        Assert.Equal(NotificationOutcome.Accepted, await after.HandleAlarmClearedAsync(Agv1, clear.Number, None));

        Assert.IsType<LowerCarrierCommand>(Assert.Single(await after.HandleCommandRequestAsync(Agv1, clear.Number, None)));
    }

    [Fact]
    public async Task 緊急停止中のまま戻したAGVは起動した時刻から数えて長引いたら障害物にして計画を立て直す()
    {
        // AG0002（E）は緊急停止中のまま戻り、先に W への頼みを受ける。AG0001（N）は S へ向かうが、十字路は AG0002 の番なので待つ
        var stores = Crossroads();
        using (var before = stores.StartWith(TrafficFactory.Clock()))
        {
            await before.ReadyAgvAsync(Agv1, new Pose("N", 180));
            await before.ReadyAgvAsync(Agv2, new Pose("E", 270));
            await before.EmergencyStopAsync(Agv2, None);
        }

        var clock = TrafficFactory.Clock();
        clock.Advance(TimeSpan.FromMinutes(10)); // 再起動まで時間がたっていても、起動した時刻から数える
        using var after = stores.StartWith(clock);
        after.RegisterAgv(Agv1, TrafficFactory.Motion);
        after.RegisterAgv(Agv2, TrafficFactory.Motion);
        Assert.Equal(AgvState.EmergencyStopped, after.GetAgv(Agv2).State);
        var now = clock.GetUtcNow();
        await after.MoveAgvAsync(Agv2, P("W"), MoveDeadline.At(now), "transport-2", None);
        await after.MoveAgvAsync(Agv1, P("S"), MoveDeadline.At(now.AddMinutes(10)), "transport-1", None);

        clock.Advance(TimeSpan.FromSeconds(59));
        await after.WhenTimersIdleAsync();
        var notYet = (await after.HandleCommandRequestAsync(Agv1, 1, None)).OfType<MotionCommand>().SingleOrDefault();
        clock.Advance(TimeSpan.FromSeconds(1));
        await after.WhenTimersIdleAsync();
        var replanned = (await after.HandleCommandRequestAsync(Agv1, 1, None)).OfType<MotionCommand>().SingleOrDefault();

        Assert.Null(notYet);
        Assert.NotNull(replanned);
    }

    [Fact]
    public async Task 切り離しから戻す位置リセットを待っている途中で再起動しても完了で戻す先へ切り替わる()
    {
        var stores = Crossroads();
        PositionResetCommand reset;
        using (var before = stores.StartWith(TrafficFactory.Clock()))
        {
            await before.ReadyAgvAsync(Agv1, new Pose("N", 180));
            await before.ChangeControlStatusAsync(Agv1, ControlStatus.Locked, PositionReset.None, None);
            await before.ChangeControlStatusAsync(Agv1, ControlStatus.Detached, PositionReset.None, None);
            Assert.True(await before.ChangeControlStatusAsync(Agv1, ControlStatus.Manual, new PositionResetTo(P("E"), new Heading(270)), None));
            reset = (await before.HandleCommandRequestAsync(Agv1, 1, None)).OfType<PositionResetCommand>().Single();
        }

        using var after = stores.StartWith(TrafficFactory.Clock());
        after.RegisterAgv(Agv1, TrafficFactory.Motion);
        Assert.Equal((ControlStatus.Detached, AgvState.ResettingPosition), (after.GetAgv(Agv1).Control, after.GetAgv(Agv1).State));

        Assert.Equal(NotificationOutcome.Accepted, await after.HandlePositionResetCompletedAsync(Agv1, reset.Number, None));

        Assert.Equal(ControlStatus.Manual, after.GetAgv(Agv1).Control);
    }

    [Fact]
    public async Task 切り離し中のまま再起動しても最後にいたパネルの予約は戻さない()
    {
        var stores = Crossroads();
        using (var before = stores.StartWith(TrafficFactory.Clock()))
        {
            await before.ReadyAgvAsync(Agv1, new Pose("N", 180));
            await before.ChangeControlStatusAsync(Agv1, ControlStatus.Locked, PositionReset.None, None);
            await before.ChangeControlStatusAsync(Agv1, ControlStatus.Detached, PositionReset.None, None);
        }

        using var after = stores.StartWith(TrafficFactory.Clock());
        after.RegisterAgv(Agv1, TrafficFactory.Motion);

        // マップの上にいない AGV は、通り道をふさがない（切り離したときと同じ。2026-12-11 に決定）
        await after.ReadyAgvAsync(Agv2, new Pose("N", 180));
        Assert.Equal(ControlStatus.Detached, after.GetAgv(Agv1).Control);
    }
}