using FlowHub.Dispatching.Application;
using FlowHub.Dispatching.Contracts;
using FlowHub.Map;
using FlowHub.Map.Contracts;
using FlowHub.Traffic.Contracts;
using Microsoft.Extensions.Time.Testing;
using static FlowHub.Dispatching.Tests.DispatchingServiceFixture;

namespace FlowHub.Dispatching.Tests;

/// <summary>配車の窓口のテスト：運転状態（停止とスタート）と、今の決まりに合わないマップ。</summary>
public class DispatchingOperationTests
{
    // ---- 運転状態 ----

    /// <summary>停止にしたときに待機パネルへ向かわせた移動を除いた移動。</summary>
    private static (AgvSerialNumber Agv, PanelId To, string CorrelationId)[] NonParkingMoves(FakeTraffic traffic) =>
        traffic.Moves.Where(m => !m.CorrelationId.StartsWith("park:", StringComparison.Ordinal)).ToArray();

    [Fact]
    public async Task 停止中は搬送を割り当てずスタートしたら割り当てる()
    {
        var (service, traffic, _) = await Setup(A);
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
        var (service, traffic, _) = await Setup(A);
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
        var (service, traffic, _) = await Setup(A);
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
        var (service, traffic, _) = await Setup(A);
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
        var (service, traffic, _) = await Setup(A);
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
        var (service, traffic, _) = await Setup(A);

        await service.StopAsync(None);
        await service.StartAsync(None);

        Assert.Equal([false, true], traffic.EvacuationChanges);
    }

    [Fact]
    public async Task スタートしたら運転を始めたことを知らせ同じ状態への切り替えは何もしない()
    {
        var (service, traffic, events) = await Setup(A);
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

    // ---- 今の決まりに合わないマップ ----

    /// <summary>今の版が、今の検証の決まりに合わないところを持つマップ置き場（起動のときに読み直した、前の版）。</summary>
    private sealed class OutdatedMapStore(IMapStore inner) : IMapStore
    {
        public IReadOnlyList<MapValidationError> CurrentProblems { get; set; } = [new MapValidationError(default, "待機パネル B に、つながりが2本あります。")];

        public CurrentMap Current => inner.Current;

        public int CurrentVersion => inner.CurrentVersion;

        public CarrierHeightState CarrierHeightOf(PanelId panel) => inner.CarrierHeightOf(panel);

        public Task<CarrierHeightSaveResult> SetCarrierHeightAsync(PanelId panel, int heightMm, DateTimeOffset setAt, CancellationToken cancellationToken) =>
            inner.SetCarrierHeightAsync(panel, heightMm, setAt, cancellationToken);
    }

    [Fact]
    public async Task 今の版が今の検証の決まりに合わないあいだは運転をスタートさせず直して公開し直したらスタートできる()
    {
        var traffic = new FakeTraffic();
        traffic.SetAgv(A);
        var map = new OutdatedMapStore(MapStore());
        var events = new RecordingPublisher();
        using var service = new DispatchingService(traffic, map, events, new FakeTimeProvider(Now));
        await service.StopAsync(None);

        Assert.Equal(OperationStartResult.MapNeedsRepublish, await service.StartAsync(None));
        Assert.False(service.IsRunning);
        Assert.Empty(events.Of<OperationStarted>());

        map.CurrentProblems = []; // 直して公開し直した
        Assert.Equal(OperationStartResult.Accepted, await service.StartAsync(None));
        Assert.True(service.IsRunning);
    }

    // ---- マップを公開する前のスタート ----

    /// <summary>まだマップを公開していないマップ置き場。</summary>
    private sealed class UnpublishedMapStore : IMapStore
    {
        public IReadOnlyList<MapValidationError> CurrentProblems => [];

        public CurrentMap Current => CurrentMap.NotPublished;

        public int CurrentVersion => 0;

        public CarrierHeightState CarrierHeightOf(PanelId panel) => throw new NotSupportedException("マップがありません。");

        public Task<CarrierHeightSaveResult> SetCarrierHeightAsync(PanelId panel, int heightMm, DateTimeOffset setAt, CancellationToken cancellationToken) =>
            Task.FromResult(CarrierHeightSaveResult.NoMap);
    }

    [Fact]
    public async Task マップを公開する前は運転をスタートさせず状態を変えない()
    {
        var traffic = new FakeTraffic();
        var events = new RecordingPublisher();
        using var service = new DispatchingService(traffic, new UnpublishedMapStore(), events, new FakeTimeProvider(Now));
        await service.StopAsync(None);
        var evacuationChanges = traffic.EvacuationChanges.Count;

        Assert.Equal(OperationStartResult.MapNotPublished, await service.StartAsync(None));
        Assert.False(service.IsRunning);
        Assert.Empty(events.Of<OperationStarted>());
        Assert.Equal(evacuationChanges, traffic.EvacuationChanges.Count); // どかす動きも止めたまま
    }

    // ---- 停止中のマップの公開 ----

    [Fact]
    public async Task 停止中にマップを公開しているあいだはスタートを断る()
    {
        var (service, _, events) = await Setup(A);
        await service.StopAsync(None);
        var publishing = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var publication = service.PublishMapWhileStoppedAsync(() => publishing.Task, "running", None); // 公開の処理が終わるのを待っている

        var result = await service.StartAsync(None);

        Assert.Equal(OperationStartResult.MapPublishing, result);
        Assert.False(service.IsRunning);
        Assert.Empty(events.Of<OperationStarted>());
        publishing.SetResult("published");
        Assert.Equal("published", await publication);
    }

    [Fact]
    public async Task マップの公開が終わればスタートを受ける()
    {
        var (service, _, events) = await Setup(A);
        await service.StopAsync(None);
        var publishing = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var publication = service.PublishMapWhileStoppedAsync(() => publishing.Task, "running", None);
        publishing.SetResult("published");
        await publication;

        var result = await service.StartAsync(None);

        Assert.Equal(OperationStartResult.Accepted, result);
        Assert.True(service.IsRunning);
        Assert.Single(events.Of<OperationStarted>());
    }

    [Fact]
    public async Task マップの公開が失敗で終わってもスタートを受ける()
    {
        var (service, _, _) = await Setup(A);
        await service.StopAsync(None);

        await Assert.ThrowsAsync<IOException>(() => service.PublishMapWhileStoppedAsync<string>(() => throw new IOException("公開できません。"), "running", None));

        Assert.Equal(OperationStartResult.Accepted, await service.StartAsync(None));
    }

    [Fact]
    public async Task 運転中はマップの公開を断り公開の処理を呼ばない()
    {
        var (service, _, _) = await Setup(A);
        var called = false;

        var result = await service.PublishMapWhileStoppedAsync(
            () =>
            {
                called = true;
                return Task.FromResult("published");
            },
            "running",
            None);

        Assert.Equal("running", result);
        Assert.False(called);
        Assert.True(service.IsRunning);
    }
}
