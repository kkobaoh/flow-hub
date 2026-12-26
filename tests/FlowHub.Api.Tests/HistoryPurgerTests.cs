using FlowHub.Identity.Contracts;
using FlowHub.Map.Contracts;
using FlowHub.Api.Composition;
using FlowHub.BuildingBlocks;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Consumables.Application;
using FlowHub.Consumables.Contracts;
using FlowHub.Notifications;
using FlowHub.Notifications.Contracts;
using FlowHub.Dispatching.Contracts;
using Microsoft.Extensions.Logging.Abstractions;
using FlowHub.Equipment.Contracts;
using Microsoft.Extensions.Time.Testing;

namespace FlowHub.Api.Tests;

/// <summary>
/// 消耗品のこれまでの動きの古い記録を、起動したときと1日に1回消すテスト。
/// </summary>
public class HistoryPurgerTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 18, 9, 0, 0, TimeSpan.Zero);
    private static readonly ConsumableId C1 = new("C-1");

    private sealed class MemoryHistory : IConsumableHistoryStore
    {
        public List<ConsumableHistoryEntry> Entries { get; } = [];

        public void Append(IReadOnlyList<ConsumableHistoryEntry> entries) => Entries.AddRange(entries);

        public ConsumableHistoryPage Read(ConsumableId consumable, int skip, int take) => throw new NotSupportedException();

        public void DeleteOlderThan(DateTimeOffset cutoff)
        {
            if (Broken)
            {
                throw new InvalidOperationException("DB が使えない");
            }

            Entries.RemoveAll(e => e.At < cutoff);
        }

        /// <summary>消すのに失敗するようにする。</summary>
        public bool Broken { get; set; }
    }

    private sealed class Unused : IDispatchingService, ITransferDesk, IStationGateway, IUpstreamGateway, IEventPublisher
    {
        public Task GrantAsync(string requester, TransferPartner partner, TransportId transport, TransferSide side, TransferContents contents, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<TransferReportResult> ReportTransferCompletedAsync(TransportId transport, TransferSide side, TransferredItems transferred, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<ConsumableId>> PickAsync(StationSerialNumber station, StationPickOrder order, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ConsumableId>>([]);

        public Task RequestPlatesAsync(StationSerialNumber station, IReadOnlyList<PlateOrder> orders, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<TravelDistance> EstimateDistanceAsync(DistanceStart from, PanelId destination, CancellationToken cancellationToken) =>
            Task.FromResult(TravelDistance.Unreachable);

        public bool IsRunning => true;

        public TransferReadiness TransferReadinessOf(TransportId id) => TransferReadiness.Ready;

        public Task<TransportCancelResult> CancelAsync(TransportId id, TransportCancelScope scope, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<AgvTransportRequestResult> RequestTransportFromAgvAsync(AgvTransportOrder order, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<TransportId> RequestTransportAsync(TransportOrder order, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<TransferCompletionResult> ReportTransferCompletedAsync(TransportId id, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task GrantTransferAsync(DeviceSerialNumber device, TransportId transport, TransferSide side, IReadOnlyList<CargoSlot> cargo, CancellationToken cancellationToken) =>
            throw new NotSupportedException();


        public Task RequestShipmentAsync(StationSerialNumber station, ConsumableId consumable, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task RequestReplenishmentAsync(VarietyId variety, int quantity, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task NotifySetupErrorAsync(DeviceSerialNumber device, VarietyId variety, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task PublishAsync<TEvent>(TEvent integrationEvent, CancellationToken cancellationToken)
            where TEvent : IIntegrationEvent => throw new NotSupportedException();
    }

    private sealed class MemoryOperations : IOperationLog
    {
        public List<DateTimeOffset> Purged { get; } = [];

        public Task AddAsync(OperationRecord record, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<OperationPage> FindAsync(OperationQuery query, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task PurgeAsync(DateTimeOffset before, CancellationToken cancellationToken)
        {
            Purged.Add(before);
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task 消耗品の記録を消せなくても操作の記録は1日ごとに消す()
    {
        var clock = new FakeTimeProvider(Start);
        var history = new MemoryHistory();
        var unused = new Unused();
        using var consumables = new ConsumablesService(unused, unused, unused, unused, unused, clock, history: history);
        var operations = new MemoryOperations();
        using var purger = new HistoryPurger(consumables, TimeSpan.FromDays(2), operations, TimeSpan.FromDays(365), clock, NullLogger.Instance, InMemoryNotices.Create(clock), _ => Task.CompletedTask);

        await purger.PurgeOperationsAsync(TestContext.Current.CancellationToken);
        history.Broken = true;
        clock.Advance(TimeSpan.FromDays(1));

        Assert.Equal([Start.AddDays(-365), Start.AddDays(-364)], operations.Purged);
    }

    private static ConsumableHistoryEntry At(DateTimeOffset at) => new(C1, at, new CheckResolved());

    [Fact]
    public void 起動したときに消しそのあと1日ごとに残す期間より古い記録を消す()
    {
        var clock = new FakeTimeProvider(Start);
        var history = new MemoryHistory();
        history.Append([At(Start.AddDays(-5)), At(Start.AddHours(-36)), At(Start)]);
        var unused = new Unused();
        using var consumables = new ConsumablesService(unused, unused, unused, unused, unused, clock, history: history);

        using var purger = new HistoryPurger(consumables, TimeSpan.FromDays(2), new MemoryOperations(), TimeSpan.FromDays(365), clock, NullLogger.Instance, InMemoryNotices.Create(clock), _ => Task.CompletedTask);
        var afterStart = history.Entries.Select(e => e.At).ToArray();
        clock.Advance(TimeSpan.FromHours(23));
        var beforeADay = history.Entries.Select(e => e.At).ToArray();
        clock.Advance(TimeSpan.FromHours(1));
        var afterADay = history.Entries.Select(e => e.At).ToArray();

        Assert.Equal([Start.AddHours(-36), Start], afterStart); // 5日前は消える
        Assert.Equal(afterStart, beforeADay); // 1日たつまでは消さない
        Assert.Equal([Start], afterADay); // 1日たったら、そのときから2日より古いもの（36時間前のもの）を消す
    }

    [Fact]
    public async Task 古い記録を消せなかったら消耗品の閲覧の人に画面で知らせて次の回にまた試す()
    {
        var clock = new FakeTimeProvider(Start);
        var history = new MemoryHistory();
        var unused = new Unused();
        using var consumables = new ConsumablesService(unused, unused, unused, unused, unused, clock, history: history);
        var notices = InMemoryNotices.Create(clock);
        var afterWork = 0;
        using var purger = new HistoryPurger(consumables, TimeSpan.FromDays(2), new MemoryOperations(), TimeSpan.FromDays(365), clock, NullLogger.Instance, notices, _ => { afterWork++; return Task.CompletedTask; });

        history.Broken = true;
        await purger.PurgeOnTimerAsync();

        var notice = Assert.Single(notices.Recent);
        Assert.Equal("古い記録を消せませんでした", notice.Title.Japanese);
        Assert.Equal(NoticeAudience.WithPermission(PermissionName.ViewConsumables), notice.Audience); // 消耗品のこれまでの動きなので、消耗品の閲覧の人へ（2026-12-16）
        Assert.Equal(1, afterWork); // 画面へ送る
    }
}
