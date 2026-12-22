using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Dispatching.Application;
using FlowHub.Dispatching.Contracts;
using FlowHub.Map;
using FlowHub.Map.Contracts;
using FlowHub.Traffic.Contracts;
using Microsoft.Extensions.Time.Testing;

namespace FlowHub.Dispatching.Tests;

/// <summary>
/// 寄せておく頼み（docs/domain/host-link.md「コネクテッドの中身」の「先回り」）のテスト：空の AGV を1台、受け渡しパネルの手前のパネルへ寄せる。
/// </summary>
/// <remarks>
/// 通常パネル A1 と A2 がつながり、A1 に受け渡しパネル S と充電ピンのある待機パネル CP、A2 に受け渡しパネル D がつながる。
/// AG0001 は S、AG0002 は CP にいる。D の手前のパネルは A2。
/// </remarks>
public class DispatchingApproachTests
{
    private const string Requester = "hostlink-works";
    private static readonly AgvSerialNumber Agv1 = new("AG0001");
    private static readonly AgvSerialNumber Agv2 = new("AG0002");
    private static readonly CarrierTypeId CarrierX = new("X");
    private static readonly CarrierTypeId CarrierY = new("Y");
    private static readonly PanelId A1 = new("A1");
    private static readonly PanelId A2 = new("A2");
    private static readonly PanelId S = new("S");
    private static readonly PanelId D = new("D");
    private static readonly PanelId CP = new("CP");
    private static readonly DateTimeOffset Now = new(2026, 12, 14, 9, 0, 0, TimeSpan.Zero);
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly ApproachOrder NearD = new(Requester, D, CarrierX);

    private static IMapEditor Map() =>
        TestSetup.PublishedMap(
            [
                new Panel(A1, PanelType.Normal, false),
                new Panel(A2, PanelType.Normal, false),
                new Panel(S, PanelType.Transfer, false),
                new Panel(D, PanelType.Transfer, false),
                new Panel(CP, PanelType.Standby, true),
            ],
            [
                new Connection(A1, A2, 800, new Heading(90), false),
                new Connection(A1, S, 800, new Heading(0), false),
                new Connection(A2, D, 800, new Heading(0), false),
                new Connection(A1, CP, 800, new Heading(270), false),
            ]);

    /// <summary>AG0001 は S、AG0002 は CP にいて、どちらも充電残量 100%。A2 までは、AG0001 が 10 秒、AG0002 が 20 秒。</summary>
    private static async Task<(DispatchingService Service, FakeTraffic Traffic, RecordingPublisher Events)> SetupAsync()
    {
        var traffic = new FakeTraffic();
        traffic.Set(Agv1, S);
        traffic.Set(Agv2, CP);
        traffic.Costs[(Agv1, A2)] = TimeSpan.FromSeconds(10);
        traffic.Costs[(Agv2, A2)] = TimeSpan.FromSeconds(20);
        var events = new RecordingPublisher();
        var service = new DispatchingService(traffic, Map(), events, new FakeTimeProvider(Now));
        service.RegisterAgv(Agv1, CarrierX, goChargeBelowPercent: 20, resumeAtPercent: 80);
        service.RegisterAgv(Agv2, CarrierX, goChargeBelowPercent: 20, resumeAtPercent: 80);
        await TestSetup.ReportFullBatteryAsync(service, Agv1, Now);
        await TestSetup.ReportFullBatteryAsync(service, Agv2, Now);
        return (service, traffic, events);
    }

    private static EventMetadata Meta() => TestSetup.Meta(Now);

    private static TransportOrder OrderFromD() => new(
        Requester: "ToolPlanning",
        CargoRefs: ["C-1"],
        SourcePanel: D,
        SourceEndpoint: "device-1",
        DestinationPanel: S,
        DestinationEndpoint: "station-1",
        Carrier: CarrierX,
        Priority: TransportPriority.Unranked,
        NeededBy: Now.AddMinutes(10));

