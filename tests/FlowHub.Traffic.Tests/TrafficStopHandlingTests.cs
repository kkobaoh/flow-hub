using FlowHub.BuildingBlocks;
using FlowHub.Map.Contracts;
using FlowHub.Routing;
using FlowHub.Routing.Contracts;
using FlowHub.Traffic.Application;
using FlowHub.Traffic.Domain;
using FlowHub.Traffic.Contracts;
using Microsoft.Extensions.Time.Testing;

namespace FlowHub.Traffic.Tests;

/// <summary>
/// 止まった AGV を障害物にして計画を立て直すこと（異常はすぐ、緊急停止中は1分）と、邪魔な AGV をどかすことのテスト。
/// </summary>
public class TrafficStopHandlingTests
{
    private static readonly AgvSerialNumber Agv1 = new("AG0001");
    private static readonly AgvSerialNumber Agv2 = new("AG0002");
    private static readonly DateTimeOffset Start = new(2026, 11, 19, 9, 0, 0, TimeSpan.Zero);
    private static readonly CancellationToken None = CancellationToken.None;

    /// <summary>
    /// AG0002（E）は緊急停止中で、先に W への頼みを受けている（必要時刻が早い）。AG0001（N）は S へ向かうが、十字路は AG0002 の番なので待っている。
    /// </summary>
    /// <param name="planning">交通整理の設定。省略したら既定値。</param>
    private static async Task<(TrafficService Service, FakeTimeProvider Clock)> Agv1WaitingBehindStoppedAgv2Async(TrafficPlanningOptions? planning = null)
    {
        var clock = new FakeTimeProvider(Start);
        var service = TrafficFactory.Create(TrafficFactory.Crossroads(), new IgnoringPublisher(), clock, planning: planning);
        await service.ReadyAgvAsync(Agv1, new Pose("N", 180));
        await service.ReadyAgvAsync(Agv2, new Pose("E", 270));
        await service.EmergencyStopAsync(Agv2, None); // 番号 2
        await service.MoveAgvAsync(Agv2, new PanelId("W"), MoveDeadline.At(Start), "transport-2", None);
        await service.MoveAgvAsync(Agv1, new PanelId("S"), MoveDeadline.At(Start.AddMinutes(10)), "transport-1", None);
        return (service, clock);
    }

    private static async Task<MotionCommand?> MotionOf(TrafficService service, AgvSerialNumber agv, long lastReceived = 1) =>
        (await service.HandleCommandRequestAsync(agv, lastReceived, None)).OfType<MotionCommand>().SingleOrDefault();

    [Fact]
    public async Task 異常になったAGVはすぐに障害物にして計画を立て直す()
    {
        var (service, _) = await Agv1WaitingBehindStoppedAgv2Async();
        var beforeFault = await MotionOf(service, Agv1);

        await service.HandleAgvErrorAsync(Agv2, AgvReportedError.CrossMissed, None);

        Assert.Null(beforeFault);
        Assert.NotNull(await MotionOf(service, Agv1));
    }

    [Fact]
    public async Task 異常で障害物にしたAGVは行き先を捨て位置リセットのあとも動かない()
    {
        var (service, _) = await Agv1WaitingBehindStoppedAgv2Async();
        await service.HandleAgvErrorAsync(Agv2, AgvReportedError.CrossMissed, None);

        await service.ResetPositionAsync(Agv2, new KnownAgvPosition(new PanelId("E"), new Heading(270)), None); // 番号 3
        await service.HandleCommandRequestAsync(Agv2, 2, None);
        await service.HandlePositionResetCompletedAsync(Agv2, 3, None);

        Assert.Null(await MotionOf(service, Agv2, lastReceived: 3));
    }

    [Fact]
    public async Task 緊急停止中のAGVは1分たつまで障害物にせずたったら障害物にして計画を立て直す()
    {
        var (service, clock) = await Agv1WaitingBehindStoppedAgv2Async();

        clock.Advance(TimeSpan.FromSeconds(59));
        var before = await MotionOf(service, Agv1);
        clock.Advance(TimeSpan.FromSeconds(1));
        var after = await MotionOf(service, Agv1);

        Assert.Null(before);
        Assert.NotNull(after);
    }

