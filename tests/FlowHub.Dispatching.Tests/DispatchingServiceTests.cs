using FlowHub.BuildingBlocks;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Dispatching.Application;
using FlowHub.Map;
using FlowHub.Map.Contracts;
using FlowHub.Routing;
using FlowHub.Routing.Contracts;
using FlowHub.Traffic;
using FlowHub.Traffic.Contracts;
using FlowHub.Dispatching.Contracts;

namespace FlowHub.Dispatching.Tests;

public class DispatchingServiceTests
{
    private static readonly AgvSerialNumber Agv = new("AG0001");
    private static readonly CarrierTypeId CarrierX = new("X");
    private static readonly PanelId A = new("A");
    private static readonly PanelId S = new("S");
    private static readonly PanelId D = new("D");
    private static readonly PanelId CP = new("CP");
    private static readonly DateTimeOffset Now = new(2026, 11, 17, 9, 0, 0, TimeSpan.Zero);
    private static readonly CancellationToken None = CancellationToken.None;

    private sealed class FixedTimeProvider : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class RecordingPublisher : IEventPublisher
    {
        public List<IIntegrationEvent> Published { get; } = [];

        public Task PublishAsync<TEvent>(TEvent integrationEvent, CancellationToken cancellationToken)
            where TEvent : IIntegrationEvent
        {
            Published.Add(integrationEvent);
            return Task.CompletedTask;
        }

        public IEnumerable<T> Of<T>() => Published.OfType<T>();
    }

    /// <summary>交通整理の偽物。頼まれたことを記録する。</summary>
    private sealed class FakeTraffic : ITrafficService
    {
        public Dictionary<AgvSerialNumber, AgvView> Agvs { get; } = [];

        public HashSet<PanelId> ReservedByOthers { get; } = [];

        public MoveResult NextMoveResult { get; set; } = MoveResult.Started;

        public List<(AgvSerialNumber Agv, PanelId To, string CorrelationId)> Moves { get; } = [];

        /// <summary>動かすときに渡された、搬送の必要時刻（Moves と同じ順）。</summary>
        public List<DateTimeOffset?> NeededBys { get; } = [];

        public List<AgvSerialNumber> Lowers { get; } = [];

        public List<AgvSerialNumber> Raises { get; } = [];

        public AgvView GetAgv(AgvSerialNumber id) => Agvs[id];

        /// <summary>移動コストを見積もると「行けない」になる行き先（向きのせいで出られない、など）。</summary>
        public HashSet<PanelId> Unreachable { get; } = [];

        public MoveEstimate EstimateMoveCost(AgvSerialNumber id, PanelId destination) =>
            Unreachable.Contains(destination) ? MoveEstimate.Unreachable : MoveEstimate.Of(TimeSpan.FromSeconds(10));

        public bool IsReservedByOther(PanelId panel, AgvSerialNumber self) => ReservedByOthers.Contains(panel);

        public Task<MoveResult> MoveAgvAsync(AgvSerialNumber id, PanelId destination, MoveDeadline neededBy, string correlationId, CancellationToken cancellationToken)
        {
            Moves.Add((id, destination, correlationId));
            NeededBys.Add(neededBy is MoveNeededBy deadline ? deadline.Time : null);
            return Task.FromResult(NextMoveResult);
        }

        public Task LowerCarrierAsync(AgvSerialNumber id, string correlationId, CancellationToken cancellationToken)
        {
            Lowers.Add(id);
            return Task.CompletedTask;
        }

        public Task RaiseCarrierAsync(AgvSerialNumber id, string correlationId, CancellationToken cancellationToken)
        {
            Raises.Add(id);
            return Task.CompletedTask;
        }

        public List<(AgvSerialNumber Agv, ControlStatus Target)> ControlChanges { get; } = [];

        /// <summary>通り道を塞いでいる AGV をどかしてよいかの切り替え（切り替えた順）。</summary>
        public List<bool> EvacuationChanges { get; } = [];

        public void SetEvacuationEnabled(bool enabled) => EvacuationChanges.Add(enabled);

        /// <summary>搬送があるかの知らせ（知らせた順）。</summary>
        public List<(AgvSerialNumber Agv, bool HasTransport)> TransportHolds { get; } = [];

        public void SetHasTransport(AgvSerialNumber id, bool hasTransport) => TransportHolds.Add((id, hasTransport));

        /// <summary>止めた AGV（止めた順）。</summary>
        public List<AgvSerialNumber> Stops { get; } = [];

        public Task StopAgvAsync(AgvSerialNumber id, string correlationId, CancellationToken cancellationToken)
        {
            Stops.Add(id);
            return Task.CompletedTask;
        }

        public Task<bool> ChangeControlStatusAsync(AgvSerialNumber id, ControlStatus target, PositionReset position, CancellationToken cancellationToken) =>
            ChangeControlStatusAsync(id, target, position, _ => { }, cancellationToken);

        public Task<bool> ChangeControlStatusAsync(AgvSerialNumber id, ControlStatus target, PositionReset position, Action<ControlStatus> checkPermission, CancellationToken cancellationToken)
        {
            checkPermission(Agvs[id].Control);
            ControlChanges.Add((id, target));
            Agvs[id] = Agvs[id] with { Control = target };
            return Task.FromResult(true);
        }

        public void SetAgv(PanelId at, AgvState state = AgvState.Idle, bool carrierRaised = true) =>
            Agvs[Agv] = new AgvView(Agv, AgvPosition.At(at, new Heading(0)), state, carrierRaised, CumulativeDistanceMm: 0);
    }

    /// <summary>
    /// A（通常）につながる、S（ステーションの受け渡し）、D（装置の受け渡し）、CP（充電ピンのある待機パネル）。
    /// </summary>
    private static IMapEditor MapStore()
    {
        var store = InMemoryMap.Create();
        store.Publish(MapSnapshot.Create(
            [
                new Panel(A, PanelType.Normal, false),
                new Panel(S, PanelType.Transfer, false),
                new Panel(D, PanelType.Transfer, false),
                new Panel(CP, PanelType.Standby, true),
            ],
            [
                new Connection(A, S, 800, new Heading(0), false),
                new Connection(A, D, 800, new Heading(90), false),
                new Connection(A, CP, 800, new Heading(180), false),
            ]).Snapshot!);
        return store;
    }

    private static TransportOrder Order(int neededInMinutes = 10) => new(
        Requester: "ToolPlanning",
        CargoRefs: ["C-1"],
        SourcePanel: S,
        SourceEndpoint: "station-1",
        DestinationPanel: D,
        DestinationEndpoint: "device-1",
        Carrier: CarrierX,
        Priority: TransportPriority.Unranked,
        NeededBy: Now.AddMinutes(neededInMinutes));

    private static EventMetadata Meta() => EventMetadata.Start("test", new FixedTimeProvider());

    private static (DispatchingService Service, FakeTraffic Traffic, RecordingPublisher Events) Setup(PanelId agvAt, TimeProvider? time = null, TimeSpan? transferOverdueAfter = null, int finishedTransportsKept = 1000)
    {
        var traffic = new FakeTraffic();
        traffic.SetAgv(agvAt);
        var events = new RecordingPublisher();
        var service = new DispatchingService(traffic, MapStore(), events, time ?? new FixedTimeProvider())
        {
            TransferOverdueAfter = transferOverdueAfter ?? TimeSpan.FromMinutes(5),
            FinishedTransportsKept = finishedTransportsKept,
        };
        service.RegisterAgv(Agv, CarrierX, goChargeBelowPercent: 20, resumeAtPercent: 80);
        service.OnAgvBatteryChangedAsync(new AgvBatteryChanged(EventMetadata.Start("test", TimeProvider.System), Agv, 100), CancellationToken.None).GetAwaiter().GetResult(); // 充電残量がわかっている AGV にする
        return (service, traffic, events);
    }

    /// <summary>搬送を頼み、搬送元の受け渡しを終えてキャリアを上げるところまで進める。</summary>
    private static async Task<TransportId> LoadedTransport(DispatchingService service, FakeTraffic traffic)
    {
        var id = await service.RequestTransportAsync(Order(), None);
        await AdvanceToLoaded(service, traffic, id);
        return id;
    }