    private static async Task<ApproachStarted> StartedAsync(DispatchingService service) =>
        Assert.IsType<ApproachStarted>(await service.RequestApproachAsync(NearD, None));

    [Fact]
    public async Task 受け渡しパネルの手前のパネルへ一番近い空のAGVを1台寄せる()
    {
        var (service, traffic, events) = await SetupAsync();

        var started = await StartedAsync(service);

        Assert.Equal(Agv1, started.Agv);
        Assert.Equal(A2, started.Spot); // 受け渡しパネル D は、ふさがない
        Assert.Contains("AG0001", started.Detail, StringComparison.Ordinal);
        Assert.Equal([(Agv1, A2, $"approach:{started.Approach}")], traffic.Moves);
        Assert.Equal([null], traffic.NeededBys); // 搬送のない移動
        Assert.Empty(traffic.TransportHolds); // 搬送のある AGV にはしない（邪魔になったら、交通整理がどかせる）
        Assert.Empty(events.Of<ApproachEnded>());
    }

    [Fact]
    public async Task 見積もりはいま頼めば寄せるAGVの移動コストで何も動かさない()
    {
        var (service, traffic, _) = await SetupAsync();

        var estimate = await service.EstimateApproachAsync(NearD, None);

        Assert.Equal(new ApproachTravelTime(TimeSpan.FromSeconds(10)), estimate);
        Assert.Empty(traffic.Moves);
    }

    [Fact]
    public async Task 同じ要求元の同じパネルへの頼みが続いていれば2台めは寄せない()
    {
        var (service, traffic, _) = await SetupAsync();
        var first = await StartedAsync(service);

        var second = await StartedAsync(service);

        Assert.Equal(first.Approach, second.Approach);
        Assert.Equal(Agv1, second.Agv);
        Assert.Single(traffic.Moves);
    }

    [Fact]
    public async Task キャリアの種類が合うAGVがいなければ寄せない()
    {
        var (service, traffic, _) = await SetupAsync();

        var result = await service.RequestApproachAsync(new ApproachOrder(Requester, D, CarrierY), None);

        Assert.Equal(ApproachRefusal.NoFreeAgv, Assert.IsType<ApproachNotStarted>(result).Reason);
        Assert.Equal(new ApproachUnavailable(ApproachRefusal.NoFreeAgv), await service.EstimateApproachAsync(new ApproachOrder(Requester, D, CarrierY), None));
        Assert.Empty(traffic.Moves);
    }

    [Fact]
    public async Task 搬送のあるAGVと充電が要るAGVは寄せない()
    {
        var (service, traffic, _) = await SetupAsync();
        await service.RequestTransportAsync(OrderFromD(), None); // 近い AG0001 に割り当たる
        await service.OnAgvBatteryChangedAsync(new AgvBatteryChanged(Meta(), Agv2, 10), None); // AG0002 は、充電ピンの上で充電
        traffic.Moves.Clear();

        var result = await service.RequestApproachAsync(NearD, None);

        Assert.Equal(ApproachRefusal.NoFreeAgv, Assert.IsType<ApproachNotStarted>(result).Reason);
        Assert.Empty(traffic.Moves);
    }

    [Fact]
    public async Task 運転が停止のあいだは寄せない()
    {
        var (service, traffic, _) = await SetupAsync();
        await service.StopAsync(None);
        traffic.Moves.Clear();

        var result = await service.RequestApproachAsync(NearD, None);

        Assert.Equal(ApproachRefusal.OperationStopped, Assert.IsType<ApproachNotStarted>(result).Reason);
        Assert.Equal(new ApproachUnavailable(ApproachRefusal.OperationStopped), await service.EstimateApproachAsync(NearD, None));
        Assert.Empty(traffic.Moves);
    }

    [Fact]
    public async Task 受け渡しパネルでないパネルの近くへは寄せない()
    {
        var (service, traffic, _) = await SetupAsync();

        var result = await service.RequestApproachAsync(new ApproachOrder(Requester, A1, CarrierX), None);

        Assert.Equal(ApproachRefusal.NoSpot, Assert.IsType<ApproachNotStarted>(result).Reason);
        Assert.Empty(traffic.Moves);
    }

