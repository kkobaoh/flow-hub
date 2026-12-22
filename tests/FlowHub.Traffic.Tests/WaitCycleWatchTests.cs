using FlowHub.Map.Contracts;
using FlowHub.PathPlanning;
using FlowHub.PathPlanning.Contracts;
using FlowHub.Routing.Contracts;
using FlowHub.Traffic.Application;
using FlowHub.Traffic.Contracts;
using FlowHub.Traffic.Domain;
using Microsoft.Extensions.Time.Testing;

namespace FlowHub.Traffic.Tests;

/// <summary>
/// デッドロックの保険：待ちの輪を見張り、続いたら知らせて計画を立て直し、それでも解けなければ1台を待機パネルへ逃がすことのテスト。
/// </summary>
/// <remarks>
/// 全台の計画が正しければ輪はできないので、計画の部品を「輪になる計画を返す」代わりに差し替える。
/// 一本道 P1 →(0度) P2 →(0度) P3 で、P2 の南（90度）に待機パネル S がある。
/// AG0001 は P1 から P3 へ、AG0002 は P3 から P1 へ向かい、それぞれ相手が予約している今いるパネルを待つ。
/// </remarks>
public class WaitCycleWatchTests
{
    private static readonly AgvSerialNumber Agv1 = new("AG0001");
    private static readonly AgvSerialNumber Agv2 = new("AG0002");
    private static readonly DateTimeOffset Start = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly TimeSpan Delay = TimeSpan.FromSeconds(10);

    private static PanelId P(string id) => new(id);

    private static IMapEditor Line()
    {
        return TrafficFactory.MapOf(
            [
                new Panel(P("P1"), PanelType.Normal, false),
                new Panel(P("P2"), PanelType.Normal, false),
                new Panel(P("P3"), PanelType.Normal, false),
                new Panel(P("S"), PanelType.Standby, false),
            ],
            [
                new Connection(P("P1"), P("P2"), 800, new Heading(0), OneWay: false),
                new Connection(P("P2"), P("P3"), 800, new Heading(0), OneWay: false),
                new Connection(P("P2"), P("S"), 800, new Heading(90), OneWay: false),
            ]);
    }

    /// <summary>AG0001（搬送中、必要時刻あり）と AG0002（搬送なし）が、互いに相手の今いるパネルを待っている。</summary>
    private static async Task<(TrafficService Service, FakeTimeProvider Clock, RecordingPublisher Events, CrossingPlanner Planner)> CrossingAsync()
    {
        var clock = new FakeTimeProvider(Start);
        var events = new RecordingPublisher();
        var planner = new CrossingPlanner(Agv1, Agv2);
        var service = TrafficFactory.Create(Line(), events, clock, planning: new TrafficPlanningOptions { WaitCycleDelay = Delay }, fleetPlanner: planner);
        await service.ReadyAgvAsync(Agv1, new Pose("P1", 0));
        await service.ReadyAgvAsync(Agv2, new Pose("P3", 180));
        await service.MoveAgvAsync(Agv1, P("P3"), MoveDeadline.At(Start.AddMinutes(30)), "transport-1", None);
        await service.MoveAgvAsync(Agv2, P("P1"), MoveDeadline.None, "charge-2", None);
        events.Clear();
        return (service, clock, events, planner);
    }

    private static async Task<MotionCommand?> MotionOf(TrafficService service, AgvSerialNumber agv, long lastReceived) =>
        (await service.HandleCommandRequestAsync(agv, lastReceived, None)).OfType<MotionCommand>().SingleOrDefault();

    [Fact]
    public async Task 待ちの輪が決まった時間続いたら知らせて計画を立て直す()
    {
        var (_, clock, events, planner) = await CrossingAsync();
        var callsBefore = planner.Calls;

        clock.Advance(Delay - TimeSpan.FromSeconds(1));
        Assert.Empty(events.Published.OfType<WaitCycleDetected>());

        clock.Advance(TimeSpan.FromSeconds(1));

        Assert.Equal([Agv1, Agv2], Assert.Single(events.Published.OfType<WaitCycleDetected>()).Agvs);
        Assert.True(planner.Calls > callsBefore);
        Assert.Empty(events.Published.OfType<AgvEscaped>());
    }

