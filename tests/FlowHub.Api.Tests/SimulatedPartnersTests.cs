using FlowHub.Api.Composition;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Consumables.Application;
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

/// <summary>仮の相手の組（本物の通信ができるまで、装置・ステーション・上位システム・ワークの装置とローダーの代わりをするもの）のテスト。</summary>
public class SimulatedPartnersTests
{
    private static readonly DeviceSerialNumber Device = new("DC0001");
    private static readonly TransportId Transport = new(7);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>受け渡しの完了を覚えておく窓口。</summary>
    private sealed class RecordingDesk : ITransferDesk
    {
        public List<(TransportId Transport, TransferSide Side, TransferredItems Transferred)> Completed { get; } = [];

        public Task GrantAsync(string requester, TransferPartner partner, TransportId transport, TransferSide side, TransferContents contents, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<TransferReportResult> ReportTransferCompletedAsync(TransportId transport, TransferSide side, TransferredItems transferred, CancellationToken cancellationToken)
        {
            Completed.Add((transport, side, transferred));
            return Task.FromResult(TransferReportResult.NotGranted);
        }
    }

    /// <summary>消耗品の管理を作るためだけの、使わないポート。</summary>
    private sealed class Unused : IDispatchingService, IStationGateway, IUpstreamGateway, IEventPublisher
    {
        public Task NotifyEmptyPlatesShortAsync(StationSerialNumber station, PlateTypeId plateType, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<ConsumableId>> PickAsync(StationSerialNumber station, StationPickOrder order, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task RequestPlatesAsync(StationSerialNumber station, IReadOnlyList<PlateOrder> orders, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<TravelDistance> EstimateDistanceAsync(DistanceStart from, PanelId destination, CancellationToken cancellationToken) => throw new NotSupportedException();

        public bool IsRunning => true;

        public TransferReadiness TransferReadinessOf(TransportId id) => TransferReadiness.Ready;

        public Task<TransportCancelResult> CancelAsync(TransportId id, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<AgvTransportRequestResult> RequestTransportFromAgvAsync(AgvTransportOrder order, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<TransportId> RequestTransportAsync(TransportOrder order, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<bool> CancelTransportAsync(TransportId id, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<TransferCompletionResult> ReportTransferCompletedAsync(TransportId id, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task RequestShipmentAsync(StationSerialNumber station, ConsumableId consumable, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task RequestReplenishmentAsync(VarietyId variety, int quantity, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task NotifySetupErrorAsync(DeviceSerialNumber device, VarietyId variety, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task PublishAsync<TEvent>(TEvent integrationEvent, CancellationToken cancellationToken)
            where TEvent : IIntegrationEvent => Task.CompletedTask;
    }

    [Fact]
    public void ステーションと上位システムは消耗品のシミュレーターにし加工のリクエストはワークの仮の相手にする()
    {
        using var partners = SimulatedPartners.Create(new SimulatorOptions(), TimeProvider.System, NullLoggerFactory.Instance, HostLinkMode.Integrated);

        Assert.IsType<EquipmentSimulator>(partners.Stations);
        Assert.Same(partners.Stations, partners.Upstream);
        Assert.IsType<WorkEquipmentSimulator>(partners.WorkProcessing);
        Assert.IsType<TransferGatewayRouter>(partners.Transfers);
    }

    [Fact]
    public async Task ワークの受け渡しの許可は待ち時間のあとに窓口へ完了を知らせ時刻を進めたら知らせ終えるまで待てる()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 10, 9, 0, 0, TimeSpan.Zero));
        var options = new SimulatorOptions { DeviceTransferDelay = TimeSpan.FromSeconds(10) };
        using var partners = SimulatedPartners.Create(options, clock, NullLoggerFactory.Instance, HostLinkMode.Integrated);
        var unused = new Unused();
        var desk = new RecordingDesk();
        using var consumables = new ConsumablesService(unused, desk, unused, unused, unused, clock);
        var settings = InMemoryWorks.Create(InMemoryEquipment.Create());
        var ledger = InMemoryWorks.CreateLedger(settings, unused, clock);
        var afterWork = 0;
        partners.Attach(new ExternalPartnerTargets(consumables, desk, ledger, settings, _ =>
        {
            Interlocked.Increment(ref afterWork);
            return Task.CompletedTask;
        }));

        await partners.Transfers.GrantTransferAsync(TransferPartner.Device(Device), Transport, TransferSide.Unload, new WorkTransferContents(new WorkId("W-1")), Token);
        clock.Advance(TimeSpan.FromSeconds(9));
        await partners.WhenIdleAsync();
        var before = desk.Completed.Count;
        clock.Advance(TimeSpan.FromSeconds(1));
        await partners.WhenIdleAsync();

        Assert.Equal(0, before);
        Assert.Equal([(Transport, TransferSide.Unload, (TransferredItems)new WorkTransferred(new WorkId("W-1")))], desk.Completed);
        Assert.True(afterWork > 0); // 知らせたあとに、組み立ての後始末を呼ぶ
    }

    [Fact]
    public void ワークの装置とローダーの時間を頼まれるたびに決める関数にできる()
    {
        using var partners = SimulatedPartners.Create(new SimulatorOptions(), TimeProvider.System, NullLoggerFactory.Instance, HostLinkMode.Integrated);

        partners.UseWorkEquipmentTimings(_ => TimeSpan.FromMinutes(1), _ => TimeSpan.FromMinutes(2));

        Assert.Throws<ArgumentNullException>(() => partners.UseWorkEquipmentTimings(null!, _ => TimeSpan.Zero));
    }
}