    [Fact]
    public async Task 交通整理が経路がないと断ったら寄せない()
    {
        var (service, traffic, _) = await SetupAsync();
        traffic.NoRouteTo.Add((Agv1, A2));

        var result = await service.RequestApproachAsync(NearD, None);

        Assert.Equal(ApproachRefusal.NoFreeAgv, Assert.IsType<ApproachNotStarted>(result).Reason);
        Assert.Equal(ApproachCancelResult.AlreadyEnded, await service.CancelApproachAsync(new ApproachId(1), None)); // 寄せは残っていない
    }

    [Fact]
    public async Task 交通整理が計画に入らないAGVだと断ったら寄せずわけを返して知らせる()
    {
        var (service, traffic, events) = await SetupAsync();
        traffic.NextMoveResult = MoveResult.NotSystemControlled;

        var result = await service.RequestApproachAsync(NearD, None);

        var notStarted = Assert.IsType<ApproachNotStarted>(result);
        Assert.Equal(ApproachRefusal.NoFreeAgv, notStarted.Reason);
        Assert.Contains("システムの判断では動かせない", notStarted.Detail, StringComparison.Ordinal);
        Assert.Single(events.Of<AgvMoveRefused>());
        Assert.Equal(ApproachCancelResult.AlreadyEnded, await service.CancelApproachAsync(new ApproachId(1), None));
    }

    [Fact]
    public async Task 寄せている途中のAGVにも搬送を割り当てて寄せは終わる()
    {
        var (service, traffic, events) = await SetupAsync();
        var started = await StartedAsync(service);
        traffic.Set(Agv1, A1, stopsAt: A2); // 走っている

        var transport = await service.RequestTransportAsync(OrderFromD(), None);

        Assert.Equal(Agv1, events.Of<TransportAssigned>().Single(a => a.Transport == transport).Agv);
        Assert.Equal(new ApproachEnded(events.Of<ApproachEnded>().Single().Metadata, started.Approach, Requester, Agv1, ApproachEndReason.TakenByTransport), events.Of<ApproachEnded>().Single());
        Assert.Equal((Agv1, D, $"transport:{transport}"), traffic.Moves[^1]); // 行き先を、搬送元へ変える
        Assert.Empty(traffic.Stops);
    }

    [Fact]
    public async Task 寄せ終えたAGVに搬送を割り当てたら寄せは終わる()
    {
        var (service, traffic, events) = await SetupAsync();
        var started = await StartedAsync(service);
        traffic.Set(Agv1, A2);
        await service.OnAgvArrivedAsync(new AgvArrived(Meta(), Agv1, A2), None);
        Assert.Empty(events.Of<ApproachEnded>()); // 着いても、寄せは続く

        await service.RequestTransportAsync(OrderFromD(), None);

        Assert.Equal((started.Approach, ApproachEndReason.TakenByTransport), events.Of<ApproachEnded>().Select(e => (e.Approach, e.Reason)).Single());
    }

    [Fact]
    public async Task 取りやめたら途中のAGVは止め寄せ終えたAGVは動かさない()
    {
        var (service, traffic, events) = await SetupAsync();
        var moving = await StartedAsync(service);
        traffic.Set(Agv1, A1, stopsAt: A2);

        Assert.Equal(ApproachCancelResult.Canceled, await service.CancelApproachAsync(moving.Approach, None));
        Assert.Equal([Agv1], traffic.Stops);
        Assert.Equal(ApproachCancelResult.AlreadyEnded, await service.CancelApproachAsync(moving.Approach, None));

        traffic.Set(Agv1, S);
        var arrived = await StartedAsync(service);
        traffic.Set(Agv1, A2);
        await service.OnAgvArrivedAsync(new AgvArrived(Meta(), Agv1, A2), None);
        Assert.Equal(ApproachCancelResult.Canceled, await service.CancelApproachAsync(arrived.Approach, None));

        Assert.Equal([Agv1], traffic.Stops); // 寄せ終えた AGV は、止めない（もう止まっている）
        Assert.Empty(events.Of<ApproachEnded>()); // 頼んだ側の取りやめは、知らせない
    }