    [Fact]
    public async Task 立て直しても解けなければ急がないAGVを一番近い空きの待機パネルへ逃がす()
    {
        var (service, clock, events, _) = await CrossingAsync();

        clock.Advance(Delay);
        clock.Advance(Delay);

        var escaped = Assert.Single(events.Published.OfType<AgvEscaped>());
        Assert.Equal((Agv2, P("S")), (escaped.Agv, escaped.Standby));
        Assert.Contains("搬送のない", escaped.Reason, StringComparison.Ordinal);
        Assert.NotNull(await MotionOf(service, Agv2, 1)); // 通る順番を待たずに、逃がす区間を渡す
    }

    /// <summary>
    /// 渡した区間を走っているあいだに計画を立て直して「塞がれている」になると、走ったまま輪に入る。逃がす経路は、走り終えるパネルから始める
    /// （今いるパネルから始めると、例外で見張りが止まり、逃がす先までの予約を握ったまま残った。100台の負荷試験で見つかった。2026-12-22）。
    /// </summary>
    [Fact]
    public async Task 走っている途中のAGVは渡した区間を走り終えるパネルから逃がす()
    {
        var clock = new FakeTimeProvider(Start);
        var events = new RecordingPublisher();
        var map = TrafficFactory.MapOf(
            [
                new Panel(P("P1"), PanelType.Normal, false),
                new Panel(P("P2"), PanelType.Normal, false),
                new Panel(P("P3"), PanelType.Normal, false),
                new Panel(P("P4"), PanelType.Normal, false),
                new Panel(P("S"), PanelType.Standby, false),
            ],
            [
                new Connection(P("P1"), P("P2"), 800, new Heading(0), OneWay: false),
                new Connection(P("P2"), P("P3"), 800, new Heading(0), OneWay: false),
                new Connection(P("P4"), P("P3"), 800, new Heading(90), OneWay: false),
                new Connection(P("P2"), P("S"), 800, new Heading(90), OneWay: false),
            ]);
        var service = TrafficFactory.Create(map, events, clock, planning: new TrafficPlanningOptions { WaitCycleDelay = Delay }, fleetPlanner: new BlockedWhileRunningPlanner());
        await service.ReadyAgvAsync(Agv1, new Pose("P1", 0));
        await service.ReadyAgvAsync(Agv2, new Pose("P4", 90));
        await service.MoveAgvAsync(Agv2, P("P1"), MoveDeadline.None, "charge-2", None); // P4 → P3 を渡す
        await service.MoveAgvAsync(Agv1, P("P3"), MoveDeadline.At(Start.AddMinutes(30)), "transport-1", None);
        var running = await MotionOf(service, Agv2, 1);
        Assert.Equal([P("P3")], running!.Steps.OfType<ForwardCommand>().Select(step => step.To));

        clock.Advance(Delay);
        clock.Advance(Delay);
        await service.WhenTimersIdleAsync();

        Assert.Equal((Agv2, P("S")), (Assert.Single(events.Published.OfType<AgvEscaped>()) is var escaped ? (escaped.Agv, escaped.Standby) : default));
        Assert.Equal([P("P4"), P("P3"), P("P2"), P("S")], service.GetAgv(Agv2).RoutePanels);
        await service.HandleMoveCompletedAsync(Agv2, running.Number, MoveDirection.Forward, P("P3"), None);
        Assert.Equal(180, Assert.IsType<RotateCommand>((await MotionOf(service, Agv2, running.Number))!.Steps[0]).Heading); // 走り終えたら、P3 で P2 のほうへ向きを変える区間が続く
    }

    [Fact]
    public async Task 逃がしたAGVは待機パネルに着いたらもとの行き先へ向かう計画に戻す()
    {
        var (service, clock, _, _) = await CrossingAsync();
        clock.Advance(Delay);
        clock.Advance(Delay);

        // AG0002 は P3 から P2 へ前進し、南へ回って S へ前進する
        long last = 1;
        while (service.GetAgv(Agv2).Position != AgvPosition.At(new PanelId("S"), new Heading(90)))
        {
            var motion = await MotionOf(service, Agv2, last);
            Assert.NotNull(motion);
            last = motion.Number;
            foreach (var step in motion.Steps)
            {
                switch (step)
                {
                    case ForwardCommand forward:
                        await service.HandleMoveCompletedAsync(Agv2, motion.Number, MoveDirection.Forward, forward.To, None);
                        break;
                    case RotateCommand rotate:
                        await service.HandleRotationCompletedAsync(Agv2, motion.Number, rotate.Heading, None);
                        break;
                    default:
                        throw new InvalidOperationException($"想定していない動作です：{step}");
                }
            }
        }

        Assert.Equal(P("P1"), service.DestinationOf(Agv2));
        Assert.NotNull(await MotionOf(service, Agv1, 1)); // 輪が解けて、AG0001 も進める
    }

