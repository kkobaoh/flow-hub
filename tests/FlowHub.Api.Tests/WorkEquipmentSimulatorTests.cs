using FlowHub.Api.Composition;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment;
using FlowHub.Equipment.Contracts;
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
}