    /// <summary>搬送を最後まで進める。</summary>
    private static async Task CompleteTransport(DispatchingService service, FakeTraffic traffic, TransportId id)
    {
        traffic.SetAgv(D, AgvState.Moving);
        await service.OnAgvArrivedAsync(new AgvArrived(Meta(), Agv, D), None);
        await service.OnCarrierLoweredAsync(new CarrierLowered(Meta(), Agv), None);
        await service.ReportTransferCompletedAsync(id, None);
        traffic.SetAgv(D);
        await service.OnCarrierRaisedAsync(new CarrierRaised(Meta(), Agv), None);
    }

    // ---- 急ぎの搬送への付け替え（docs/domain.md「急ぎの搬送への付け替え」） ----

    [Fact]
    public async Task 優先度の高い搬送が来たら搬送元へ移動中のAGVを付け替え外した搬送は割り当て待ちに戻して知らせる()
    {
        var (service, traffic, events) = Setup(A);
        var first = await service.RequestTransportAsync(Order(), None);
        traffic.SetAgv(A, AgvState.Moving); // 搬送元へ走っている

        var urgent = await service.RequestTransportAsync(Order(60) with { Priority = TransportPriority.Rank(1), SourcePanel = CP, SourceEndpoint = "station-2" }, None);

        Assert.Equal((Agv, CP), (traffic.Moves[^1].Agv, traffic.Moves[^1].To)); // 急ぎの搬送元へ行き先を変える
        Assert.Equal(
            [(first, (TransportProgress)new WaitingForAgv()), (urgent, new AssignedTo(Agv, AssignedTransportStage.MovingToSource, Paused: false))],
            service.ListTransports().Select(t => (t.Transport, t.Progress)));
        var reassigned = Assert.Single(events.Of<TransportReassigned>());
        Assert.Equal((Agv, first, urgent), (reassigned.Agv, reassigned.Released, reassigned.Transport));

        // 着いたら、急ぎの搬送を進める
        await service.OnAgvArrivedAsync(new AgvArrived(Meta(), Agv, CP), None);
        Assert.Equal([Agv], traffic.Lowers);
    }

    [Fact]
    public async Task 緊急停止中のAGVは付け替えない()
    {
        var (service, traffic, events) = Setup(A);
        await service.RequestTransportAsync(Order(), None);
        traffic.SetAgv(A, AgvState.EmergencyStopped);

        await service.RequestTransportAsync(Order() with { Priority = TransportPriority.Rank(1) }, None);

        Assert.Single(traffic.Moves);
        Assert.Empty(events.Of<TransportReassigned>());
    }

    // ---- 今の決まりに合わないマップ ----

    /// <summary>今の版が、今の検証の決まりに合わないところを持つマップ置き場（起動のときに読み直した、前の版）。</summary>
    private sealed class OutdatedMapStore(IMapStore inner) : IMapStore
    {
        public IReadOnlyList<MapValidationError> CurrentProblems { get; set; } = [new MapValidationError(default, "待機パネル B に、つながりが2本あります。")];

        public CurrentMap Current => inner.Current;

        public int CurrentVersion => inner.CurrentVersion;

        public CarrierHeightState CarrierHeightOf(PanelId panel) => inner.CarrierHeightOf(panel);

        public void SetCarrierHeight(PanelId panel, int heightMm, DateTimeOffset setAt) => inner.SetCarrierHeight(panel, heightMm, setAt);
    }

    [Fact]
    public async Task 今の版が今の検証の決まりに合わないあいだは運転をスタートさせず直して公開し直したらスタートできる()
    {
        var traffic = new FakeTraffic();
        traffic.SetAgv(A);
        var map = new OutdatedMapStore(MapStore());
        var events = new RecordingPublisher();
        using var service = new DispatchingService(traffic, map, events, new FixedTimeProvider());
        await service.StopAsync(None);

        Assert.Equal(OperationStartResult.MapNeedsRepublish, await service.StartAsync(None));
        Assert.False(service.IsRunning);
        Assert.Empty(events.Of<OperationStarted>());

        map.CurrentProblems = []; // 直して公開し直した
        Assert.Equal(OperationStartResult.Accepted, await service.StartAsync(None));
        Assert.True(service.IsRunning);
    }

    // ---- 終わった搬送の覚え ----

