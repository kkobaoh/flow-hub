using FlowHub.BuildingBlocks;
using FlowHub.Map.Contracts;
using FlowHub.Routing;
using FlowHub.Routing.Contracts;
using FlowHub.Traffic.Application;
using FlowHub.Traffic.Domain;
using FlowHub.Traffic.Contracts;

namespace FlowHub.Traffic.Tests;

/// <summary>
/// AGV の通知を無視したとき（意味のわからない通知、予期しない通知、重複、古い通知、異常のときの食い違い）に、
/// そのことをイベントで知らせるテスト。ログと画面の警告は、組み立て（FlowHub.Api）の購読者が受け持つ。
/// </summary>
/// <remarks>一直線：A →(0度) B →(0度) C。AGV は A で 0度を向いていて、C へ向かう。</remarks>
public class AgvReportIgnoredTests
{
    private static readonly AgvSerialNumber Agv = new("AG0001");
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly string[] Panels = ["A", "B", "C"];

    private static PanelId P(string id) => new(id);

    private static async Task<(TrafficService Service, RecordingPublisher Events)> StandingAtAAsync()
    {
        var store = TrafficFactory.MapOf(
            Panels.Select(id => new Panel(P(id), PanelType.Normal, false)),
            [
                new Connection(P("A"), P("B"), 800, new Heading(0), OneWay: false),
                new Connection(P("B"), P("C"), 800, new Heading(0), OneWay: false),
            ]);
        var events = new RecordingPublisher();
        var service = TrafficFactory.Create(store, events, TrafficFactory.Clock());
        await service.ReadyAgvAsync(Agv, new Pose("A", 0));
        return (service, events);
    }

    private static async Task<(TrafficService Service, RecordingPublisher Events, MotionCommand Motion)> MovingToCAsync()
    {
        var (service, events) = await StandingAtAAsync();
        await service.MoveAgvAsync(Agv, P("C"), MoveDeadline.None, "transport-1", None);
        var motion = (await service.HandleCommandRequestAsync(Agv, 1, None)).OfType<MotionCommand>().Single();
        events.Clear();
        return (service, events, motion);
    }

    private static AgvReportIgnored Ignored(RecordingPublisher events) =>
        Assert.Single(events.Published.OfType<AgvReportIgnored>());

    [Fact]
    public async Task 送っていない番号の完了の通知は意味のわからない通知として知らせる()
    {
        var (service, events, _) = await MovingToCAsync();

        await service.HandleMoveCompletedAsync(Agv, 99, MoveDirection.Forward, P("B"), None);

        Assert.Equal(new AgvReportIgnored(Ignored(events).Metadata, Agv, AgvReportKind.Moved, 99, IgnoredReportReason.Meaningless), Ignored(events));
    }

    [Fact]
    public async Task 送っていないアラームクリアの完了の通知は予期しない通知として知らせる()
    {
        var (service, events, _) = await MovingToCAsync();

        await service.HandleAlarmClearedAsync(Agv, 1, None);

        var ignored = Ignored(events);
        Assert.Equal((AgvReportKind.AlarmCleared, 1L, IgnoredReportReason.Unexpected), (ignored.Report, ignored.Number, ignored.Reason));
    }

    [Fact]
    public async Task 同じ完了の通知が2回届いたら2回目を重複として知らせる()
    {
        var (service, events, motion) = await MovingToCAsync();
        await service.HandleMoveCompletedAsync(Agv, motion.Number, MoveDirection.Forward, P("B"), None);

        await service.HandleMoveCompletedAsync(Agv, motion.Number, MoveDirection.Forward, P("B"), None);

        var ignored = Ignored(events);
        Assert.Equal((AgvReportKind.Moved, motion.Number, IgnoredReportReason.Duplicate), (ignored.Report, ignored.Number, ignored.Reason));
    }

