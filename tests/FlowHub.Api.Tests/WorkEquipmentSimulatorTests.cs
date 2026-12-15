using FlowHub.Api.Composition;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Consumables.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment;
using FlowHub.Equipment.Contracts;
using FlowHub.HostLink.Contracts;
using FlowHub.Map.Contracts;
using FlowHub.Simulator;
using FlowHub.Works;
using FlowHub.Works.Contracts;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace FlowHub.Api.Tests;

/// <summary>ワークを扱う装置とローダーの仮の相手のうち、入庫のテスト（本物のローダーとつながるまで、間隔ごとに「入庫した」を知らせる）。</summary>
public class WorkEquipmentSimulatorTests
{
    private static readonly LoaderSerialNumber Ld1 = new("LD0001");
    private static readonly LoaderSerialNumber Ld2 = new("LD0002"); // 設定がない（登録だけ）

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private sealed class IgnoringPublisher : IEventPublisher
    {
        public Task PublishAsync<TEvent>(TEvent integrationEvent, CancellationToken cancellationToken)
            where TEvent : IIntegrationEvent => Task.CompletedTask;
    }

    private sealed class NoDesk : ITransferDesk
    {
        public Task GrantAsync(string requester, TransferPartner partner, TransportId transport, TransferSide side, TransferContents contents, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<TransferReportResult> ReportTransferCompletedAsync(TransportId transport, TransferSide side, TransferredItems transferred, CancellationToken cancellationToken) =>
            Task.FromResult(TransferReportResult.NotGranted);
    }

    private static async Task<(WorkEquipmentSimulator Simulator, IWorkLedger Ledger)> SetupAsync(TimeProvider? clock = null, Func<CancellationToken, Task>? afterNotified = null)
    {
        var time = clock ?? TimeProvider.System;
        var equipment = InMemoryEquipment.Create();
        var panels = new HashSet<PanelId> { new("L1"), new("L2") };
        var settings = InMemoryWorks.Create(equipment);
        await settings.AddLoaderAsync(new LoaderRegistration(Ld1, new PanelId("L1")), new LoaderWorkSetting(WorkForm.Bare, WorkForm.Framed, 2), panels, Token);
        await equipment.AddAsync(new LoaderRegistration(Ld2, new PanelId("L2")), panels, Token);
        var ledger = InMemoryWorks.CreateLedger(settings, new IgnoringPublisher(), time);
        var simulator = new WorkEquipmentSimulator(new SimulatorOptions(), time, NullLogger<WorkEquipmentSimulator>.Instance);
        simulator.Attach(new NoDesk(), ledger, settings, afterNotified ?? (_ => Task.CompletedTask));
        return (simulator, ledger);
    }

    [Fact]
    public async Task 設定のあるローダーへ置ける数に空きがあるあいだだけ通し番号のIDで入庫する()
    {
        var (simulator, ledger) = await SetupAsync();
        using var _ = simulator;

        var counts = new[] { await simulator.EnterOnceAsync(Token), await simulator.EnterOnceAsync(Token), await simulator.EnterOnceAsync(Token) };

        Assert.Equal([1, 1, 0], counts); // 置ける数は 2。設定のないローダー LD0002 へは入庫しない
        Assert.Equal(["SIM-000001", "SIM-000002"], ledger.Works().Select(w => w.Id.Value));
        Assert.All(ledger.Works(), w => Assert.Equal(new OnLoader(Ld1), w.Location));
    }

    [Fact]
    public async Task 記録にあるIDは飛ばす()
    {
        var (simulator, ledger) = await SetupAsync();
        using var _ = simulator;
        await ledger.ReportEnteredAsync(Ld1, ReadWorkId.Of(new WorkId("SIM-000001")), Token);

        await simulator.EnterOnceAsync(Token);

        Assert.Equal(["SIM-000001", "SIM-000002"], ledger.Works().Select(w => w.Id.Value));
    }