    [Fact]
    public async Task 寄せているAGVに充電が要るようになったら寄せをやめて充電へ向かわせる()
    {
        var (service, traffic, events) = await SetupAsync();
        var started = await StartedAsync(service);
        traffic.Set(Agv1, A1, stopsAt: A2);
        await service.OnAgvBatteryChangedAsync(new AgvBatteryChanged(Meta(), Agv2, 100), None);
        traffic.ReservedByOthers.Add(CP); // AG0002 がいる

        await service.OnAgvBatteryChangedAsync(new AgvBatteryChanged(Meta(), Agv1, 10), None);

        Assert.Equal((started.Approach, ApproachEndReason.Charging), events.Of<ApproachEnded>().Select(e => (e.Approach, e.Reason)).Single());
        Assert.Equal([Agv1], traffic.Stops); // 行ける充電ポートがなくても、寄せる先へは走り続けない
    }

    [Fact]
    public async Task 寄せているAGVが異常になったら寄せは終わる()
    {
        var (service, _, events) = await SetupAsync();
        var started = await StartedAsync(service);

        await service.OnAgvFaultedAsync(new AgvFaulted(Meta(), Agv1), None);

        Assert.Equal((started.Approach, ApproachEndReason.AgvUnavailable), events.Of<ApproachEnded>().Select(e => (e.Approach, e.Reason)).Single());
    }

    [Fact]
    public async Task 緊急停止では寄せは終わらずアラームクリアのあとに続きを走る()
    {
        var (service, traffic, events) = await SetupAsync();
        var started = await StartedAsync(service);

        await service.OnAgvStoppedAsync(new AgvStopped(Meta(), Agv1), None);
        await service.OnAgvResumedAsync(new AgvResumed(Meta(), Agv1), None);

        Assert.Empty(events.Of<ApproachEnded>());
        Assert.Equal(started.Approach, (await StartedAsync(service)).Approach);
        Assert.Single(traffic.Moves);
    }

    [Theory]
    [InlineData(ControlStatus.Manual, false)]
    [InlineData(ControlStatus.Locked, false)]
    [InlineData(ControlStatus.AssignmentPaused, true)]
    public async Task 寄せているAGVをオートでなくしたら寄せは終わる(ControlStatus target, bool stops)
    {
        var (service, traffic, events) = await SetupAsync();
        var started = await StartedAsync(service);
        traffic.Set(Agv1, A1, stopsAt: A2);

        await service.ChangeControlStatusAsync(Agv1, target, PositionReset.None, None);

        Assert.Equal((started.Approach, ApproachEndReason.AgvUnavailable), events.Of<ApproachEnded>().Select(e => (e.Approach, e.Reason)).Single());
        Assert.Equal(stops ? [Agv1] : [], traffic.Stops); // 割り当て停止は、システムがまだ動かせるので、止める。マニュアルとロックは、交通整理が行き先を捨てている
    }

    [Fact]
    public async Task 運転を停止にしたら寄せは終わる()
    {
        var (service, _, events) = await SetupAsync();
        var started = await StartedAsync(service);

        await service.StopAsync(None);

        Assert.Equal((started.Approach, ApproachEndReason.OperationStopped), events.Of<ApproachEnded>().Select(e => (e.Approach, e.Reason)).Single());
    }

    [Fact]
    public async Task 寄せ終えたAGVが寄せた先にいなくなっていたら次に見直すときに寄せを終える()
    {
        var (service, traffic, events) = await SetupAsync();
        var started = await StartedAsync(service);
        traffic.Set(Agv1, A2);
        await service.OnAgvArrivedAsync(new AgvArrived(Meta(), Agv1, A2), None);
        traffic.Set(Agv1, S); // 通り道を塞いだので、交通整理がどかした（配車には知らせが来ない）

        var again = await StartedAsync(service);

        Assert.Equal((started.Approach, ApproachEndReason.Displaced), events.Of<ApproachEnded>().Select(e => (e.Approach, e.Reason)).Single());
        Assert.NotEqual(started.Approach, again.Approach); // 頼み直したら、寄せ直す
    }