    [Fact]
    public async Task 緊急停止が長引いて計画を立て直したら新しいコマンドができたAGVのコマンドを待っている要求を起こす()
    {
        var (service, clock) = await Agv1WaitingBehindStoppedAgv2Async();
        await MotionOf(service, Agv1); // 渡すコマンドはまだない
        var changed = service.NextChangeAsync(Agv1);

        clock.Advance(TimeSpan.FromMinutes(1));

        await changed.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.NotNull(await MotionOf(service, Agv1));
    }

    [Fact]
    public async Task 緊急停止が長引いて計画を立て直したらロックを外してから組み立ての後始末を呼ぶ()
    {
        var (service, clock) = await Agv1WaitingBehindStoppedAgv2Async();
        var called = new TaskCompletionSource();
        service.AttachAfterBackgroundWork(async cancellationToken =>
        {
            try
            {
                // ロックを持ったまま呼ばれていたら、ここで取れずに時間切れになる
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await service.HandlePositionRequestAsync(Agv1, timeout.Token);
                called.SetResult();
            }
            catch (OperationCanceledException exception)
            {
                called.SetException(exception);
            }
        });

        clock.Advance(TimeSpan.FromMinutes(1));

        await called.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task 緊急停止が長引く前に再開したら組み立ての後始末を呼ばない()
    {
        // 1分たつと、通信が切れているおそれ（既定 60秒）の後始末も呼ぶので、この確かめでは見張りの時間を延ばす（RX-8 で変えた準備）
        var (service, clock) = await Agv1WaitingBehindStoppedAgv2Async(new TrafficPlanningOptions { ContactLossAfter = TimeSpan.FromMinutes(5) });
        var calls = 0;
        service.AttachAfterBackgroundWork(_ =>
        {
            calls++;
            return Task.CompletedTask;
        });
        await service.ClearAlarmAsync(Agv2, None); // 番号 3
        await service.HandleCommandRequestAsync(Agv2, 2, None);
        await service.HandleAlarmClearedAsync(Agv2, 3, None);

        clock.Advance(TimeSpan.FromMinutes(1));

        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task ほかのAGVの通知で新しいコマンドができたらそのAGVのコマンドを待っている要求を起こす()
    {
        var (service, clock) = await Agv1WaitingBehindStoppedAgv2Async();
        clock.Advance(TimeSpan.FromMinutes(1));
        await MotionOf(service, Agv1); // AG0001 が先に十字路を通る（番号 2）
        await service.ClearAlarmAsync(Agv2, None); // 番号 3
        await service.HandleCommandRequestAsync(Agv2, 2, None);
        await service.HandleAlarmClearedAsync(Agv2, 3, None);
        Assert.Null(await MotionOf(service, Agv2, lastReceived: 3)); // AG0001 が通り過ぎるのを待っている
        var changed = service.NextChangeAsync(Agv2);

        // AG0001 の通知で十字路が空き、AG0002 に区間を渡す
        await service.HandleMoveCompletedAsync(Agv1, 2, MoveDirection.Forward, new PanelId("M"), None);
        await service.HandleMoveCompletedAsync(Agv1, 2, MoveDirection.Forward, new PanelId("S"), None);

        await changed.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.NotNull(await MotionOf(service, Agv2, lastReceived: 3));
    }

    [Fact]
    public async Task 緊急停止中で障害物にしたAGVはアラームクリアのあとに行き先への計画を立て直す()
    {
        var (service, clock) = await Agv1WaitingBehindStoppedAgv2Async();
        clock.Advance(TimeSpan.FromMinutes(1));
        await MotionOf(service, Agv1); // AG0001 が先に十字路を通る（番号 2）

        await service.ClearAlarmAsync(Agv2, None); // 番号 3
        await service.HandleCommandRequestAsync(Agv2, 2, None);
        await service.HandleAlarmClearedAsync(Agv2, 3, None);
        var whileAgv1Passing = await MotionOf(service, Agv2, lastReceived: 3);
        await service.HandleMoveCompletedAsync(Agv1, 2, MoveDirection.Forward, new PanelId("M"), None);
        await service.HandleMoveCompletedAsync(Agv1, 2, MoveDirection.Forward, new PanelId("S"), None);
        var afterAgv1Passed = await MotionOf(service, Agv2, lastReceived: 3);

        Assert.Null(whileAgv1Passing);
        Assert.NotNull(afterAgv1Passed);
        Assert.Equal(new PanelId("W"), ((ForwardCommand)afterAgv1Passed!.Steps[^1]).To);
    }

    [Fact]
    public async Task 通り道を塞いでいる行き先のない動かせるAGVは待機パネルへどかしてから通す()
    {
        // N →(180度) M →(180度) S の通路の M に、行き先のない AG0002 がいる。M の東（90度）に待機パネル P
        var service = TrafficFactory.Create(TrafficFactory.CorridorWithStandby(), new IgnoringPublisher(), new FakeTimeProvider(Start));
        await service.ReadyAgvAsync(Agv1, new Pose("N", 180));
        await service.ReadyAgvAsync(Agv2, new Pose("M", 90));

        var result = await service.MoveAgvAsync(Agv1, new PanelId("S"), MoveDeadline.At(Start), "transport-1", None);
        var evacuation = await MotionOf(service, Agv2);
        var beforeEvacuated = await MotionOf(service, Agv1);
        await service.HandleMoveCompletedAsync(Agv2, 2, MoveDirection.Forward, new PanelId("P"), None);
        var afterEvacuated = await MotionOf(service, Agv1);

        Assert.Equal(MoveResult.Started, result);
        Assert.Equal<TravelCommand>([new ForwardCommand(800, new PanelId("P"))], evacuation!.Steps);
        Assert.Null(beforeEvacuated);
        Assert.NotNull(afterEvacuated);
    }

    [Fact]
    public async Task どかす動きを止めている間は塞いでいるAGVを動かさず戻したらどかす()
    {
        // N →(180度) M →(180度) S の通路の M に、行き先のない AG0002 がいる。M の東（90度）に待機パネル P
        var service = TrafficFactory.Create(TrafficFactory.CorridorWithStandby(), new IgnoringPublisher(), new FakeTimeProvider(Start));
        await service.ReadyAgvAsync(Agv1, new Pose("N", 180));
        await service.ReadyAgvAsync(Agv2, new Pose("M", 90));
        await service.SetEvacuationEnabledAsync(false, None);

        var result = await service.MoveAgvAsync(Agv1, new PanelId("S"), MoveDeadline.At(Start), "transport-1", None);
        var whileDisabled = await MotionOf(service, Agv2);
        await service.SetEvacuationEnabledAsync(true, None);
        var afterEnabled = await MotionOf(service, Agv2);

        Assert.Equal(MoveResult.Waiting, result);
        Assert.Null(whileDisabled);
        Assert.Equal<TravelCommand>([new ForwardCommand(800, new PanelId("P"))], afterEnabled!.Steps);
    }

    [Fact]
    public async Task 搬送のあるAGVは塞いでいてもどかさず搬送がなくなったらどかす()
    {
        // N →(180度) M →(180度) S の通路の M に、行き先に着いたばかりの（搬送のある）AG0002 がいる。M の東（90度）に待機パネル P
        var service = TrafficFactory.Create(TrafficFactory.CorridorWithStandby(), new IgnoringPublisher(), new FakeTimeProvider(Start));
        await service.ReadyAgvAsync(Agv1, new Pose("N", 180));
        await service.ReadyAgvAsync(Agv2, new Pose("M", 90));
        await service.SetHasTransportAsync(Agv2, true, None);

        var result = await service.MoveAgvAsync(Agv1, new PanelId("S"), MoveDeadline.At(Start), "transport-1", None);
        var whileInTransport = await MotionOf(service, Agv2);
        await service.SetHasTransportAsync(Agv2, false, None);
        var afterFinished = await MotionOf(service, Agv2);

        Assert.Equal(MoveResult.Waiting, result);
        Assert.Null(whileInTransport);
        Assert.Equal<TravelCommand>([new ForwardCommand(800, new PanelId("P"))], afterFinished!.Steps);
    }
}