    [Fact]
    public async Task 異常のときに中身の合わない通知は異常のときの食い違いとして知らせる()
    {
        var (service, events, motion) = await MovingToCAsync();
        await service.HandleMoveCompletedAsync(Agv, motion.Number, MoveDirection.Backward, P("B"), None); // 食い違い → 異常
        await service.HandleCommandRequestAsync(Agv, motion.Number, None);

        await service.HandleMoveCompletedAsync(Agv, motion.Number, MoveDirection.Backward, P("C"), None);

        var ignored = Ignored(events);
        Assert.Equal((AgvReportKind.Moved, IgnoredReportReason.InError), (ignored.Report, ignored.Reason));
        Assert.Single(events.Published.OfType<AgvFaulted>());
    }

    [Fact]
    public async Task 受け付けた通知は無視したと知らせない()
    {
        var (service, events, motion) = await MovingToCAsync();

        await service.HandleMoveCompletedAsync(Agv, motion.Number, MoveDirection.Forward, P("B"), None);

        Assert.Empty(events.Published.OfType<AgvReportIgnored>());
    }

    // ---- 切り離し中の AGV（マップの上にいない。2026-12-21） ----

    private static async Task<(TrafficService Service, RecordingPublisher Events)> DetachedAsync()
    {
        var (service, events) = await StandingAtAAsync();
        await service.ChangeControlStatusAsync(Agv, ControlStatus.Locked, PositionReset.None, None);
        await service.ChangeControlStatusAsync(Agv, ControlStatus.Detached, PositionReset.None, None);
        events.Clear();
        return (service, events);
    }

    [Fact]
    public async Task 切り離し中のAGVからのエラーは状態を変えず無視したと知らせる()
    {
        var (service, events) = await DetachedAsync();
        var before = service.GetAgv(Agv);

        await service.HandleAgvErrorAsync(Agv, AgvReportedError.CrossMissed, AgvReportSequence.Of(7), None);

        var ignored = Ignored(events);
        Assert.Equal((AgvReportKind.Error, 7L, IgnoredReportReason.Detached), (ignored.Report, ignored.Number, ignored.Reason));
        Assert.Equal(before.State, service.GetAgv(Agv).State);
        Assert.Empty(events.Published.OfType<AgvFaulted>());
    }

    [Fact]
    public async Task 切り離し中のAGVからの連番のないエラーは番号0で知らせる()
    {
        var (service, events) = await DetachedAsync();

        await service.HandleAgvErrorAsync(Agv, AgvReportedError.CrossMissed, None);

        var ignored = Ignored(events);
        Assert.Equal((AgvReportKind.Error, 0L, IgnoredReportReason.Detached), (ignored.Report, ignored.Number, ignored.Reason));
        Assert.Empty(events.Published.OfType<AgvFaulted>());
    }

    [Fact]
    public async Task 切り離し中のAGVからの充電残量は残量だけ覚える()
    {
        var (service, events) = await DetachedAsync();
        var before = service.GetAgv(Agv);

        await service.HandleBatteryChangedAsync(Agv, 42, AgvChargingReport.NotReported, AgvReportSequence.Of(3), None);

        Assert.Equal(BatteryLevel.Of(42), service.GetAgv(Agv).Battery);
        Assert.Equal(before.State, service.GetAgv(Agv).State);
        Assert.Empty(events.Published.OfType<AgvReportIgnored>());
    }

    [Fact]
    public async Task 切り離しから戻す位置リセットを待っている途中のエラーは今までどおり異常にする()
    {
        var (service, events) = await DetachedAsync();
        await service.ChangeControlStatusAsync(Agv, ControlStatus.Auto, PositionReset.To(P("B"), new Heading(0)), None);

        await service.HandleAgvErrorAsync(Agv, AgvReportedError.CrossMissed, None);

        Assert.Empty(events.Published.OfType<AgvReportIgnored>());
        Assert.Single(events.Published.OfType<AgvFaulted>());
    }
}