    [Fact]
    public async Task 運転状態が停止のあいだは逃がさずスタートのあとに試し直す()
    {
        var (service, clock, events, _) = await CrossingAsync();
        await service.SetEvacuationEnabledAsync(false, None); // 運転状態を停止にした（システムの判断で動かさない）

        clock.Advance(Delay);
        clock.Advance(Delay);
        Assert.Single(events.Published.OfType<WaitCycleDetected>()); // 知らせと立て直しは行う
        Assert.Empty(events.Published.OfType<AgvEscaped>());
        Assert.Empty(events.Published.OfType<EscapeImpossible>());

        await service.SetEvacuationEnabledAsync(true, None); // スタート
        clock.Advance(Delay);

        Assert.Equal(Agv2, Assert.Single(events.Published.OfType<AgvEscaped>()).Agv);
    }

    /// <summary>作ったタイマーの呼び出し口を覚える時計（捨てる前に動き始めていた古いタイマーを、あとから呼んで再現する）。</summary>
    private sealed class RememberingClock(DateTimeOffset start) : FakeTimeProvider(start)
    {
        public List<Action> Callbacks { get; } = [];

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Callbacks.Add(() => callback(state));
            return base.CreateTimer(callback, state, dueTime, period);
        }
    }

    [Fact]
    public async Task 捨てる前に動き始めていた古い見張りのタイマーが来ても何もしない()
    {
        var clock = new RememberingClock(Start);
        var events = new RecordingPublisher();
        var planner = new CrossingPlanner(Agv1, Agv2);
        using var service = TrafficFactory.Create(Line(), events, clock, planning: new TrafficPlanningOptions { WaitCycleDelay = Delay }, fleetPlanner: planner);
        await service.ReadyAgvAsync(Agv1, new Pose("P1", 0));
        await service.ReadyAgvAsync(Agv2, new Pose("P3", 180));
        await service.MoveAgvAsync(Agv1, P("P3"), MoveDeadline.At(Start.AddMinutes(30)), "transport-1", None);
        await service.MoveAgvAsync(Agv2, P("P1"), MoveDeadline.None, "charge-2", None);
        var firstWatch = clock.Callbacks[^1]; // 輪を見つけて、見張りのタイマーをかけた
        clock.Advance(Delay); // 知らせて立て直し、次の見張りのタイマーをかけ直した
        await service.WhenTimersIdleAsync();
        var callsAfter = planner.Calls;

        firstWatch(); // 捨てた最初のタイマーが、捨てる前に動き始めていた
        await service.WhenTimersIdleAsync();

        Assert.Single(events.Published.OfType<WaitCycleDetected>());
        Assert.Empty(events.Published.OfType<AgvEscaped>()); // 2段目（逃がす）へ進まない
        Assert.Equal(callsAfter, planner.Calls);
    }

    [Fact]
    public async Task 輪が解けたら見張りをやめる()
    {
        var (service, clock, events, _) = await CrossingAsync();

        await service.StopAgvAsync(Agv2, "cancel", None); // AG0002 の行き先をなくす（待たなくなる）
        clock.Advance(Delay);

        Assert.Empty(events.Published.OfType<WaitCycleDetected>());
    }

    [Fact]
    public async Task どのAGVも逃がせなければ最初の1回だけ知らせて試し直す()
    {
        var (service, clock, events, _) = await CrossingAsync();
        await service.ReadyAgvAsync(new AgvSerialNumber("AG0003"), new Pose("S", 90)); // 待機パネルがふさがっている

        clock.Advance(Delay);
        clock.Advance(Delay);
        clock.Advance(Delay);

        Assert.Equal([Agv1, Agv2], Assert.Single(events.Published.OfType<EscapeImpossible>()).Agvs);
        Assert.Empty(events.Published.OfType<AgvEscaped>());
    }

    /// <summary>交差点 M の北に受け渡しパネル D1、南に受け渡しパネル ST、東に待機パネル S。</summary>
    private static IMapEditor Cross()
    {
        return TrafficFactory.MapOf(
            [
                new Panel(P("M"), PanelType.Normal, false),
                new Panel(P("D1"), PanelType.Transfer, false),
                new Panel(P("ST"), PanelType.Transfer, false),
                new Panel(P("S"), PanelType.Standby, false),
            ],
            [
                new Connection(P("M"), P("D1"), 800, new Heading(0), OneWay: false),
                new Connection(P("M"), P("ST"), 800, new Heading(180), OneWay: false),
                new Connection(P("M"), P("S"), 800, new Heading(90), OneWay: false),
            ]);
    }

    [Fact]
    public async Task 互いに相手のいる行き止まりを行き先にした2台は寄り道で解き待ちの輪にしない()
    {
        var clock = new FakeTimeProvider(Start);
        var events = new RecordingPublisher();
        var service = TrafficFactory.Create(Cross(), events, clock, planning: new TrafficPlanningOptions { WaitCycleDelay = Delay });
        await service.ReadyAgvAsync(Agv1, new Pose("D1", 0));
        await service.ReadyAgvAsync(Agv2, new Pose("ST", 180));
        await service.SetHasTransportAsync(Agv1, true, None);
        await service.SetHasTransportAsync(Agv2, true, None);

        await service.MoveAgvAsync(Agv1, P("ST"), MoveDeadline.At(Start.AddMinutes(30)), "transport-1", None);
        await service.MoveAgvAsync(Agv2, P("D1"), MoveDeadline.At(Start.AddMinutes(60)), "transport-2", None);
        await service.MapPublishedAsync(None); // 立て直しても、同じ寄り道は知らせ直さない
        clock.Advance(Delay);
        clock.Advance(Delay);

        var detoured = Assert.Single(events.Published.OfType<AgvDetoured>());
        Assert.Equal((Agv2, P("S")), (detoured.Agv, detoured.Standby)); // 必要時刻が遅いほう
        Assert.Contains("必要時刻", detoured.Reason, StringComparison.Ordinal);
        Assert.Equal([P("ST"), P("M"), P("S"), P("M"), P("D1")], service.GetAgv(Agv2).RoutePanels); // 経路が待機パネルを通る（同じ区間を2回並べない）
        Assert.IsType<NotWaiting>(service.GetAgv(Agv2).Waiting);
        Assert.Empty(events.Published.OfType<WaitCycleDetected>());
        Assert.Empty(events.Published.OfType<AgvEscaped>());
    }

    [Fact]
    public async Task 互いに相手のいる行き止まりを行き先にして計画が立たない2台も待ちの輪として逃がす()
    {
        var clock = new FakeTimeProvider(Start);
        var events = new RecordingPublisher();
        var service = TrafficFactory.Create(Cross(), events, clock, planning: new TrafficPlanningOptions { WaitCycleDelay = Delay }, fleetPlanner: new NoDetourPlanner());
        await service.ReadyAgvAsync(Agv1, new Pose("D1", 0));
        await service.ReadyAgvAsync(Agv2, new Pose("ST", 180));
        await service.SetHasTransportAsync(Agv1, true, None);
        await service.SetHasTransportAsync(Agv2, true, None);

        Assert.Equal(MoveResult.Waiting, await service.MoveAgvAsync(Agv1, P("ST"), MoveDeadline.At(Start.AddMinutes(30)), "transport-1", None));
        Assert.Equal(MoveResult.Waiting, await service.MoveAgvAsync(Agv2, P("D1"), MoveDeadline.At(Start.AddMinutes(60)), "transport-2", None));
        clock.Advance(Delay);
        Assert.Equal([Agv1, Agv2], Assert.Single(events.Published.OfType<WaitCycleDetected>()).Agvs);
        clock.Advance(Delay);

        var escaped = Assert.Single(events.Published.OfType<AgvEscaped>());
        Assert.Equal((Agv2, P("S")), (escaped.Agv, escaped.Standby)); // 必要時刻が遅いほう
        Assert.Contains("必要時刻", escaped.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 逃がしている途中で取りやめたAGVは逃がす先を忘れ次に動かす頼みで区間を渡す()
    {
        var (service, clock, _, _) = await CrossingAsync();
        clock.Advance(Delay);
        clock.Advance(Delay); // AG0002 を S へ逃がす
        var escape = await MotionOf(service, Agv2, 1); // P3 から P2 へ前進し、南へ回る
        Assert.NotNull(escape);
        await service.HandleMoveCompletedAsync(Agv2, escape.Number, MoveDirection.Forward, P("P2"), None);
        await service.HandleRotationCompletedAsync(Agv2, escape.Number, 90, None);
        await service.SetHasTransportAsync(Agv2, true, None); // 取りやめたあとに、待機パネルへどかされないようにする

        await service.StopAgvAsync(Agv2, "cancel", None); // 逃がす先（S）への残りの区間を取り下げる

        Assert.Equal([P("P2")], service.GetAgv(Agv2).ReservedPanels); // 逃がす経路のぶんの予約も外す
        Assert.Equal(MoveResult.Started, await service.MoveAgvAsync(Agv2, P("S"), MoveDeadline.None, "charge-2b", None));
        Assert.NotNull(await MotionOf(service, Agv2, escape.Number)); // 障害物のままにせず、実際に区間を渡す
    }

    [Fact]
    public async Task 逃がしている途中で位置リセットしたAGVは逃がす先を忘れ次に動かす頼みで区間を渡す()
    {
        var (service, clock, _, _) = await CrossingAsync();
        clock.Advance(Delay);
        clock.Advance(Delay); // AG0002 を S へ逃がす（区間はまだ取りに来ていない）

        Assert.True(await service.ResetPositionAsync(Agv2, new KnownAgvPosition(new PanelId("P2"), new Heading(90)), None));
        Assert.Equal([P("P2")], service.GetAgv(Agv2).ReservedPanels); // 逃がす経路のぶんの予約も外す
        var reset = (await service.HandleCommandRequestAsync(Agv2, 1, None)).OfType<PositionResetCommand>().Single();
        await service.HandlePositionResetCompletedAsync(Agv2, reset.Number, None);

        Assert.Equal(MoveResult.Started, await service.MoveAgvAsync(Agv2, P("S"), MoveDeadline.None, "charge-2b", None));
        Assert.NotNull(await MotionOf(service, Agv2, reset.Number)); // 障害物のままにせず、実際に区間を渡す
    }

    [Fact]
    public async Task 後始末の中の立て直しで寄り道させたらその回のうちに知らせる()
    {
        var clock = new FakeTimeProvider(Start);
        var events = new RecordingPublisher();
        var service = TrafficFactory.Create(Cross(), events, clock, planning: new TrafficPlanningOptions { WaitCycleDelay = Delay });
        await service.ReadyAgvAsync(Agv1, new Pose("D1", 0));
        await service.ReadyAgvAsync(Agv2, new Pose("ST", 180));
        await service.SetHasTransportAsync(Agv1, true, None);
        await service.SetHasTransportAsync(Agv2, true, None);
        await service.EmergencyStopAsync(Agv1, None); // 番号 2
        clock.Advance(new TrafficPlanningOptions().EmergencyStopReplanDelay); // 長引いたので、AG0001 は障害物
        await service.WhenTimersIdleAsync();
        await service.MoveAgvAsync(Agv1, P("ST"), MoveDeadline.At(Start.AddMinutes(30)), "transport-1", None);
        Assert.Equal(MoveResult.Waiting, await service.MoveAgvAsync(Agv2, P("D1"), MoveDeadline.At(Start.AddMinutes(60)), "transport-2", None));
        await service.ClearAlarmAsync(Agv1, None); // 番号 3
        await service.HandleCommandRequestAsync(Agv1, 1, None);
        events.Clear();

        await service.HandleAlarmClearedAsync(Agv1, 3, None); // 再開したので、後始末で計画を立て直し、寄り道で解く

        Assert.Equal(Agv2, Assert.Single(events.Published.OfType<AgvDetoured>()).Agv);
    }
}
