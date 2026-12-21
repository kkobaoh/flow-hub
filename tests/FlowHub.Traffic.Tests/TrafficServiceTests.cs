using FlowHub.BuildingBlocks;
using FlowHub.Map.Contracts;
using FlowHub.Routing;
using FlowHub.Routing.Contracts;
using FlowHub.Traffic.Application;
using FlowHub.Traffic.Domain;
using FlowHub.Traffic.Contracts;
using Microsoft.Extensions.Time.Testing;

namespace FlowHub.Traffic.Tests;

public class TrafficServiceTests
{
    private static readonly AgvSerialNumber Agv = new("AG0001");
    private static readonly PanelId A = new("A");
    private static readonly PanelId B = new("B");
    private static readonly PanelId T = new("T");
    private static readonly PanelId X = new("X");
    private static readonly AgvMotion Motion = new(500, 250, 90);
    private static readonly DateTimeOffset Now = new(2026, 11, 17, 9, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// A →(0度) B →(0度) T（受け渡しパネル）。X は離れ島。
    /// </summary>
    private static IMapEditor MapStore()
    {
        return TrafficFactory.MapOf(
            [
                new Panel(A, PanelType.Normal, false),
                new Panel(B, PanelType.Normal, false),
                new Panel(T, PanelType.Transfer, true),
                new Panel(X, PanelType.Normal, false),
            ],
            [
                new Connection(A, B, 800, new Heading(0), OneWay: false),
                new Connection(B, T, 800, new Heading(0), OneWay: false),
            ]);
    }

    private static async Task<(TrafficService Service, RecordingPublisher Events, IMapEditor Map)> ReadyAt(Pose pose)
    {
        var map = MapStore();
        var events = new RecordingPublisher();
        var service = TrafficFactory.Create(map, events, new FakeTimeProvider(Now));
        await service.ReadyAgvAsync(Agv, pose);
        events.Clear();
        return (service, events, map);
    }

    // ---- AGV を動かす ----

    [Fact]
    public async Task 頼まれたパネルへの経路を求めて動作コマンドを用意する()
    {
        var (service, _, _) = await ReadyAt(new Pose("A", 0));

        var result = await service.MoveAgvAsync(Agv, T, MoveDeadline.None, "transport-1", CancellationToken.None);

        Assert.Equal(MoveResult.Started, result);
        var command = Assert.IsType<MotionCommand>(Assert.Single(await service.HandleCommandRequestAsync(Agv, 1, CancellationToken.None)));
        Assert.Equal(2, command.Steps.Count);
    }

    [Fact]
    public async Task 着いたら着いたことを流れのIDを付けて知らせる()
    {
        var (service, events, _) = await ReadyAt(new Pose("A", 0));
        await service.MoveAgvAsync(Agv, T, MoveDeadline.None, "transport-1", CancellationToken.None);
        await service.HandleCommandRequestAsync(Agv, 1, CancellationToken.None);

        await service.HandleMoveCompletedAsync(Agv, 2, MoveDirection.Forward, B, CancellationToken.None);
        Assert.Empty(events.Published);
        await service.HandleMoveCompletedAsync(Agv, 2, MoveDirection.Forward, T, CancellationToken.None);

        var arrived = Assert.IsType<AgvArrived>(Assert.Single(events.Published));
        Assert.Equal(Agv, arrived.Agv);
        Assert.Equal(T, arrived.Panel);
        Assert.Equal("transport-1", arrived.Metadata.CorrelationId);
    }

    [Fact]
    public async Task すでにそのパネルにいれば動かさずにすぐ着いたと知らせる()
    {
        var (service, events, _) = await ReadyAt(new Pose("T", 0));

        var result = await service.MoveAgvAsync(Agv, T, MoveDeadline.None, "transport-1", CancellationToken.None);

        Assert.Equal(MoveResult.AlreadyThere, result);
        Assert.IsType<AgvArrived>(Assert.Single(events.Published));
        Assert.Empty(await service.HandleCommandRequestAsync(Agv, 1, CancellationToken.None));
    }

    [Fact]
    public async Task 経路が見つからなければ受け付けない()
    {
        var (service, _, _) = await ReadyAt(new Pose("A", 0));

        var result = await service.MoveAgvAsync(Agv, X, MoveDeadline.None, "transport-1", CancellationToken.None);

        Assert.Equal(MoveResult.NoRoute, result);
        Assert.Empty(await service.HandleCommandRequestAsync(Agv, 1, CancellationToken.None));
    }

    [Fact]
    public async Task 移動コストを求める()
    {
        var (service, _, _) = await ReadyAt(new Pose("A", 0));

        Assert.Equal(1600.0 / 500, Assert.IsType<ReachableEstimate>(service.EstimateMoveCost(Agv, T)).Duration.TotalSeconds, precision: 6);
        Assert.Equal(MoveEstimate.Unreachable, service.EstimateMoveCost(Agv, X));
    }

    // ---- キャリア ----

    [Fact]
    public async Task キャリアを下げるときはマップの設定の高さを入れる()
    {
        var (service, _, map) = await ReadyAt(new Pose("T", 0));
        await map.SetCarrierHeightAsync(T, 120, Now, TestContext.Current.CancellationToken);

        await service.LowerCarrierAsync(Agv, "transport-1", CancellationToken.None);

        Assert.Equal([new LowerCarrierCommand(2, 120)], await service.HandleCommandRequestAsync(Agv, 1, CancellationToken.None));
    }

    [Fact]
    public async Task 高さが設定されていなければ測定させて測定した高さをマップに保存する()
    {
        var (service, _, map) = await ReadyAt(new Pose("T", 0));

        await service.LowerCarrierAsync(Agv, "transport-1", CancellationToken.None);
        Assert.Equal([new LowerCarrierCommand(2, null)], await service.HandleCommandRequestAsync(Agv, 1, CancellationToken.None));

        await service.HandleCarrierHeightMeasuredAsync(Agv, 2, 118, CancellationToken.None);
        Assert.Equal(118, Assert.IsType<CarrierHeightSetting>(map.CarrierHeightOf(T)).HeightMm);
    }

    [Fact]
    public async Task キャリアが下がったと上がったを知らせる()
    {
        var (service, events, _) = await ReadyAt(new Pose("T", 0));
        await service.LowerCarrierAsync(Agv, "transport-1", CancellationToken.None);
        await service.HandleCommandRequestAsync(Agv, 1, CancellationToken.None);

        await service.HandleCarrierLoweredAsync(Agv, 2, CancellationToken.None);
        await service.RaiseCarrierAsync(Agv, "transport-1", CancellationToken.None);
        await service.HandleCommandRequestAsync(Agv, 2, CancellationToken.None);
        await service.HandleCarrierRaisedAsync(Agv, 3, CancellationToken.None);

        Assert.Collection(
            events.Published,
            e => Assert.Equal("transport-1", Assert.IsType<CarrierLowered>(e).Metadata.CorrelationId),
            e => Assert.IsType<CarrierRaised>(e));
    }

    [Fact]
    public async Task 予期しないキャリアの通知ではキャリアが下がったと知らせず無視したことを知らせる()
    {
        var (service, events, _) = await ReadyAt(new Pose("T", 0));

        await service.HandleCarrierLoweredAsync(Agv, 2, CancellationToken.None);

        var ignored = Assert.IsType<AgvReportIgnored>(Assert.Single(events.Published));
        Assert.Equal((AgvReportKind.CarrierLowered, IgnoredReportReason.Unexpected), (ignored.Report, ignored.Reason)); // キャリアを下げる指示を送っていない
    }

    // ---- 止まった・再開した・異常 ----

    [Fact]
    public async Task 緊急停止したら止まったことをアラームクリアが完了したら再開したことを知らせる()
    {
        var (service, events, _) = await ReadyAt(new Pose("A", 0));

        await service.EmergencyStopAsync(Agv, CancellationToken.None);
        await service.ClearAlarmAsync(Agv, CancellationToken.None);
        await service.HandleAlarmClearedAsync(Agv, 3, CancellationToken.None);

        Assert.Collection(
            events.Published,
            e => Assert.Equal(Agv, Assert.IsType<AgvStopped>(e).Agv),
            e => Assert.Equal(Agv, Assert.IsType<AgvResumed>(e).Agv));
    }

    // ---- 通知の連番（docs/agv-protocol.md「通知の連番」。2026-12-16） ----

    [Fact]
    public async Task アラームクリアの完了より古い連番のエラーは捨てて緊急停止にしない()
    {
        var (service, events, _) = await ReadyAt(new Pose("A", 0));
        var link = new AgvLink(service);
        await service.EmergencyStopAsync(Agv, CancellationToken.None);
        await link.ReportAsync(Agv, new AgvErrorReport(AgvReportedError.ServerRequestedStop) { Sequence = AgvReportSequence.Of(5) }, CancellationToken.None);
        await service.ClearAlarmAsync(Agv, CancellationToken.None);
        await link.ReportAsync(Agv, new AgvAlarmClearedReport(3) { Sequence = AgvReportSequence.Of(7) }, CancellationToken.None);
        events.Clear();

        // アラームクリアの前に送られて、遅れて届いたエラー
        await link.ReportAsync(Agv, new AgvErrorReport(AgvReportedError.BumperPressed) { Sequence = AgvReportSequence.Of(6) }, CancellationToken.None);

        Assert.NotEqual(AgvState.EmergencyStopped, service.GetAgv(Agv).State);
        var ignored = Assert.IsType<AgvReportIgnored>(Assert.Single(events.Published));
        Assert.Equal((AgvReportKind.Error, 6L, IgnoredReportReason.Stale), (ignored.Report, ignored.Number, ignored.Reason));
    }

    [Fact]
    public async Task 同じ連番のエラーと古い連番の充電残量は捨てる()
    {
        var (service, events, _) = await ReadyAt(new Pose("A", 0));
        var link = new AgvLink(service);
        await link.ReportAsync(Agv, new AgvBatteryReport(57) { Sequence = AgvReportSequence.Of(10) }, CancellationToken.None);
        await link.ReportAsync(Agv, new AgvBatteryReport(60) { Sequence = AgvReportSequence.Of(9) }, CancellationToken.None); // 古い
        await link.ReportAsync(Agv, new AgvErrorReport(AgvReportedError.CrossMissed) { Sequence = AgvReportSequence.Of(11) }, CancellationToken.None);
        events.Clear();

        await link.ReportAsync(Agv, new AgvErrorReport(AgvReportedError.CrossMissed) { Sequence = AgvReportSequence.Of(11) }, CancellationToken.None); // 送り直し

        Assert.Equal(BatteryLevel.Of(57), service.GetAgv(Agv).Battery);
        var ignored = Assert.IsType<AgvReportIgnored>(Assert.Single(events.Published));
        Assert.Equal((AgvReportKind.Error, IgnoredReportReason.Duplicate), (ignored.Report, ignored.Reason));
    }

    [Fact]
    public async Task 連番が1に戻ったらAGVが数え直したとして受けそこから数える()
    {
        var (service, _, _) = await ReadyAt(new Pose("A", 0));
        var link = new AgvLink(service);
        await link.ReportAsync(Agv, new AgvBatteryReport(57) { Sequence = AgvReportSequence.Of(300) }, CancellationToken.None);

        await link.ReportAsync(Agv, new AgvBatteryReport(90) { Sequence = AgvReportSequence.Of(1) }, CancellationToken.None); // AGV を再起動した
        await link.ReportAsync(Agv, new AgvBatteryReport(91) { Sequence = AgvReportSequence.Of(2) }, CancellationToken.None);

        Assert.Equal(BatteryLevel.Of(91), service.GetAgv(Agv).Battery);
    }

    [Fact]
    public async Task 前回受け取った番号なしでコマンドを取りに来たらAGVが再起動したとして連番を数え直す()
    {
        var (service, _, _) = await ReadyAt(new Pose("A", 0));
        var link = new AgvLink(service);
        await link.ReportAsync(Agv, new AgvBatteryReport(57) { Sequence = AgvReportSequence.Of(300) }, CancellationToken.None);

        await link.TakeCommandsAsync(Agv, -1, CancellationToken.None);
        await link.ReportAsync(Agv, new AgvBatteryReport(90) { Sequence = AgvReportSequence.Of(5) }, CancellationToken.None);

        Assert.Equal(BatteryLevel.Of(90), service.GetAgv(Agv).Battery);
    }

    [Fact]
    public async Task 連番のない通知は今までどおりいつも受ける()
    {
        var (service, _, _) = await ReadyAt(new Pose("A", 0));
        var link = new AgvLink(service);
        await link.ReportAsync(Agv, new AgvBatteryReport(57) { Sequence = AgvReportSequence.Of(10) }, CancellationToken.None);

        await link.ReportAsync(Agv, new AgvBatteryReport(40), CancellationToken.None);

        Assert.Equal(BatteryLevel.Of(40), service.GetAgv(Agv).Battery);
    }

    [Fact]
    public async Task 位置がずれた可能性のあるエラーでは異常になったことを知らせる()
    {
        var (service, events, _) = await ReadyAt(new Pose("A", 0));

        await service.HandleAgvErrorAsync(Agv, AgvErrorKind.CrossMissed, CancellationToken.None);

        Assert.IsType<AgvFaulted>(Assert.Single(events.Published));
    }

    [Fact]
    public async Task 充電残量の通知をそのまま知らせる()
    {
        var (service, events, _) = await ReadyAt(new Pose("A", 0));

        await service.HandleBatteryChangedAsync(Agv, 42, AgvChargingReport.NotReported, CancellationToken.None);

        Assert.Equal(42, Assert.IsType<AgvBatteryChanged>(Assert.Single(events.Published)).Percent);
    }

    // ---- 状態の参照 ----

    [Fact]
    public async Task AGVの状態を参照できる()
    {
        var (service, _, _) = await ReadyAt(new Pose("A", 0));

        var view = service.GetAgv(Agv);

        Assert.Equal(Agv, view.Id);
        Assert.Equal(AgvPosition.At(new PanelId("A"), new Heading(0)), view.Position);
        Assert.Equal(AgvState.Idle, view.State);
        Assert.True(view.CarrierRaised);
        Assert.Equal(0, view.CumulativeDistanceMm);
        Assert.Equal(ControlStatus.Auto, view.Control);
    }

    [Fact]
    public async Task 経路の予約が取れなければ待つ()
    {
        var (service, _, _) = await ReadyAt(new Pose("A", 0));
        var other = new AgvSerialNumber("AG0002");
        service.RegisterAgv(other, Motion);
        await service.ResetPositionAsync(other, new KnownAgvPosition(new PanelId("B"), new Heading(0)), CancellationToken.None); // B を予約している

        var result = await service.MoveAgvAsync(Agv, T, MoveDeadline.None, "transport-1", CancellationToken.None);

        Assert.Equal(MoveResult.Waiting, result);
    }

    [Fact]
    public async Task ほかのAGVが予約しているパネルには位置リセットできない()
    {
        var (service, _, _) = await ReadyAt(new Pose("A", 0));
        var other = new AgvSerialNumber("AG0002");
        service.RegisterAgv(other, Motion);

        Assert.False(await service.ResetPositionAsync(other, new KnownAgvPosition(new PanelId("A"), new Heading(0)), CancellationToken.None));
    }

    [Fact]
    public async Task マップにないパネルには位置リセットできない()
    {
        var (service, _, _) = await ReadyAt(new Pose("A", 0));
        var other = new AgvSerialNumber("AG0002");
        service.RegisterAgv(other, Motion);

        await Assert.ThrowsAsync<ArgumentException>(() => service.ResetPositionAsync(other, new KnownAgvPosition(new PanelId("NOWHERE"), new Heading(0)), CancellationToken.None));
        Assert.Equal(AgvPosition.Unknown, service.GetAgv(other).Position);
    }

    [Fact]
    public async Task 行き止まりのパネルには入ってくる向きでだけ位置リセットできる()
    {
        // T（受け渡しパネル）には、B から 0度で前進して入る。後退でだけ出て回転できないので、ほかの向きでは動けない（AS-5）
        var (service, _, _) = await ReadyAt(new Pose("A", 0));
        var other = new AgvSerialNumber("AG0002");
        service.RegisterAgv(other, Motion);

        var refused = await Assert.ThrowsAsync<ArgumentException>(() => service.ResetPositionAsync(other, new KnownAgvPosition(new PanelId("T"), new Heading(180)), CancellationToken.None));
        Assert.Contains("0度", refused.Message, StringComparison.Ordinal);
        Assert.Equal(AgvPosition.Unknown, service.GetAgv(other).Position);
        Assert.True(await service.ResetPositionAsync(other, new KnownAgvPosition(new PanelId("T"), new Heading(0)), CancellationToken.None));
    }

    [Fact]
    public async Task 切り離しから戻すときも行き止まりのパネルには入ってくる向きでだけ置ける()
    {
        var (service, _, _) = await ReadyAt(new Pose("A", 0));
        var other = new AgvSerialNumber("AG0002");
        await service.ReadyAgvAsync(other, new Pose("B", 0));
        await service.ChangeControlStatusAsync(other, ControlStatus.Locked, PositionReset.None, CancellationToken.None);
        await service.ChangeControlStatusAsync(other, ControlStatus.Detached, PositionReset.None, CancellationToken.None);

        await Assert.ThrowsAsync<ArgumentException>(() =>
            service.ChangeControlStatusAsync(other, ControlStatus.Auto, PositionReset.To(T, new Heading(90)), CancellationToken.None));
        Assert.Equal(ControlStatus.Detached, service.GetAgv(other).Control);
    }

    [Fact]
    public async Task 回転から始まる経路では回転の完了を受けて次の区間を渡し着いたら知らせる()
    {
        // A で 90度を向いている。0度の方向の B へは、まず 0度へ回転してから前進する
        var (service, events, _) = await ReadyAt(new Pose("A", 90));
        await service.MoveAgvAsync(Agv, B, MoveDeadline.None, "transport-1", CancellationToken.None);
        Assert.Equal(
            [new MotionCommand(2, [new RotateCommand(0)])],
            await service.HandleCommandRequestAsync(Agv, 1, CancellationToken.None));

        await service.HandleRotationCompletedAsync(Agv, 2, 0, CancellationToken.None);
        Assert.Empty(events.Published);
        Assert.Equal(
            [new MotionCommand(3, [new ForwardCommand(800, B)])],
            await service.HandleCommandRequestAsync(Agv, 2, CancellationToken.None));

        await service.HandleMoveCompletedAsync(Agv, 3, MoveDirection.Forward, B, CancellationToken.None);
        Assert.IsType<AgvArrived>(Assert.Single(events.Published));
    }

    [Fact]
    public async Task 再起動したAGVからの位置の取得には最後に把握していた位置を返す()
    {
        var (service, _, _) = await ReadyAt(new Pose("A", 0));

        Assert.Equal(new Pose("A", 0), await service.HandlePositionRequestAsync(Agv, CancellationToken.None));
    }

    [Fact]
    public async Task 受信の完了の通知はログに残すだけ()
    {
        var (service, events, _) = await ReadyAt(new Pose("A", 0));

        var outcome = await service.HandleMotionReceivedAsync(Agv, 1, CancellationToken.None);

        Assert.Equal(NotificationOutcome.Logged, outcome);
        Assert.Empty(events.Published);
    }

    [Fact]
    public void 位置がわからないAGVの移動コストは求められない()
    {
        using var service = TrafficFactory.Create(MapStore(), new RecordingPublisher(), new FakeTimeProvider(Now));
        service.RegisterAgv(Agv, Motion);

        Assert.Equal(MoveEstimate.Unreachable, service.EstimateMoveCost(Agv, T));
    }

    [Fact]
    public async Task ほかのAGVがそのパネルを予約しているかを問い合わせられる()
    {
        var (service, _, _) = await ReadyAt(new Pose("A", 0));
        var other = new AgvSerialNumber("AG0002");
        service.RegisterAgv(other, Motion);
        await service.ResetPositionAsync(other, new KnownAgvPosition(new PanelId("T"), new Heading(0)), CancellationToken.None);

        Assert.True(service.IsReservedByOther(T, Agv));
        Assert.False(service.IsReservedByOther(T, other)); // 自分の予約
        Assert.False(service.IsReservedByOther(B, Agv)); // 誰も予約していない
    }

    [Fact]
    public async Task 位置リセットが完了したら知らせる()
    {
        var map = MapStore();
        var events = new RecordingPublisher();
        using var service = TrafficFactory.Create(map, events, new FakeTimeProvider(Now));
        service.RegisterAgv(Agv, Motion);
        await service.ResetPositionAsync(Agv, new KnownAgvPosition(new PanelId("A"), new Heading(0)), CancellationToken.None);
        await service.HandleCommandRequestAsync(Agv, -1, CancellationToken.None);

        await service.HandlePositionResetCompletedAsync(Agv, 1, CancellationToken.None);

        Assert.Equal(Agv, Assert.IsType<AgvPositionResetCompleted>(Assert.Single(events.Published)).Agv);
    }

    [Fact]
    public void 配車からはインターフェースを通して使える()
    {
        using var service = TrafficFactory.Create(MapStore(), new RecordingPublisher(), new FakeTimeProvider(Now));

        Assert.IsAssignableFrom<ITrafficService>(service);
    }

    [Fact]
    public void 同じAGVは二重に登録できない()
    {
        using var service = TrafficFactory.Create(MapStore(), new RecordingPublisher(), new FakeTimeProvider(Now));
        service.RegisterAgv(Agv, Motion);

        Assert.Throws<InvalidOperationException>(() => service.RegisterAgv(Agv, Motion));
    }

    [Fact]
    public void 登録していないAGVは扱えない()
    {
        var service = TrafficFactory.Create(MapStore(), new RecordingPublisher(), new FakeTimeProvider(Now));

        Assert.Throws<InvalidOperationException>(() => service.GetAgv(Agv));
    }
}