    [Fact]
    public async Task 寄せるAGVが受け渡しパネルにもういれば動かさず寄せ終えたものとして扱う()
    {
        var (service, traffic, events) = await SetupAsync();
        traffic.Set(Agv1, D); // 降ろしたまま、装置の受け渡しパネルに空で止まっている
        traffic.Costs[(Agv1, A2)] = TimeSpan.FromSeconds(3);

        Assert.Equal(new ApproachTravelTime(TimeSpan.Zero), await service.EstimateApproachAsync(NearD, None)); // 動く時間は 0
        var started = await StartedAsync(service);

        Assert.Equal(Agv1, started.Agv);
        Assert.Equal(D, started.Spot); // 手前のパネル A2 へ下がらせない
        Assert.Contains("動かしません", started.Detail, StringComparison.Ordinal);
        Assert.Empty(traffic.Moves);
        Assert.Empty(traffic.Stops);
        Assert.Equal(started.Approach, (await StartedAsync(service)).Approach); // 寄せ終えた先回りとして覚える（ほかの AGV を寄せない）
        Assert.Empty(traffic.Moves);
        Assert.Empty(events.Of<ApproachEnded>());

        await service.RequestTransportAsync(OrderFromD(), None); // 積む頼みが来たら、そのまま積む

        Assert.Equal((started.Approach, ApproachEndReason.TakenByTransport), events.Of<ApproachEnded>().Select(e => (e.Approach, e.Reason)).Single());
    }

    [Fact]
    public async Task 受け渡しパネルで寄せ終えたAGVがどかされたら次に見直すときに寄せを終える()
    {
        var (service, traffic, events) = await SetupAsync();
        traffic.Set(Agv1, D);
        var started = await StartedAsync(service);
        traffic.Set(Agv1, S); // 通り道を塞いだので、交通整理がどかした

        await service.EstimateApproachAsync(NearD, None);

        Assert.Equal((started.Approach, ApproachEndReason.Displaced), events.Of<ApproachEnded>().Select(e => (e.Approach, e.Reason)).Single());
    }

    [Fact]
    public async Task 取りやめても受け渡しパネルで寄せ終えたAGVは動かさない()
    {
        var (service, traffic, events) = await SetupAsync();
        traffic.Set(Agv1, D);
        var started = await StartedAsync(service);

        Assert.Equal(ApproachCancelResult.Canceled, await service.CancelApproachAsync(started.Approach, None));

        Assert.Empty(traffic.Moves);
        Assert.Empty(traffic.Stops);
        Assert.Empty(events.Of<ApproachEnded>());
    }

    [Fact]
    public async Task 寄せているAGVを登録から外したら次に見直すときに寄せを終える()
    {
        var (service, _, events) = await SetupAsync();
        var started = await StartedAsync(service);

        Assert.Equal(AgvRemovalResult.Unregistered, service.UnregisterAgv(Agv1));
        await service.EstimateApproachAsync(NearD, None);

        Assert.Equal((started.Approach, ApproachEndReason.AgvUnavailable), events.Of<ApproachEnded>().Select(e => (e.Approach, e.Reason)).Single());
    }

    [Fact]
    public async Task 予約が取れずに待つときも寄せ始めたことにして知らせる()
    {
        var (service, traffic, events) = await SetupAsync();
        traffic.NextMoveResult = MoveResult.Waiting;

        var started = await StartedAsync(service);

        Assert.Equal(Agv1, started.Agv);
        Assert.Equal((Agv1, A2), events.Of<MoveBlocked>().Select(b => (b.Agv, b.Destination)).Single());
    }
}
