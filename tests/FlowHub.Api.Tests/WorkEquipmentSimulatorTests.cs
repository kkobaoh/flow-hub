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

    private static async Task<(WorkEquipmentSimulator Simulator, IWorkLedger Ledger)> SetupAsync()
    {
        var time = TimeProvider.System;
        var equipment = InMemoryEquipment.Create();
        var panels = new HashSet<PanelId> { new("L1"), new("L2") };
        var settings = InMemoryWorks.Create(equipment);
        await settings.AddLoaderAsync(new LoaderRegistration(Ld1, new PanelId("L1")), new LoaderWorkSetting(WorkForm.Bare, WorkForm.Framed, 2), panels, Token);
        await equipment.AddAsync(new LoaderRegistration(Ld2, new PanelId("L2")), panels, Token);
        var ledger = InMemoryWorks.CreateLedger(settings, new IgnoringPublisher(), time);
        var simulator = new WorkEquipmentSimulator(new SimulatorOptions(), time, NullLogger<WorkEquipmentSimulator>.Instance);
        simulator.Attach(new NoDesk(), ledger, settings, _ => Task.CompletedTask);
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
    public void 入庫の間隔の既定は入庫しない()
    {
        Assert.Equal(TimeSpan.Zero, new SimulatorOptions().WorkEntryInterval);
    }
}