    [Fact]
    public async Task 渡した加工の時間のあとに加工が終わったを知らせ時刻を進めたら知らせ終えるまで待てる()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 9, 9, 0, 0, TimeSpan.Zero));
        var notified = 0;
        var (simulator, _) = await SetupAsync(clock, _ => { Interlocked.Increment(ref notified); return Task.CompletedTask; });
        using var _ = simulator;
        var fr1 = new DeviceSerialNumber("FR0001");
        simulator.UseTimings(device => device == fr1 ? TimeSpan.FromMinutes(5) : TimeSpan.FromMinutes(1), _ => TimeSpan.FromMinutes(1));

        await simulator.RequestProcessingAsync(fr1, new WorkId("W-1"), new DeviceDataName("D"), Token);
        clock.Advance(TimeSpan.FromMinutes(4));
        await simulator.WhenIdleAsync();
        Assert.Equal(0, notified);

        clock.Advance(TimeSpan.FromMinutes(1));
        await simulator.WhenIdleAsync(); // 時刻が来た知らせを、終えるまで待つ
        Assert.Equal(1, notified);
    }

    [Fact]
    public void 入庫の間隔の既定は入庫しない()
    {
        Assert.Equal(TimeSpan.Zero, new SimulatorOptions().WorkEntryInterval);
    }

    /// <summary>ローダー LD0001（置ける数 2）の現場で、入庫の間隔を 10秒にした仮の相手を、そのモードで作る。</summary>
    private static async Task<(WorkEquipmentSimulator Simulator, IWorkLedger Ledger, FakeTimeProvider Clock)> SetupEntriesAsync(HostLinkMode workMode)
    {
        var clock = new FakeTimeProvider(Start);
        var equipment = InMemoryEquipment.Create();
        var settings = InMemoryWorks.Create(equipment);
        await settings.AddLoaderAsync(new LoaderRegistration(Ld1, new PanelId("L1")), new LoaderWorkSetting(WorkForm.Bare, WorkForm.Framed, 2), new HashSet<PanelId> { new("L1") }, Token);
        var ledger = InMemoryWorks.CreateLedger(settings, new IgnoringPublisher(), clock);
        var simulator = new WorkEquipmentSimulator(new SimulatorOptions { WorkEntryInterval = TimeSpan.FromSeconds(10) }, clock, NullLogger<WorkEquipmentSimulator>.Instance) { WorkMode = workMode };
        simulator.Attach(new NoDesk(), ledger, settings, _ => Task.CompletedTask);
        return (simulator, ledger, clock);
    }

    [Fact]
    public async Task インテグレーテッドでは設定の間隔ごとに入庫したを知らせる()
    {
        var (simulator, ledger, clock) = await SetupEntriesAsync(HostLinkMode.Integrated);
        using var _ = simulator;

        Assert.True(simulator.StartEntries());
        clock.Advance(TimeSpan.FromSeconds(10));

        Assert.True(await TestWait.EventuallyAsync(() => ledger.Works().Count == 1), "間隔がたっても、入庫していません。");
    }

    [Theory]
    [InlineData(HostLinkMode.Standard)]
    [InlineData(HostLinkMode.Connected)]
    public async Task 上位と連携しているときは間隔ごとの入庫したを出さない(HostLinkMode workMode)
    {
        var (simulator, ledger, clock) = await SetupEntriesAsync(workMode);
        using var _ = simulator;

        // スタンダードでは捨てられ、コネクテッドでは覚えがたまり続けるので、出さない（入庫は、上位が受ける）
        Assert.False(simulator.StartEntries());
        clock.Advance(TimeSpan.FromSeconds(30));
        await Task.Delay(100, Token);

        Assert.Empty(ledger.Works());
    }

    [Fact]
    public async Task 入庫の間隔が0以下ならインテグレーテッドでも入庫を始めない()
    {
        var (simulator, _) = await SetupAsync();
        using var _d = simulator;

        Assert.False(simulator.StartEntries());
    }

    // ---- 受け渡しの許可と、起動の知らせ ----

    private static readonly DateTimeOffset Start = new(2026, 12, 9, 9, 0, 0, TimeSpan.Zero);
    private static readonly DeviceSerialNumber Fr1 = new("FR0001");
    private static readonly WorkId W1 = new("W-1");
    private static readonly TransportId Transport = new(7);
    private static readonly SimulatorOptions Options = new() { DeviceTransferDelay = TimeSpan.FromSeconds(10), WorkTakeOutDelay = TimeSpan.FromSeconds(30) };

    /// <summary>仮の相手が知らせた受け渡しの完了を覚えておく。</summary>
    private sealed class RecordingDesk : ITransferDesk
    {
        public List<(TransportId Transport, TransferSide Side, TransferredItems Transferred)> Completed { get; } = [];

        public Task GrantAsync(string requester, TransferPartner partner, TransportId transport, TransferSide side, TransferContents contents, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<TransferReportResult> ReportTransferCompletedAsync(TransportId transport, TransferSide side, TransferredItems transferred, CancellationToken cancellationToken)
        {
            lock (Completed)
            {
                Completed.Add((transport, side, transferred));
            }

            return Task.FromResult(TransferReportResult.Delivered);
        }
    }

    /// <summary>
    /// 手で進める時計で、仮の相手を用意する。ワークを扱う装置 FR0001、設定のあるローダー LD0001、設定のないローダー LD0002。
    /// 後始末が呼ばれるたびに、そのときの「受け入れできる」の知らせの数を覚える（完了のあとの後始末より、あとに知らせることを確かめるため）。
    /// </summary>
    private static async Task<(WorkEquipmentSimulator Simulator, IWorkLedger Ledger, RecordingDesk Desk, FakeTimeProvider Clock, List<int> AcceptancesAtAfterNotified)> SetupTransfersAsync()
    {
        var clock = new FakeTimeProvider(Start);
        var equipment = InMemoryEquipment.Create();
        var panels = new HashSet<PanelId> { new("L1"), new("L2"), new("D1") };
        var settings = InMemoryWorks.Create(equipment);
        await settings.AddLoaderAsync(new LoaderRegistration(Ld1, new PanelId("L1")), new LoaderWorkSetting(WorkForm.Bare, WorkForm.Framed, 2), panels, Token);
        await equipment.AddAsync(new LoaderRegistration(Ld2, new PanelId("L2")), panels, Token);
        await equipment.AddAsync(new DeviceRegistration(Fr1, new PanelId("D1"), new DeviceKind("FR")), panels, Token);
        Assert.Equal(WorkSettingChangeResult.Saved, await settings.AddDeviceSettingAsync(new DeviceWorkSetting(Fr1, WorkForm.Bare, WorkForm.Framed, 1), Token));
        var ledger = InMemoryWorks.CreateLedger(settings, new IgnoringPublisher(), clock);
        var desk = new RecordingDesk();
        var acceptances = new List<int>();
        var simulator = new WorkEquipmentSimulator(Options, clock, NullLogger<WorkEquipmentSimulator>.Instance);
        simulator.Attach(desk, ledger, settings, _ =>
        {
            lock (acceptances)
            {
                acceptances.Add(ledger.Acceptances().Count);
            }

            return Task.CompletedTask;
        });
        return (simulator, ledger, desk, clock, acceptances);
    }

    private static async Task AdvanceAsync(WorkEquipmentSimulator simulator, FakeTimeProvider clock, TimeSpan by)
    {
        clock.Advance(by);
        await simulator.WhenIdleAsync();
    }

    [Fact]
    public async Task 装置で積む許可には受け渡しの待ち時間のあとに完了を知らせ後始末のあとにその装置が受け入れできると知らせる()
    {
        var (simulator, ledger, desk, clock, acceptancesAtAfterNotified) = await SetupTransfersAsync();
        using var _ = simulator;

        await simulator.GrantTransferAsync(TransferPartner.Device(Fr1), Transport, TransferSide.Load, new WorkTransferContents(W1), Token);
        await AdvanceAsync(simulator, clock, TimeSpan.FromSeconds(9));
        Assert.Empty(desk.Completed);

        await AdvanceAsync(simulator, clock, TimeSpan.FromSeconds(1));

        Assert.Equal([(Transport, TransferSide.Load, new WorkTransferred(W1))], desk.Completed);
        Assert.Equal([WorkAcceptor.Device(Fr1)], ledger.Acceptances().Select(a => a.Acceptor)); // ワークを運び出したので、次を受け入れられる
        Assert.Equal([0, 1], acceptancesAtAfterNotified); // 完了のイベントを届け終えてから「受け入れできる」を知らせ、そのあとにも後始末を呼ぶ
    }

    [Fact]
    public async Task 装置に降ろす許可には完了だけを知らせ受け入れできるとは知らせない()
    {
        var (simulator, ledger, desk, clock, _) = await SetupTransfersAsync();
        using var disposing = simulator;

        await simulator.GrantTransferAsync(TransferPartner.Device(Fr1), Transport, TransferSide.Unload, new WorkTransferContents(W1), Token);
        await AdvanceAsync(simulator, clock, TimeSpan.FromSeconds(10));

        Assert.Equal([(Transport, TransferSide.Unload, new WorkTransferred(W1))], desk.Completed);
        Assert.Empty(ledger.Acceptances());
    }

    [Fact]
    public async Task ローダーに降ろす許可には完了を知らせ取り出す待ち時間のあとに取り出されたと出庫を受け入れできるを知らせる()
    {
        var (simulator, ledger, desk, clock, _) = await SetupTransfersAsync();
        using var disposing = simulator;
        await ledger.ReportEnteredAsync(Ld1, ReadWorkId.Of(W1), Token); // 出庫したワークが、ローダーの上にある

        await simulator.GrantTransferAsync(TransferPartner.Loader(Ld1), Transport, TransferSide.Unload, new WorkTransferContents(W1), Token);
        await AdvanceAsync(simulator, clock, TimeSpan.FromSeconds(10));
        Assert.Equal([(Transport, TransferSide.Unload, new WorkTransferred(W1))], desk.Completed);

        await AdvanceAsync(simulator, clock, TimeSpan.FromSeconds(29));
        Assert.Single(ledger.Works()); // まだ取り出していない
        Assert.Empty(ledger.Acceptances());

        await AdvanceAsync(simulator, clock, TimeSpan.FromSeconds(1));

        Assert.Empty(ledger.Works()); // 取り出された
        Assert.Equal([WorkAcceptor.Loader(Ld1)], ledger.Acceptances().Select(a => a.Acceptor));
    }

    [Fact]
    public async Task ローダーから積む許可には完了だけを知らせ取り出されたとは知らせない()
    {
        var (simulator, ledger, desk, clock, _) = await SetupTransfersAsync();
        using var disposing = simulator;
        await ledger.ReportEnteredAsync(Ld1, ReadWorkId.Of(W1), Token);

        await simulator.GrantTransferAsync(TransferPartner.Loader(Ld1), Transport, TransferSide.Load, new WorkTransferContents(W1), Token);
        await AdvanceAsync(simulator, clock, TimeSpan.FromSeconds(10));
        await AdvanceAsync(simulator, clock, TimeSpan.FromSeconds(30));

        Assert.Equal([(Transport, TransferSide.Load, new WorkTransferred(W1))], desk.Completed);
        Assert.Single(ledger.Works());
        Assert.Empty(ledger.Acceptances());
    }

    [Fact]
    public async Task ワークの受け渡しでない中身の許可は呼び出しの誤りにする()
    {
        var (simulator, _, desk, clock, _) = await SetupTransfersAsync();
        using var disposing = simulator;

        Assert.Throws<ArgumentException>(() =>
        {
            _ = simulator.GrantTransferAsync(TransferPartner.Device(Fr1), Transport, TransferSide.Load, new StationTransferContents([new ConsumableId("C-1")]), Token);
        });
        await AdvanceAsync(simulator, clock, TimeSpan.FromSeconds(10));

        Assert.Empty(desk.Completed);
    }

    /// <summary>上位との連携へ渡した、装置とローダーの知らせを覚えておく。</summary>
    private sealed class RecordingSignals : FlowHub.HostLink.Contracts.IHostEquipmentSignals
    {
        public List<string> Received { get; } = [];

        private Task<FlowHub.HostLink.Contracts.HostSignalResult> Record(string signal)
        {
            lock (Received)
            {
                Received.Add(signal);
            }

            return Task.FromResult(FlowHub.HostLink.Contracts.HostSignalResult.Recorded);
        }

        public Task<FlowHub.HostLink.Contracts.HostSignalResult> ReportDeviceAcceptingAsync(DeviceSerialNumber device, CancellationToken cancellationToken) => Record($"accepting {device}");

        public Task<FlowHub.HostLink.Contracts.HostSignalResult> ReportProcessingFinishedAsync(DeviceSerialNumber device, WorkId work, CancellationToken cancellationToken) => Record($"finished {device} {work}");

        public Task<FlowHub.HostLink.Contracts.HostSignalResult> ReportLoaderAcceptingAsync(LoaderSerialNumber loader, CancellationToken cancellationToken) => Record($"accepting {loader}");

        public Task<FlowHub.HostLink.Contracts.HostSignalResult> ReportEnteredAsync(LoaderSerialNumber loader, ReadWorkId read, CancellationToken cancellationToken) => Record($"entered {loader}");

        public Task<FlowHub.HostLink.Contracts.HostSignalResult> ReportTakenOutAsync(LoaderSerialNumber loader, WorkId work, CancellationToken cancellationToken) => Record($"takenOut {loader} {work}");
    }

    [Theory]
    [InlineData(HostLinkMode.Integrated)]
    [InlineData(HostLinkMode.Connected)]
    public async Task 上位が加工を頼む現場では降ろし終えた装置が加工の時間のあとに加工が終わったを知らせる(HostLinkMode workMode)
    {
        var (_, ledger, desk, clock, _) = await SetupTransfersAsync();
        var settings = InMemoryWorks.Create(InMemoryEquipment.Create());
        var signals = new RecordingSignals();
        using var simulator = new WorkEquipmentSimulator(Options, clock, NullLogger<WorkEquipmentSimulator>.Instance) { WorkMode = workMode };
        simulator.Attach(desk, new WorkSignalsLeftToHost(ledger, signals), settings, _ => Task.CompletedTask);

        await simulator.GrantTransferAsync(TransferPartner.Device(Fr1), Transport, TransferSide.Unload, new WorkTransferContents(W1), Token);
        await AdvanceAsync(simulator, clock, TimeSpan.FromSeconds(10)); // 降ろし終えた
        await AdvanceAsync(simulator, clock, new SimulatorOptions().WorkProcessingDelay - TimeSpan.FromSeconds(1));
        Assert.Empty(signals.Received);

        await AdvanceAsync(simulator, clock, TimeSpan.FromSeconds(1));

        // このシステムが加工を頼む現場（インテグレーテッド）では、加工のリクエストを受けるまで、加工を始めない
        string[] expected = workMode == HostLinkMode.Connected ? ["finished FR0001 W-1"] : [];
        Assert.Equal(expected, signals.Received);
        Assert.Empty(ledger.Works()); // 上位と連携する現場では、装置の知らせで、ワークの記録を変えない
    }

    [Fact]
    public async Task 起動の知らせではワークを扱う装置が受け入れできると設定のあるローダーが出庫を受け入れできるを知らせる()
    {
        var (simulator, ledger, _, _, _) = await SetupTransfersAsync();
        using var disposing = simulator;

        await simulator.AnnounceReadyAsync(Token);
        await simulator.AnnounceReadyAsync(Token); // 重なっても、1回とみなされる

        // 設定のないローダー LD0002 は知らせない
        Assert.Equal([WorkAcceptor.Device(Fr1), WorkAcceptor.Loader(Ld1)], ledger.Acceptances().Select(a => a.Acceptor));
    }
}