    [Fact]
    public async Task 終わった搬送は決めた件数まで覚えそれより古いものは忘れる()
    {
        var (service, _, _) = Setup(A, finishedTransportsKept: 1);
        await service.RequestTransportAsync(Order(), None); // AGV を割り当てる
        var second = await service.RequestTransportAsync(Order(), None); // 待つ
        var third = await service.RequestTransportAsync(Order(), None); // 待つ

        await service.CancelAsync(second, None);
        Assert.Equal(TransportCancelResult.NotCancelable, await service.CancelAsync(second, None)); // 終わったばかりの搬送は覚えている

        await service.CancelAsync(third, None);

        Assert.Equal(TransportCancelResult.NotCancelable, await service.CancelAsync(third, None));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.CancelAsync(second, None)); // 古いほうは忘れた（知らない搬送と同じ）
    }

    // ---- AGV の登録を変える・消す（AGV と AGV の種類の登録の画面） ----

    [Fact]
    public async Task 積んだまま止まっているAGVと搬送を割り当てたAGVは外さずほかは外せる()
    {
        var (service, traffic, _) = Setup(A);
        var id = await LoadedTransport(service, traffic);
        Assert.Equal(AgvRemovalResult.HasTransport, service.UnregisterAgv(Agv)); // 搬送を割り当てている

        await service.CancelAsync(id, None); // 積んだまま止まる
        Assert.Equal(AgvRemovalResult.Loaded, service.UnregisterAgv(Agv));
        Assert.True(service.IsLoaded(Agv));

        service.RegisterAgv(new AgvSerialNumber("AG0002"), CarrierX, 20, 80);
        Assert.Equal(AgvRemovalResult.Unregistered, service.UnregisterAgv(new AgvSerialNumber("AG0002")));
        Assert.Equal(AgvRemovalResult.NotFound, service.UnregisterAgv(new AgvSerialNumber("AG0002")));
    }

    [Fact]
    public async Task キャリアの種類を変えたら次の割り当てから新しいキャリアの種類で選ぶ()
    {
        var (service, _, _) = Setup(A);
        service.UpdateCarrier(Agv, new CarrierTypeId("Y"));

        await service.RequestTransportAsync(Order(), None); // キャリアの種類 X の搬送

        Assert.Single(service.ListTransports(), t => t.Progress is WaitingForAgv); // Y の AGV には割り当てない
    }

    // ---- 搬送の一覧（画面に出す） ----

    [Fact]
    public async Task 搬送の一覧は待ち行列と割り当て済みの搬送を番号の順に出し終わったものは出さない()
    {
        var (service, traffic, _) = Setup(A);
        var first = await service.RequestTransportAsync(Order(20), None); // AGV を割り当てる
        var second = await service.RequestTransportAsync(Order(10) with { CargoRefs = ["C-2", "C-3"] }, None); // AGV がいないので待つ

        Assert.Equal(
            [
                new TransportListing(first, "ToolPlanning", ["C-1"], new SourceTransferPoint(S, "station-1"), D, "device-1", Now.AddMinutes(20), new AssignedTo(Agv, AssignedTransportStage.MovingToSource, Paused: false)),
                new TransportListing(second, "ToolPlanning", ["C-2", "C-3"], new SourceTransferPoint(S, "station-1"), D, "device-1", Now.AddMinutes(10), new WaitingForAgv()),
            ],
            service.ListTransports());

        await service.CancelAsync(second, None);
        await AdvanceToLoaded(service, traffic, first);
        await CompleteTransport(service, traffic, first);
        Assert.Empty(service.ListTransports());
    }

    // ---- 割り当て済みの搬送の様子（画面に出す） ----

    [Fact]
    public async Task 割り当て済みの搬送の番号と搬送元と搬送先と段階がわかる()
    {
        var (service, traffic, _) = Setup(A);
        Assert.Empty(service.ListAssignments());

        var id = await service.RequestTransportAsync(Order(), None);
        var moving = Assert.Single(service.ListAssignments());
        await AdvanceToLoaded(service, traffic, id);
        var carrying = Assert.Single(service.ListAssignments());

        Assert.Equal(new AgvAssignment(Agv, id, new SourceTransferPoint(S, "station-1"), D, "device-1", AssignedTransportStage.MovingToSource, Paused: false), moving);
        Assert.Equal(AssignedTransportStage.MovingToDestination, carrying.Stage);
    }

    [Fact]
    public async Task 運転を停止して一時停止した搬送は一時停止中とわかり終わった搬送は出さない()
    {
        var (service, traffic, _) = Setup(A);
        var id = await service.RequestTransportAsync(Order(), None);

        await service.StopAsync(None);
        Assert.True(Assert.Single(service.ListAssignments()).Paused);

        await service.StartAsync(None);
        await AdvanceToLoaded(service, traffic, id);
        await CompleteTransport(service, traffic, id);
        Assert.Empty(service.ListAssignments());
    }

    /// <summary>頼んだ搬送を、搬送元の受け渡しを終えてキャリアを上げるところまで進める（頼むところは済んでいる）。</summary>
    private static async Task AdvanceToLoaded(DispatchingService service, FakeTraffic traffic, TransportId id)
    {
        traffic.SetAgv(S);
        await service.OnAgvArrivedAsync(new AgvArrived(Meta(), Agv, S), None);
        traffic.SetAgv(S, AgvState.Idle, carrierRaised: false);
        await service.OnCarrierLoweredAsync(new CarrierLowered(Meta(), Agv), None);
        await service.ReportTransferCompletedAsync(id, None);
        traffic.SetAgv(S, AgvState.Idle, carrierRaised: true);
        await service.OnCarrierRaisedAsync(new CarrierRaised(Meta(), Agv), None);
    }

    // ---- 搬送の流れ ----

    [Fact]
    public async Task 頼まれた搬送を待機中のAGVに割り当てて搬送元へ動かす()
    {
        var (service, traffic, _) = Setup(A);

        var id = await service.RequestTransportAsync(Order(), None);

        Assert.Equal([(Agv, S, $"transport:{id}")], traffic.Moves);
    }

    [Fact]
    public async Task 搬送でAGVを動かすときは搬送の必要時刻を交通整理に渡す()
    {
        var (service, traffic, _) = Setup(A);

        await service.RequestTransportAsync(Order(neededInMinutes: 15), None);

        Assert.Equal([Now.AddMinutes(15)], traffic.NeededBys);
    }

    [Fact]
    public async Task 搬送元に着いたらキャリアを下げ下がったら搬送の許可を頼む()
    {
        var (service, traffic, events) = Setup(A);
        var id = await service.RequestTransportAsync(Order(), None);

        await service.OnAgvArrivedAsync(new AgvArrived(Meta(), Agv, S), None);
        Assert.Equal([Agv], traffic.Lowers);

        await service.OnCarrierLoweredAsync(new CarrierLowered(Meta(), Agv), None);
        var permission = Assert.Single(events.Of<TransferPermissionRequested>());
        Assert.Equal((id, "station-1", TransferSide.Load), (permission.Transport, permission.Endpoint, permission.Side));
        Assert.Equal("ToolPlanning", permission.Requester); // 要求元を入れる
        Assert.Equal(["C-1"], permission.CargoRefs);
    }

    [Fact]
    public async Task 受け渡しが終わったらキャリアを上げ上がったら搬送先へ動かす()
    {
        var (service, traffic, _) = Setup(A);

        var id = await LoadedTransport(service, traffic);

        Assert.Equal([Agv], traffic.Raises);
        Assert.Equal((Agv, D, $"transport:{id}"), traffic.Moves[^1]);
    }

    [Fact]
    public async Task 搬送先で降ろしたら完了を知らせ次の搬送を割り当てる()
    {
        var (service, traffic, events) = Setup(A);
        var first = await LoadedTransport(service, traffic);
        var second = await service.RequestTransportAsync(Order(20), None); // AGV は使用中なので待つ

        await CompleteTransport(service, traffic, first);

        Assert.Equal("ToolPlanning", Assert.Single(events.Of<TransportCompleted>()).Requester);
        Assert.Equal(first, Assert.Single(events.Of<TransportCompleted>()).Transport);
        Assert.Equal((Agv, S, $"transport:{second}"), traffic.Moves[^1]);
    }

    [Fact]
    public async Task 割り当てられるAGVがいなければ待ちAGVが空いたら割り当てる()
    {
        var (service, traffic, _) = Setup(A);
        traffic.SetAgv(A, AgvState.EmergencyStopped);
        await service.RequestTransportAsync(Order(), None);
        Assert.Empty(traffic.Moves);

        traffic.SetAgv(A);
        await service.OnAgvResumedAsync(new AgvResumed(Meta(), Agv), None);

        Assert.Single(traffic.Moves);
    }

    [Fact]
    public async Task 位置リセットが完了して待機中になったら割り当てる()
    {
        var (service, traffic, _) = Setup(A);
        traffic.SetAgv(A, AgvState.ResettingPosition);
        await service.RequestTransportAsync(Order(), None);

        traffic.SetAgv(A);
        await service.OnAgvPositionResetCompletedAsync(new AgvPositionResetCompleted(Meta(), Agv), None);

        Assert.Single(traffic.Moves);
    }

    [Fact]
    public async Task 割り当て前の搬送は取りやめられる()
    {
        var (service, traffic, _) = Setup(A);
        traffic.SetAgv(A, AgvState.EmergencyStopped);
        var id = await service.RequestTransportAsync(Order(), None);

        var cancelled = await service.CancelTransportAsync(id, None);
        traffic.SetAgv(A);
        await service.OnAgvResumedAsync(new AgvResumed(Meta(), Agv), None);

        Assert.True(cancelled);
        Assert.Empty(traffic.Moves);
    }

    [Fact]
    public async Task 割り当てたあとの搬送は取りやめずにそのまま運ぶ()
    {
        var (service, traffic, _) = Setup(A);
        var id = await service.RequestTransportAsync(Order(), None);

        var cancelled = await service.CancelTransportAsync(id, None);

        Assert.False(cancelled);
        Assert.Single(traffic.Moves);
    }

    [Fact]
    public async Task 知らない搬送は取りやめられない()
    {
        var (service, _, _) = Setup(A);

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.CancelTransportAsync(new TransportId(99), None));
    }

    [Fact]
    public async Task 知らない搬送の受け渡しの完了は受け付けない()
    {
        var (service, _, _) = Setup(A);

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ReportTransferCompletedAsync(new TransportId(99), None));
    }

    // ---- 一時停止・中断・警告 ----

    [Fact]
    public async Task 一時停止中は次のコマンドを出さず再開したら出す()
    {
        var (service, traffic, _) = Setup(A);
        await service.RequestTransportAsync(Order(), None);
        await service.OnAgvStoppedAsync(new AgvStopped(Meta(), Agv), None);

        await service.OnAgvArrivedAsync(new AgvArrived(Meta(), Agv, S), None);
        Assert.Empty(traffic.Lowers);

        await service.OnAgvResumedAsync(new AgvResumed(Meta(), Agv), None);
        Assert.Equal([Agv], traffic.Lowers);
    }

    [Fact]
    public async Task 異常になったら搬送を中断して知らせる()
    {
        var (service, _, events) = Setup(A);
        var id = await service.RequestTransportAsync(Order(), None);

        await service.OnAgvFaultedAsync(new AgvFaulted(Meta(), Agv), None);

        Assert.Equal(id, Assert.Single(events.Of<TransportInterrupted>()).Transport);
    }

    [Fact]
    public async Task 経路が見つからなければ搬送を中断して知らせる()
    {
        var (service, traffic, events) = Setup(A);
        traffic.NextMoveResult = MoveResult.NoRoute;

        var id = await service.RequestTransportAsync(Order(), None);

        Assert.Equal(id, Assert.Single(events.Of<TransportInterrupted>()).Transport);
    }

    [Fact]
    public async Task 予約が取れずに待つときは警告する()
    {
        var (service, traffic, events) = Setup(A);
        traffic.NextMoveResult = MoveResult.Waiting;

        await service.RequestTransportAsync(Order(), None);

        var blocked = Assert.Single(events.Of<MoveBlocked>());
        Assert.Equal((Agv, S), (blocked.Agv, blocked.Destination));
    }

    [Fact]
    public async Task 段階と合わない交通整理からの知らせは状態を変えずに知らせる()
    {
        var (service, traffic, events) = Setup(A);
        var id = await service.RequestTransportAsync(Order(), None); // 搬送元へ移動している途中

        await service.OnCarrierRaisedAsync(new CarrierRaised(Meta(), Agv), None);
        await service.OnAgvArrivedAsync(new AgvArrived(Meta(), Agv, D), None); // 搬送元でないパネル

        Assert.Equal(
            [(id, "ToolPlanning", TransportReportKind.CarrierRaised), (id, "ToolPlanning", TransportReportKind.Arrived)],
            events.Of<TransportReportMismatched>().Select(e => (e.Transport, e.Requester, e.Report)));
        Assert.Empty(traffic.Lowers);
    }

    [Fact]
    public async Task 段階と合わない受け渡しの完了は状態を変えずに知らせる()
    {
        var (service, traffic, events) = Setup(A);
        var id = await service.RequestTransportAsync(Order(), None);

        await service.ReportTransferCompletedAsync(id, None);

        Assert.Equal(TransportReportKind.TransferCompleted, Assert.Single(events.Of<TransportReportMismatched>()).Report);
        Assert.Empty(traffic.Raises);
    }

    [Fact]
    public async Task 段階と合う知らせでは段階と合わないと知らせない()
    {
        var (service, traffic, events) = Setup(A);
        var id = await LoadedTransport(service, traffic);
        await CompleteTransport(service, traffic, id);

        Assert.Single(events.Of<TransportCompleted>());
        Assert.Empty(events.Of<TransportReportMismatched>());
    }

    [Fact]
    public async Task 搬送をしていないAGVの知らせは段階と合わないと知らせない()
    {
        var (service, _, events) = Setup(A); // マニュアルでキャリアを上げ下げしたときなど

        await service.OnCarrierLoweredAsync(new CarrierLowered(Meta(), Agv), None);

        Assert.Empty(events.Of<TransportReportMismatched>());
    }

    // ---- 中断した搬送のやり直しと取りやめ ----

    [Fact]
    public async Task 中断した搬送はAGVが動かせるようになるまでやり直せない()
    {
        var (service, traffic, _) = Setup(A);
        var id = await service.RequestTransportAsync(Order(), None);
        await service.OnAgvFaultedAsync(new AgvFaulted(Meta(), Agv), None);
        traffic.SetAgv(A, AgvState.Error);

        Assert.Equal(InterruptedTransportResult.AgvNotReady, await service.RetryInterruptedAsync(id, None));
        Assert.Equal(InterruptedTransportResult.AgvNotReady, await service.CancelInterruptedAsync(id, None));
    }

    [Fact]
    public async Task 位置リセットのあとにやり直すと搬送元へ向かう()
    {
        var (service, traffic, _) = Setup(A);
        var id = await service.RequestTransportAsync(Order(), None);
        await service.OnAgvFaultedAsync(new AgvFaulted(Meta(), Agv), None);
        traffic.SetAgv(A); // 位置リセットが済んで待機中
        traffic.Moves.Clear();

        var result = await service.RetryInterruptedAsync(id, None);

        Assert.Equal(InterruptedTransportResult.Resumed, result);
        Assert.Equal((Agv, S), (traffic.Moves.Single().Agv, traffic.Moves.Single().To));
    }

    [Fact]
    public async Task 中断した搬送を取りやめると知らせてAGVを空ける()
    {
        var (service, traffic, events) = Setup(A);
        var id = await service.RequestTransportAsync(Order(), None);
        await service.OnAgvFaultedAsync(new AgvFaulted(Meta(), Agv), None);
        traffic.SetAgv(A);

        var result = await service.CancelInterruptedAsync(id, None);

        Assert.Equal(InterruptedTransportResult.Canceled, result);
        var canceled = Assert.Single(events.Of<TransportCanceled>());
        Assert.Equal((id, false, false), (canceled.Transport, canceled.Loaded, canceled.CargoLost));
        Assert.Empty(service.ListAssignments());
    }

    [Fact]
    public async Task 受け渡しの途中で中断した搬送を取りやめると消耗品の所在がわからなくなったと知らせる()
    {
        var (service, traffic, events) = Setup(A);
        var id = await service.RequestTransportAsync(Order(), None);
        await service.OnAgvArrivedAsync(new AgvArrived(Meta(), Agv, S), None);
        await service.OnCarrierLoweredAsync(new CarrierLowered(Meta(), Agv), None); // 許可を頼んだ
        await service.OnAgvFaultedAsync(new AgvFaulted(Meta(), Agv), None);
        traffic.SetAgv(S, AgvState.Idle, carrierRaised: false);

        Assert.Equal(AssignedTransportStage.InterruptedDuringTransfer, Assert.Single(service.ListAssignments()).Stage);
        Assert.Equal(InterruptedTransportResult.CannotRetryDuringTransfer, await service.RetryInterruptedAsync(id, None));
        await service.CancelInterruptedAsync(id, None);

        Assert.True(Assert.Single(events.Of<TransportCanceled>()).CargoLost);
    }

    // ---- 充電 ----

    [Fact]
    public async Task 待機中に充電残量が下回ったら一番近い空いている充電ポートへ向かわせる()
    {
        var (service, traffic, _) = Setup(A);

        await service.OnAgvBatteryChangedAsync(new AgvBatteryChanged(Meta(), Agv, 19), None);

        Assert.Equal([(Agv, CP, $"charge:{Agv}")], traffic.Moves);
        Assert.Equal([null], traffic.NeededBys); // 搬送のない移動なので、必要時刻はない
    }

    [Fact]
    public async Task 行ける充電ポートがなければ知らせる()
    {
        var (service, traffic, events) = Setup(A);
        traffic.ReservedByOthers.Add(CP);

        await service.OnAgvBatteryChangedAsync(new AgvBatteryChanged(Meta(), Agv, 19), None);

        Assert.Empty(traffic.Moves);
        Assert.Equal(Agv, Assert.Single(events.Of<NoChargingPortAvailable>()).Agv);
    }

    [Fact]
    public async Task 充電中は割り当てず割り当てに戻す値まで回復したら割り当てる()
    {
        var (service, traffic, _) = Setup(A);
        await service.OnAgvBatteryChangedAsync(new AgvBatteryChanged(Meta(), Agv, 19), None);
        traffic.SetAgv(CP);
        await service.OnAgvArrivedAsync(new AgvArrived(Meta(), Agv, CP), None);

        await service.RequestTransportAsync(Order(), None);
        Assert.Single(traffic.Moves); // 充電ポートへの移動だけ

        await service.OnAgvBatteryChangedAsync(new AgvBatteryChanged(Meta(), Agv, 80), None);
        Assert.Equal(S, traffic.Moves[^1].To);
    }

    [Fact]
    public async Task 搬送の途中で下回ったら搬送を終えてから充電ポートへ向かわせる()
    {
        var (service, traffic, _) = Setup(A);
        var id = await LoadedTransport(service, traffic);

        await service.OnAgvBatteryChangedAsync(new AgvBatteryChanged(Meta(), Agv, 19), None);
        Assert.NotEqual(CP, traffic.Moves[^1].To);

        await CompleteTransport(service, traffic, id);
        Assert.Equal(CP, traffic.Moves[^1].To);
    }

    [Fact]
    public async Task 充電ポートへ向かう途中で異常になったら位置リセットのあとにもう一度探して向かわせる()
    {
        var (service, traffic, _) = Setup(A);
        await service.OnAgvBatteryChangedAsync(new AgvBatteryChanged(Meta(), Agv, 19), None);
        await service.OnAgvFaultedAsync(new AgvFaulted(Meta(), Agv), None);

        traffic.SetAgv(A);
        await service.OnAgvPositionResetCompletedAsync(new AgvPositionResetCompleted(Meta(), Agv), None);

        Assert.Equal(2, traffic.Moves.Count(m => m.To == CP));
    }

    [Fact]
    public async Task 中断の知らせにも要求元を入れる()
    {
        var (service, _, events) = Setup(A);
        await service.RequestTransportAsync(Order(), None);

        await service.OnAgvFaultedAsync(new AgvFaulted(Meta(), Agv), None);

        Assert.Equal("ToolPlanning", Assert.Single(events.Of<TransportInterrupted>()).Requester);
    }

    [Fact]
    public void ほかのコンテキストからはインターフェースを通して使える()
    {
        var (service, _, _) = Setup(A);

        Assert.IsAssignableFrom<IDispatchingService>(service);
    }

    [Fact]
    public async Task 充電残量の通知がまだなくても割り当てる()
    {
        var (service, traffic, _) = Setup(A);

        await service.RequestTransportAsync(Order(), None);

        Assert.Single(traffic.Moves);
    }

    // ---- コントロールステータス ----

    [Theory]
    [InlineData(ControlStatus.AssignmentPaused)]
    [InlineData(ControlStatus.Manual)]
    [InlineData(ControlStatus.Locked)]
    public async Task オートでないAGVには搬送を割り当てない(ControlStatus status)
    {
        var (service, traffic, _) = Setup(A);
        await service.ChangeControlStatusAsync(Agv, status, PositionReset.None, None);

        await service.RequestTransportAsync(Order(), None);

        Assert.Empty(traffic.Moves);
    }

    [Fact]
    public async Task オートに戻したら待っている搬送を割り当てる()
    {
        var (service, traffic, _) = Setup(A);
        await service.ChangeControlStatusAsync(Agv, ControlStatus.AssignmentPaused, PositionReset.None, None);
        await service.RequestTransportAsync(Order(), None);

        await service.ChangeControlStatusAsync(Agv, ControlStatus.Auto, PositionReset.None, None);

        Assert.Equal(S, Assert.Single(traffic.Moves).To);
    }

    [Theory]
    [InlineData(ControlStatus.Manual)]
    [InlineData(ControlStatus.Locked)]
    [InlineData(ControlStatus.Detached)]
    public async Task 搬送を割り当てているAGVはマニュアルとロックと切り離しに切り替えない(ControlStatus status)
    {
        var (service, traffic, _) = Setup(A);
        await service.RequestTransportAsync(Order(), None);

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ChangeControlStatusAsync(Agv, status, PositionReset.None, None));
        Assert.Empty(traffic.ControlChanges);
    }

    [Fact]
    public async Task 搬送を割り当てているAGVでも割り当て停止には切り替えられる()
    {
        var (service, traffic, _) = Setup(A);
        await service.RequestTransportAsync(Order(), None);

        await service.ChangeControlStatusAsync(Agv, ControlStatus.AssignmentPaused, PositionReset.None, None);

        Assert.Equal([(Agv, ControlStatus.AssignmentPaused)], traffic.ControlChanges);
    }

    [Fact]
    public async Task 割り当て停止のAGVも充電ポートへ向かわせる()
    {
        var (service, traffic, _) = Setup(A);
        await service.ChangeControlStatusAsync(Agv, ControlStatus.AssignmentPaused, PositionReset.None, None);

        await service.OnAgvBatteryChangedAsync(new AgvBatteryChanged(Meta(), Agv, 19), None);

        Assert.Equal(CP, Assert.Single(traffic.Moves).To);
    }

    [Fact]
    public async Task 充電ポートへ向かう途中でマニュアルにしたらオートに戻したときにもう一度探して向かわせる()
    {
        var (service, traffic, _) = Setup(A);
        await service.OnAgvBatteryChangedAsync(new AgvBatteryChanged(Meta(), Agv, 19), None);

        await service.ChangeControlStatusAsync(Agv, ControlStatus.Manual, PositionReset.None, None); // 交通整理が行き先を捨てる
        await service.ChangeControlStatusAsync(Agv, ControlStatus.Auto, PositionReset.None, None);

        Assert.Equal(2, traffic.Moves.Count(m => m.To == CP));
    }

    [Fact]
    public async Task マニュアルの間は充電ポートへ向かわせずオートに戻したら向かわせる()
    {
        var (service, traffic, _) = Setup(A);
        await service.ChangeControlStatusAsync(Agv, ControlStatus.Manual, PositionReset.None, None);

        await service.OnAgvBatteryChangedAsync(new AgvBatteryChanged(Meta(), Agv, 19), None);
        Assert.Empty(traffic.Moves);

        await service.ChangeControlStatusAsync(Agv, ControlStatus.Auto, PositionReset.None, None);
        Assert.Equal(CP, Assert.Single(traffic.Moves).To);
    }

    // ---- 運転状態 ----

    /// <summary>停止にしたときに待機パネルへ向かわせた移動を除いた移動。</summary>
    private static (AgvSerialNumber Agv, PanelId To, string CorrelationId)[] NonParkingMoves(FakeTraffic traffic) =>
        traffic.Moves.Where(m => !m.CorrelationId.StartsWith("park:", StringComparison.Ordinal)).ToArray();

    [Fact]
    public async Task 停止中は搬送を割り当てずスタートしたら割り当てる()
    {
        var (service, traffic, _) = Setup(A);
        await service.StopAsync(None);

        var id = await service.RequestTransportAsync(Order(), None);
        var whileStopped = NonParkingMoves(traffic).Length;
        await service.StartAsync(None);

        Assert.Equal(0, whileStopped); // 頼みは受け付けて、待ち行列に入れておく
        Assert.Equal([(Agv, S, $"transport:{id}")], NonParkingMoves(traffic));
    }

    [Fact]
    public async Task 停止中は充電ポートへ向かわせずスタートしたら向かわせる()
    {
        var (service, traffic, _) = Setup(A);
        await service.StopAsync(None);

        await service.OnAgvBatteryChangedAsync(new AgvBatteryChanged(Meta(), Agv, 19), None);
        var whileStopped = NonParkingMoves(traffic).Length;
        await service.StartAsync(None);

        Assert.Equal(0, whileStopped);
        Assert.Equal(CP, Assert.Single(NonParkingMoves(traffic)).To);
    }

    [Fact]
    public async Task 停止したら搬送の次のコマンドを出さずスタートしたら続きから出す()
    {
        var (service, traffic, _) = Setup(A);
        await service.RequestTransportAsync(Order(), None);
        await service.StopAsync(None);

        traffic.SetAgv(S);
        await service.OnAgvArrivedAsync(new AgvArrived(Meta(), Agv, S), None);
        var whileStopped = traffic.Lowers.Count;
        await service.StartAsync(None);

        Assert.Equal(0, whileStopped); // 着いたことは受け付けるが、キャリアは下げない
        Assert.Equal([Agv], traffic.Lowers);
    }

    [Fact]
    public async Task 停止中は緊急停止から再開しても次のコマンドを出さない()
    {
        var (service, traffic, _) = Setup(A);
        await service.RequestTransportAsync(Order(), None);
        await service.StopAsync(None);
        await service.OnAgvStoppedAsync(new AgvStopped(Meta(), Agv), None);
        traffic.SetAgv(S);
        await service.OnAgvArrivedAsync(new AgvArrived(Meta(), Agv, S), None);

        await service.OnAgvResumedAsync(new AgvResumed(Meta(), Agv), None);
        var afterResumed = traffic.Lowers.Count;
        await service.StartAsync(None);

        Assert.Equal(0, afterResumed);
        Assert.Equal([Agv], traffic.Lowers);
    }

    [Fact]
    public async Task スタートしても緊急停止中なら次のコマンドを出さず再開したら出す()
    {
        var (service, traffic, _) = Setup(A);
        await service.RequestTransportAsync(Order(), None);
        await service.StopAsync(None);
        await service.OnAgvStoppedAsync(new AgvStopped(Meta(), Agv), None);
        traffic.SetAgv(S);
        await service.OnAgvArrivedAsync(new AgvArrived(Meta(), Agv, S), None);

        await service.StartAsync(None);
        var afterStarted = traffic.Lowers.Count;
        await service.OnAgvResumedAsync(new AgvResumed(Meta(), Agv), None);

        Assert.Equal(0, afterStarted);
        Assert.Equal([Agv], traffic.Lowers);
    }

    [Fact]
    public async Task 停止とスタートで交通整理がどかす動きを止めて戻す()
    {
        var (service, traffic, _) = Setup(A);

        await service.StopAsync(None);
        await service.StartAsync(None);

        Assert.Equal([false, true], traffic.EvacuationChanges);
    }

    [Fact]
    public async Task スタートしたら運転を始めたことを知らせ同じ状態への切り替えは何もしない()
    {
        var (service, traffic, events) = Setup(A);
        var initiallyRunning = service.IsRunning;

        await service.StartAsync(None); // すでにスタート
        await service.StopAsync(None);
        var stopped = service.IsRunning;
        await service.StopAsync(None); // すでに停止
        await service.StartAsync(None);

        Assert.True(initiallyRunning);
        Assert.False(stopped);
        Assert.True(service.IsRunning);
        Assert.Single(events.Of<OperationStarted>());
        Assert.Equal([false, true], traffic.EvacuationChanges);
    }

    // ---- 割り当てたあとの取りやめ ----

    /// <summary>搬送元に着いてキャリアを下げ始めたところまで進める（受け渡しの許可はまだ）。</summary>
    private static async Task<TransportId> LoweringAtSource(DispatchingService service, FakeTraffic traffic)
    {
        var id = await service.RequestTransportAsync(Order(), None);
        traffic.SetAgv(S);
        await service.OnAgvArrivedAsync(new AgvArrived(Meta(), Agv, S), None);
        return id;
    }

    private static TransportCanceled CanceledEvent(RecordingPublisher events) => Assert.Single(events.Of<TransportCanceled>());

    [Fact]
    public async Task 割り当て前の搬送も取りやめられる()
    {
        var (service, traffic, events) = Setup(A);
        traffic.SetAgv(A, AgvState.EmergencyStopped); // 割り当てられる AGV がいない
        var id = await service.RequestTransportAsync(Order(), None);

        var result = await service.CancelAsync(id, None);

        Assert.Equal(TransportCancelResult.Canceled, result);
        Assert.Empty(events.Of<TransportCanceled>()); // 割り当て前は、頼んだ側が自分で取りやめたので知らせない
    }

    [Fact]
    public async Task 搬送元へ移動中に取りやめるとAGVを止めて何も積まずに取りやめたことを知らせる()
    {
        var (service, traffic, events) = Setup(A);
        var id = await service.RequestTransportAsync(Order(), None);

        var result = await service.CancelAsync(id, None);

        Assert.Equal(TransportCancelResult.Canceled, result);
        Assert.Equal([Agv], traffic.Stops);
        var canceled = CanceledEvent(events);
        Assert.Equal((id, "ToolPlanning", Agv, false), (canceled.Transport, canceled.Requester, canceled.Agv, canceled.Loaded));
    }

    [Fact]
    public async Task 何も積まずに取りやめたAGVにはほかの搬送を割り当てる()
    {
        var (service, traffic, _) = Setup(A);
        var id = await service.RequestTransportAsync(Order(), None);
        await service.CancelAsync(id, None);

        var next = await service.RequestTransportAsync(Order(), None);

        Assert.Equal((Agv, S, $"transport:{next}"), traffic.Moves[^1]);
    }

    [Fact]
    public async Task 搬送元で許可の前に取りやめるとキャリアが下がったら上げて止まり何も積まずに取りやめる()
    {
        var (service, traffic, events) = Setup(A);
        var id = await LoweringAtSource(service, traffic);

        var result = await service.CancelAsync(id, None);
        await service.OnCarrierLoweredAsync(new CarrierLowered(Meta(), Agv), None);
        var beforeRaised = events.Of<TransportCanceled>().Count();
        await service.OnCarrierRaisedAsync(new CarrierRaised(Meta(), Agv), None);

        Assert.Equal(TransportCancelResult.Canceling, result);
        Assert.Empty(events.Of<TransferPermissionRequested>()); // 許可は出さない
        Assert.Equal([Agv], traffic.Raises);
        Assert.Equal(0, beforeRaised);
        Assert.False(CanceledEvent(events).Loaded);
    }

    [Fact]
    public async Task 搬送元で許可のあとに取りやめると受け渡しを終えてキャリアを上げたところで積んだまま取りやめる()
    {
        var (service, traffic, events) = Setup(A);
        var id = await LoweringAtSource(service, traffic);
        await service.OnCarrierLoweredAsync(new CarrierLowered(Meta(), Agv), None); // 許可を頼んだ

        var result = await service.CancelAsync(id, None);
        await service.ReportTransferCompletedAsync(id, None);
        await service.OnCarrierRaisedAsync(new CarrierRaised(Meta(), Agv), None);

        Assert.Equal(TransportCancelResult.Canceling, result);
        Assert.Equal([Agv], traffic.Raises);
        Assert.True(CanceledEvent(events).Loaded);
        Assert.DoesNotContain(traffic.Moves, m => m.To == D); // 搬送先へは向かわない
    }

    [Fact]
    public async Task 搬送先へ移動中に取りやめるとAGVを止めて積んだまま取りやめる()
    {
        var (service, traffic, events) = Setup(A);
        var id = await LoadedTransport(service, traffic);

        var result = await service.CancelAsync(id, None);

        Assert.Equal(TransportCancelResult.Canceled, result);
        Assert.Equal([Agv], traffic.Stops);
        Assert.True(CanceledEvent(events).Loaded);
    }

    [Fact]
    public async Task 積んだまま取りやめたAGVにはほかの搬送を割り当てない()
    {
        var (service, traffic, _) = Setup(A);
        var id = await LoadedTransport(service, traffic);
        await service.CancelAsync(id, None);
        var moves = traffic.Moves.Count;

        await service.RequestTransportAsync(Order(), None);

        Assert.Equal(moves, traffic.Moves.Count);
    }

    [Fact]
    public async Task 搬送先で許可の前に取りやめるとキャリアが下がったら上げて止まり積んだまま取りやめる()
    {
        var (service, traffic, events) = Setup(A);
        var id = await LoadedTransport(service, traffic);
        traffic.SetAgv(D);
        await service.OnAgvArrivedAsync(new AgvArrived(Meta(), Agv, D), None);

        var result = await service.CancelAsync(id, None);
        await service.OnCarrierLoweredAsync(new CarrierLowered(Meta(), Agv), None);
        await service.OnCarrierRaisedAsync(new CarrierRaised(Meta(), Agv), None);

        Assert.Equal(TransportCancelResult.Canceling, result);
        Assert.Single(events.Of<TransferPermissionRequested>()); // 搬送元の許可だけ
        Assert.True(CanceledEvent(events).Loaded);
        Assert.Empty(events.Of<TransportCompleted>());
    }

    [Fact]
    public async Task 搬送先で許可のあとに取りやめると受け渡しを終えて完了として扱う()
    {
        var (service, traffic, events) = Setup(A);
        var id = await LoadedTransport(service, traffic);
        traffic.SetAgv(D);
        await service.OnAgvArrivedAsync(new AgvArrived(Meta(), Agv, D), None);
        await service.OnCarrierLoweredAsync(new CarrierLowered(Meta(), Agv), None); // 搬送先の許可を頼んだ

        var result = await service.CancelAsync(id, None);
        await service.ReportTransferCompletedAsync(id, None);
        await service.OnCarrierRaisedAsync(new CarrierRaised(Meta(), Agv), None);

        Assert.Equal(TransportCancelResult.Completing, result);
        Assert.Single(events.Of<TransportCompleted>());
        Assert.Empty(events.Of<TransportCanceled>());
    }

    [Fact]
    public async Task 中断した搬送と終えた搬送は取りやめられない()
    {
        var (service, traffic, _) = Setup(A);
        var interrupted = await service.RequestTransportAsync(Order(), None);
        await service.OnAgvFaultedAsync(new AgvFaulted(Meta(), Agv), None);

        var result = await service.CancelAsync(interrupted, None);

        Assert.Equal(TransportCancelResult.NotCancelable, result);
        Assert.Empty(traffic.Stops);
    }

    [Fact]
    public async Task 割り当てたあとの取りやめでも知らない搬送は取りやめられない()
    {
        var (service, _, _) = Setup(A);

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.CancelAsync(new TransportId(99), None));
    }

    [Fact]
    public async Task 停止中でも取りやめを受け付けキャリアを上げる()
    {
        var (service, traffic, events) = Setup(A);
        var id = await LoweringAtSource(service, traffic);
        await service.StopAsync(None);

        var result = await service.CancelAsync(id, None);
        await service.OnCarrierLoweredAsync(new CarrierLowered(Meta(), Agv), None);
        await service.OnCarrierRaisedAsync(new CarrierRaised(Meta(), Agv), None);

        Assert.Equal(TransportCancelResult.Canceling, result);
        Assert.Equal([Agv], traffic.Raises);
        Assert.False(CanceledEvent(events).Loaded);
    }

    [Fact]
    public async Task 緊急停止中に取りやめたらアラームクリアのあとにキャリアを上げる()
    {
        var (service, traffic, _) = Setup(A);
        var id = await LoweringAtSource(service, traffic);
        await service.OnAgvStoppedAsync(new AgvStopped(Meta(), Agv), None);

        await service.CancelAsync(id, None);
        await service.OnCarrierLoweredAsync(new CarrierLowered(Meta(), Agv), None);
        var whileStopped = traffic.Raises.Count;
        await service.OnAgvResumedAsync(new AgvResumed(Meta(), Agv), None);

        Assert.Equal(0, whileStopped);
        Assert.Equal([Agv], traffic.Raises);
    }

    [Fact]
    public async Task 停止中に着いてキャリアを下げる前なら取りやめると下げずにすぐ取りやめる()
    {
        var (service, traffic, events) = Setup(A);
        var id = await service.RequestTransportAsync(Order(), None);
        await service.StopAsync(None);
        traffic.SetAgv(S);
        await service.OnAgvArrivedAsync(new AgvArrived(Meta(), Agv, S), None); // キャリアを下げるコマンドは出さずにおく

        var result = await service.CancelAsync(id, None);

        Assert.Equal(TransportCancelResult.Canceled, result);
        Assert.Empty(traffic.Lowers);
        Assert.Empty(traffic.Raises);
        Assert.False(CanceledEvent(events).Loaded);
    }

    [Fact]
    public async Task 停止中にキャリアが下がって許可をまだ頼んでいなければ許可を出さずにキャリアを上げる()
    {
        var (service, traffic, events) = Setup(A);
        var id = await LoweringAtSource(service, traffic);
        await service.StopAsync(None);
        await service.OnCarrierLoweredAsync(new CarrierLowered(Meta(), Agv), None); // 許可は頼まずにおく

        var result = await service.CancelAsync(id, None);
        await service.OnCarrierRaisedAsync(new CarrierRaised(Meta(), Agv), None);

        Assert.Equal(TransportCancelResult.Canceling, result);
        Assert.Empty(events.Of<TransferPermissionRequested>());
        Assert.Equal([Agv], traffic.Raises);
        Assert.False(CanceledEvent(events).Loaded);
    }

    [Fact]
    public async Task 停止中に受け渡しを終えてキャリアを上げる前なら取りやめるとすぐにキャリアを上げる()
    {
        var (service, traffic, events) = Setup(A);
        var id = await LoweringAtSource(service, traffic);
        await service.OnCarrierLoweredAsync(new CarrierLowered(Meta(), Agv), None);
        await service.StopAsync(None);
        await service.ReportTransferCompletedAsync(id, None); // キャリアを上げるコマンドは出さずにおく
        var beforeCancel = traffic.Raises.Count;

        var result = await service.CancelAsync(id, None);
        await service.OnCarrierRaisedAsync(new CarrierRaised(Meta(), Agv), None);

        Assert.Equal(0, beforeCancel);
        Assert.Equal(TransportCancelResult.Canceling, result);
        Assert.Equal([Agv], traffic.Raises);
        Assert.True(CanceledEvent(events).Loaded);
    }

    // ---- AGV 自身が搬送元の搬送 ----

    /// <summary>積み込んだあとに取りやめて、ものを積んだまま止まっている AGV にする（取りやめた搬送の ID は 1）。</summary>
    private static async Task CanceledWhileLoaded(DispatchingService service, FakeTraffic traffic)
    {
        var id = await LoadedTransport(service, traffic);
        await service.CancelAsync(id, None);
    }

    private static readonly TransportId LoadedBy = new(1);

    private static AgvTransportOrder FromAgvOrder() => new("ToolPlanning", ["C-1"], LoadedBy, D, "device-1", TransportPriority.First, Now.AddMinutes(10));

    [Fact]
    public async Task AGV自身が搬送元の搬送は積み込みを飛ばして搬送先へ向かい降ろしたら完了する()
    {
        var (service, traffic, events) = Setup(A);
        await CanceledWhileLoaded(service, traffic);
        var lowersBefore = traffic.Lowers.Count;

        var id = await service.RequestTransportFromAgvAsync(FromAgvOrder(), None);
        var moved = traffic.Moves[^1];
        traffic.SetAgv(D);
        await service.OnAgvArrivedAsync(new AgvArrived(Meta(), Agv, D), None);
        await service.OnCarrierLoweredAsync(new CarrierLowered(Meta(), Agv), None);
        await service.ReportTransferCompletedAsync(id, None);
        await service.OnCarrierRaisedAsync(new CarrierRaised(Meta(), Agv), None);

        Assert.Equal((Agv, D, $"transport:{id}"), moved);
        Assert.Equal(lowersBefore + 1, traffic.Lowers.Count); // 搬送先でだけ下げる
        var permission = events.Of<TransferPermissionRequested>().Last();
        Assert.Equal((id, "device-1", TransferSide.Unload), (permission.Transport, permission.Endpoint, permission.Side));
        Assert.Equal(id, events.Of<TransportCompleted>().Last().Transport);
    }

    [Fact]
    public async Task 届けたらほかの搬送を割り当てられるようになる()
    {
        var (service, traffic, _) = Setup(A);
        await CanceledWhileLoaded(service, traffic);
        var id = await service.RequestTransportFromAgvAsync(FromAgvOrder(), None);
        await CompleteTransport(service, traffic, id);

        var next = await service.RequestTransportAsync(Order(), None);

        Assert.Equal((Agv, S, $"transport:{next}"), traffic.Moves[^1]);
    }

    [Fact]
    public async Task 割り当て停止のあいだは積んだまま待ちオートに戻したら向かう()
    {
        var (service, traffic, _) = Setup(A);
        await CanceledWhileLoaded(service, traffic);
        await service.ChangeControlStatusAsync(Agv, ControlStatus.AssignmentPaused, PositionReset.None, None);

        var id = await service.RequestTransportFromAgvAsync(FromAgvOrder(), None);
        var whilePaused = traffic.Moves.Count(m => m.CorrelationId == $"transport:{id}");
        await service.ChangeControlStatusAsync(Agv, ControlStatus.Auto, PositionReset.None, None);

        Assert.Equal(0, whilePaused);
        Assert.Equal((Agv, D, $"transport:{id}"), traffic.Moves[^1]);
    }

    [Fact]
    public async Task 積んだまま止まっていないAGVを搬送元にした頼みは受け付けない()
    {
        var (service, _, _) = Setup(A);

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.RequestTransportFromAgvAsync(FromAgvOrder(), None));
    }

    [Fact]
    public async Task 同じAGVを搬送元にした頼みは1つだけ受け付ける()
    {
        var (service, traffic, _) = Setup(A);
        await CanceledWhileLoaded(service, traffic);
        await service.ChangeControlStatusAsync(Agv, ControlStatus.AssignmentPaused, PositionReset.None, None);
        await service.RequestTransportFromAgvAsync(FromAgvOrder(), None);

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.RequestTransportFromAgvAsync(FromAgvOrder(), None));
    }

    [Fact]
    public async Task AGV自身が搬送元の搬送をまた積んだまま取りやめたらほかの搬送は割り当てない()
    {
        var (service, traffic, events) = Setup(A);
        await CanceledWhileLoaded(service, traffic);
        var id = await service.RequestTransportFromAgvAsync(FromAgvOrder(), None);

        await service.CancelAsync(id, None);
        var moves = traffic.Moves.Count;
        await service.RequestTransportAsync(Order(), None);

        Assert.True(events.Of<TransportCanceled>().Last().Loaded);
        Assert.Equal(moves, traffic.Moves.Count);
    }

    [Fact]
    public async Task 降ろしたあとも積んだままと頼まれたら完了しても積んだままとして扱う()
    {
        var (service, traffic, _) = Setup(A);
        await CanceledWhileLoaded(service, traffic);
        var id = await service.RequestTransportFromAgvAsync(FromAgvOrder() with { CargoRemains = true }, None);
        await CompleteTransport(service, traffic, id);
        var moves = traffic.Moves.Count;

        await service.RequestTransportAsync(Order(), None); // ほかの搬送は割り当てない
        var assignedOther = traffic.Moves.Count > moves;
        var back = await service.RequestTransportFromAgvAsync(FromAgvOrder() with { DestinationPanel = S, DestinationEndpoint = "station-1" }, None);

        Assert.False(assignedOther);
        Assert.Equal((Agv, S, $"transport:{back}"), traffic.Moves[^1]); // 残りを返す
    }

    [Fact]
    public async Task 届け終えた搬送で積んだものを指した頼みは同じAGVがまた積んでも受け付けない()
    {
        var (service, traffic, _) = Setup(A);
        await CanceledWhileLoaded(service, traffic); // 搬送 1 で積んだ
        var delivered = await service.RequestTransportFromAgvAsync(FromAgvOrder(), None); // 搬送 2
        await CompleteTransport(service, traffic, delivered);
        traffic.SetAgv(A);
        var again = await LoadedTransport(service, traffic); // 搬送 3 で、また積んだ
        await service.CancelAsync(again, None);

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.RequestTransportFromAgvAsync(FromAgvOrder(), None));
        Assert.NotEqual(default, await service.RequestTransportFromAgvAsync(FromAgvOrder() with { LoadedBy = again }, None));
    }

    // ---- 運べる AGV がいない搬送（原則5。plan.md PR-15） ----

    [Fact]
    public async Task キャリアの合うAGVがいない搬送は待ちはじめに1回だけ知らせる()
    {
        var (service, _, events) = Setup(A);

        var id = await service.RequestTransportAsync(Order() with { Carrier = new CarrierTypeId("Y") }, None);
        await service.RequestTransportAsync(Order() with { Carrier = new CarrierTypeId("Y") }, None); // 割り当てをやり直しても、同じ搬送はもう知らせない

        var noticed = events.Of<TransportUnassignable>().ToArray();
        Assert.Equal(2, noticed.Length);
        Assert.Equal((id, UnassignableReason.NoAgvForCarrier, new CarrierTypeId("Y"), S), (noticed[0].Transport, noticed[0].Reason, noticed[0].Carrier, noticed[0].Source));
        Assert.NotEqual(noticed[0].Transport, noticed[1].Transport);
    }

    [Fact]
    public async Task 空いているAGVが向きのせいで搬送元へ行けないときは経路がないと知らせる()
    {
        // マップの上ではつながっていても、移動コスト（向きも含めて求める）で行けなければ、経路がない（AS-4）
        var (service, traffic, events) = Setup(A);
        traffic.Unreachable.Add(S);

        var id = await service.RequestTransportAsync(Order(), None);

        var noticed = Assert.Single(events.Of<TransportUnassignable>());
        Assert.Equal((id, UnassignableReason.NoRoute), (noticed.Transport, noticed.Reason));
        Assert.Empty(traffic.Moves);
    }

    [Fact]
    public async Task 割り当てたら搬送があると交通整理に知らせ終えたら搬送がなくなったと知らせる()
    {
        // 搬送のある AGV を、交通整理が「行き先のない AGV」として待機パネルへどかさないように（着いてからキャリアを下げるまでの間など）
        var (service, traffic, _) = Setup(A);

        var id = await LoadedTransport(service, traffic); // 割り当てて、搬送元で積み込んだ
        Assert.Equal([(Agv, true)], traffic.TransportHolds);

        await CompleteTransport(service, traffic, id);
        Assert.Equal([(Agv, true), (Agv, false)], traffic.TransportHolds);
    }

    [Fact]
    public async Task AGVが空くのを待っているだけのときは知らせない()
    {
        var (service, _, events) = Setup(A);

        await service.RequestTransportAsync(Order(), None); // AG0001 に割り当てる
        await service.RequestTransportAsync(Order(), None); // AG0001 が空くのを待つ

        Assert.Empty(events.Of<TransportUnassignable>());
    }

    // ---- 受け渡しが終わらない（plan.md ST0003） ----

    [Fact]
    public async Task 受け渡しを始めて決めた時間を過ぎても終わらなければ1回知らせてそのまま待つ()
    {
        var time = new ManualTimeProvider(Now);
        var (service, traffic, events) = Setup(A, time);
        var id = await service.RequestTransportAsync(Order(), None);
        await service.OnAgvArrivedAsync(new AgvArrived(Meta(), Agv, S), None);
        await service.OnCarrierLoweredAsync(new CarrierLowered(Meta(), Agv), None);

        time.Advance(TimeSpan.FromMinutes(5) - TimeSpan.FromSeconds(1));
        Assert.Empty(events.Of<TransferOverdue>());
        time.Advance(TimeSpan.FromSeconds(1));
        time.Advance(TimeSpan.FromMinutes(10));

        var overdue = Assert.Single(events.Of<TransferOverdue>());
        Assert.Equal((id, Agv, "station-1", TransferSide.Load, TimeSpan.FromMinutes(5), "ToolPlanning"), (overdue.Transport, overdue.Agv, overdue.Endpoint, overdue.Side, overdue.Waited, overdue.Requester));
        Assert.Equal($"transport:{id}", overdue.Metadata.CorrelationId);

        await service.ReportTransferCompletedAsync(id, None); // 知らせたあとも、終わればふつうに進める
        Assert.Equal([Agv], traffic.Raises);
    }

    [Fact]
    public async Task 決めた時間のうちに受け渡しを終えれば知らせず次の受け渡しは始めから数え直す()
    {
        var time = new ManualTimeProvider(Now);
        var (service, traffic, events) = Setup(A, time, transferOverdueAfter: TimeSpan.FromMinutes(1));
        var id = await service.RequestTransportAsync(Order(), None);
        await service.OnAgvArrivedAsync(new AgvArrived(Meta(), Agv, S), None);
        await service.OnCarrierLoweredAsync(new CarrierLowered(Meta(), Agv), None);
        time.Advance(TimeSpan.FromSeconds(50));
        await service.ReportTransferCompletedAsync(id, None);
        traffic.SetAgv(S);
        await service.OnCarrierRaisedAsync(new CarrierRaised(Meta(), Agv), None);
        traffic.SetAgv(D, AgvState.Moving);
        await service.OnAgvArrivedAsync(new AgvArrived(Meta(), Agv, D), None);
        await service.OnCarrierLoweredAsync(new CarrierLowered(Meta(), Agv), None);

        time.Advance(TimeSpan.FromSeconds(50));
        Assert.Empty(events.Of<TransferOverdue>());
        time.Advance(TimeSpan.FromSeconds(10));

        var overdue = Assert.Single(events.Of<TransferOverdue>());
        Assert.Equal(("device-1", TransferSide.Unload), (overdue.Endpoint, overdue.Side));
    }

    [Fact]
    public async Task 受け渡しの許可をいま出してよいかを搬送ごとに答える()
    {
        var (service, _, _) = Setup(A);
        var id = await service.RequestTransportAsync(Order(), None);
        Assert.Equal(TransferReadiness.NotTransferring, service.TransferReadinessOf(id)); // まだ搬送元へ向かっている

        await service.OnAgvArrivedAsync(new AgvArrived(Meta(), Agv, S), None);
        await service.OnCarrierLoweredAsync(new CarrierLowered(Meta(), Agv), None);

        Assert.Equal(TransferReadiness.Ready, service.TransferReadinessOf(id));
        Assert.Equal(TransferReadiness.NotTransferring, service.TransferReadinessOf(new TransportId(99)));
    }
}
