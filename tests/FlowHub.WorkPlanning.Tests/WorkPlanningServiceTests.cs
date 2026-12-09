using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment;
using FlowHub.Equipment.Contracts;
using FlowHub.Map.Contracts;
using FlowHub.Traffic.Contracts;
using FlowHub.WorkPlanning.Application;
using FlowHub.WorkPlanning.Contracts;
using FlowHub.Works;
using FlowHub.Works.Contracts;

namespace FlowHub.WorkPlanning.Tests;

/// <summary>
/// ワークの搬送計画を配車につなぐテスト。選んだら、先に知らせを予約してから配車に頼む（予約は DB に残さない）。
/// </summary>
public class WorkPlanningServiceTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 9, 9, 0, 0, TimeSpan.Zero);
    private static readonly LoaderSerialNumber Ld1 = new("LD0001");
    private static readonly DeviceSerialNumber Fr1 = new("FR0001"); // そのまま → フレーム
    private static readonly DeviceSerialNumber Dc1 = new("DC0001"); // フレーム → フレーム
    private static readonly WorkId W1 = new("W-1");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private sealed class ManualTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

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
    }

    /// <summary>頼まれた搬送を覚える配車。距離は、載せていなければ 1000 mm、null なら行けない。</summary>
    private sealed class FakeDispatching : IDispatchingService
    {
        private long _nextId = 1;

        public Dictionary<PanelId, int?> DistancesTo { get; } = [];

        public bool IsRunning { get; set; } = true;

        public bool FailRequests { get; set; }

        public List<(TransportId Id, TransportOrder Order)> Orders { get; } = [];

        public Task<TravelDistance> EstimateDistanceAsync(DistanceStart from, PanelId destination, CarrierTypeId carrier, CancellationToken cancellationToken)
        {
            var distance = DistancesTo.TryGetValue(destination, out var known) ? known : 1000;
            return Task.FromResult(distance is { } mm ? TravelDistance.Of(mm) : TravelDistance.Unreachable);
        }

        public Task<TransportId> RequestTransportAsync(TransportOrder order, CancellationToken cancellationToken)
        {
            if (FailRequests)
            {
                throw new IOException("配車に頼めません。");
            }

            var id = new TransportId(_nextId++);
            Orders.Add((id, order));
            return Task.FromResult(id);
        }

        public Task<TransportId> RequestTransportFromAgvAsync(AgvTransportOrder order, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<bool> CancelTransportAsync(TransportId id, CancellationToken cancellationToken) => throw new NotSupportedException();

        public List<TransportId> Canceled { get; } = [];

        public Task<TransportCancelResult> CancelAsync(TransportId id, CancellationToken cancellationToken)
        {
            Canceled.Add(id);
            return Task.FromResult(TransportCancelResult.Canceled);
        }

        public TransferReadiness TransferReadinessOf(TransportId id) => throw new NotSupportedException();

        public Task ReportTransferCompletedAsync(TransportId id, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed record Fixture(WorkPlanningService Service, IWorkLedger Ledger, IWorkSettings Settings, FakeDispatching Dispatching, RecordingPublisher Events, ManualTimeProvider Time);

    /// <summary>
    /// ローダー LD0001（受け渡しパネル L1。そのままで入庫、フレームで出庫）、装置 FR0001（P1）と DC0001（P2）、レシピ R1（FR0001 → DC0001）。
    /// ワーク W-1 を入庫し、R1 を指定した（そのままの形。運ぶ先の候補は FR0001）。キャリアの種類は、そのまま bare-carrier、フレーム frame-carrier。
    /// </summary>
    private static async Task<Fixture> SetupAsync(bool carriers = true)
    {
        var time = new ManualTimeProvider(Start);
        var equipment = InMemoryEquipment.Create();
        var panels = new HashSet<PanelId> { new("P1"), new("P2"), new("L1") };
        await equipment.AddAsync(new DeviceRegistration(Fr1, new PanelId("P1"), new DeviceKind("FR")), panels, Token);
        await equipment.AddAsync(new DeviceRegistration(Dc1, new PanelId("P2"), new DeviceKind("DC")), panels, Token);
        var settings = InMemoryWorks.Create(equipment);
        await settings.AddDeviceSettingAsync(new DeviceWorkSetting(Fr1, WorkForm.Bare, WorkForm.Framed, 1), Token);
        await settings.AddDeviceSettingAsync(new DeviceWorkSetting(Dc1, WorkForm.Framed, WorkForm.Framed, 1), Token);
        await settings.AddLoaderAsync(new LoaderRegistration(Ld1, new PanelId("L1")), new LoaderWorkSetting(WorkForm.Bare, WorkForm.Framed, 2), panels, Token);
        await settings.AddRecipeAsync(new Recipe(new RecipeId("R1"), [Step(Fr1), Step(Dc1)]), Token);
        await settings.AddSizeAsync(new WorkSizeId("12インチ"), Token);
        if (carriers)
        {
            await settings.SetCarrierAsync(WorkForm.Bare, new CarrierTypeId("bare-carrier"), Token);
            await settings.SetCarrierAsync(WorkForm.Framed, new CarrierTypeId("frame-carrier"), Token);
        }

        var events = new RecordingPublisher();
        var ledger = InMemoryWorks.CreateLedger(settings, events, time);
        await ledger.ReportEnteredAsync(Ld1, ReadWorkId.Of(W1), Token);
        await ledger.DesignateAsync(W1, new RecipeId("R1"), new WorkSizeId("12インチ"), WorkPriority.Rank(2), Token);
        var dispatching = new FakeDispatching();
        var service = new WorkPlanningService(ledger, settings, equipment, dispatching, events, time);
        return new Fixture(service, ledger, settings, dispatching, events, time);
    }

    private static RecipeStep Step(DeviceSerialNumber device) => new([new RecipeStepDevice(device, new DeviceDataName("d"))]);

    [Fact]
    public async Task 受け入れできる装置へ知らせを予約してから搬送を頼む()
    {
        var f = await SetupAsync();
        f.Time.Now = Start.AddMinutes(5);
        await f.Ledger.ReportDeviceAcceptingAsync(Fr1, Token);

        await f.Service.ReplanAsync(Token);

        var (id, order) = Assert.Single(f.Dispatching.Orders);
        Assert.Equal(WorkTransports.Requester, order.Requester);
        Assert.Equal(["W-1"], order.CargoRefs);
        Assert.Equal((new PanelId("L1"), "loader:LD0001"), (order.SourcePanel, order.SourceEndpoint));
        Assert.Equal((new PanelId("P1"), "device:FR0001"), (order.DestinationPanel, order.DestinationEndpoint));
        Assert.Equal(new CarrierTypeId("bare-carrier"), order.Carrier);
        Assert.Equal(TransportPriority.Rank(2), order.Priority);
        Assert.Equal(Start, order.NeededBy); // 指定した時刻（待ち始めた時刻）のほうが早い
        Assert.Equal([new WorkReservation(W1, WorkAcceptor.Device(Fr1))], f.Ledger.Reservations());
        var requested = Assert.Single(f.Events.Published.OfType<WorkTransportRequested>());
        Assert.Equal((W1, id), (requested.Work, requested.Transport));
    }

    [Fact]
    public async Task 選び直しても頼んだワークを二重に頼まない()
    {
        var f = await SetupAsync();
        await f.Ledger.ReportDeviceAcceptingAsync(Fr1, Token);

        await f.Service.ReplanAsync(Token);
        await f.Service.ReplanAsync(Token);

        Assert.Single(f.Dispatching.Orders);
    }

    [Fact]
    public async Task 受け入れできる知らせがなければ頼まず知らせもしない()
    {
        var f = await SetupAsync();

        await f.Service.ReplanAsync(Token);

        Assert.Empty(f.Dispatching.Orders);
        Assert.Empty(f.Events.Published.OfType<WorkTransportWaiting>());
    }

    [Fact]
    public async Task 停止中は選ばない()
    {
        var f = await SetupAsync();
        await f.Ledger.ReportDeviceAcceptingAsync(Fr1, Token);
        f.Dispatching.IsRunning = false;

        await f.Service.ReplanAsync(Token);

        Assert.Empty(f.Dispatching.Orders);
        Assert.Empty(f.Ledger.Reservations());
    }

    [Fact]
    public async Task キャリアの種類を決めていない形のワークは頼まず待ち始めたときに1回だけ知らせる()
    {
        var f = await SetupAsync(carriers: false);
        await f.Ledger.ReportDeviceAcceptingAsync(Fr1, Token);

        await f.Service.ReplanAsync(Token);
        await f.Service.ReplanAsync(Token);

        Assert.Empty(f.Dispatching.Orders);
        var waiting = Assert.Single(f.Events.Published.OfType<WorkTransportWaiting>());
        Assert.Equal((W1, WorkTransportWaitingReason.CarrierNotSet), (waiting.Work, waiting.Reason));

        await f.Settings.SetCarrierAsync(WorkForm.Bare, new CarrierTypeId("bare-carrier"), Token);
        await f.Service.ReplanAsync(Token);

        Assert.Single(f.Dispatching.Orders);
    }

    [Fact]
    public async Task 受け入れできる装置にどれも行けなければ頼まず1回だけ知らせる()
    {
        var f = await SetupAsync();
        await f.Ledger.ReportDeviceAcceptingAsync(Fr1, Token);
        f.Dispatching.DistancesTo[new PanelId("P1")] = null;

        await f.Service.ReplanAsync(Token);
        await f.Service.ReplanAsync(Token);

        Assert.Empty(f.Dispatching.Orders);
        Assert.Empty(f.Ledger.Reservations());
        var waiting = Assert.Single(f.Events.Published.OfType<WorkTransportWaiting>());
        Assert.Equal(WorkTransportWaitingReason.DestinationsUnreachable, waiting.Reason);
    }

    [Fact]
    public async Task 配車に頼めなかったら予約を戻して例外を伝える()
    {
        var f = await SetupAsync();
        await f.Ledger.ReportDeviceAcceptingAsync(Fr1, Token);
        f.Dispatching.FailRequests = true;

        await Assert.ThrowsAsync<IOException>(() => f.Service.ReplanAsync(Token));

        Assert.Empty(f.Ledger.Reservations());
    }

    [Fact]
    public async Task ワークを取り出したら積む前の搬送を取りやめ積んだあとは取りやめない()
    {
        var f = await SetupAsync();
        await f.Ledger.ReportDeviceAcceptingAsync(Fr1, Token);
        await f.Service.ReplanAsync(Token);
        var id = Assert.Single(f.Dispatching.Orders).Id;
        EventMetadata Metadata() => EventMetadata.Start("work:W-1", f.Time);

        await f.Service.OnWorkRemovedAsync(new WorkRemoved(Metadata(), W1, new InAgv(id), WorkRemovalCause.RemovedByUser), Token);
        Assert.Empty(f.Dispatching.Canceled);

        await f.Service.OnWorkRemovedAsync(new WorkRemoved(Metadata(), W1, new OnLoader(Ld1), WorkRemovalCause.TakenOut), Token);
        Assert.Equal([id], f.Dispatching.Canceled);
        Assert.Empty(f.Service.ActiveTrips());
    }

    [Fact]
    public async Task 頼んだ搬送が完了したら頼んだ搬送の記録を消しほかの要求元の完了は扱わない()
    {
        var f = await SetupAsync();
        await f.Ledger.ReportDeviceAcceptingAsync(Fr1, Token);
        await f.Service.ReplanAsync(Token);
        var id = Assert.Single(f.Dispatching.Orders).Id;

        await f.Service.OnTransportCompletedAsync(new TransportCompleted(EventMetadata.Start("x", f.Time), id, "consumables"), Token);
        Assert.Equal([id], f.Service.ActiveTrips().Keys);

        await f.Service.OnTransportCompletedAsync(new TransportCompleted(EventMetadata.Start("x", f.Time), id, WorkTransports.Requester), Token);
        Assert.Empty(f.Service.ActiveTrips());
    }

    [Fact]
    public async Task 積む前に取りやめた搬送は予約を解いて記録を消しほかの要求元の取りやめは扱わない()
    {
        var f = await SetupAsync();
        await f.Ledger.ReportDeviceAcceptingAsync(Fr1, Token);
        await f.Service.ReplanAsync(Token);
        var id = Assert.Single(f.Dispatching.Orders).Id;
        var agv = new AgvSerialNumber("AG0001");
        EventMetadata Metadata() => EventMetadata.Start($"transport:{id}", f.Time);

        await f.Service.OnTransportCanceledAsync(new TransportCanceled(Metadata(), id, "consumables", agv, Loaded: false), Token);
        Assert.Single(f.Ledger.Reservations());
        Assert.Equal([id], f.Service.ActiveTrips().Keys);

        await f.Service.OnTransportCanceledAsync(new TransportCanceled(Metadata(), id, WorkTransports.Requester, agv, Loaded: false), Token);
        Assert.Empty(f.Ledger.Reservations());
        Assert.Empty(f.Service.ActiveTrips());
    }

    [Fact]
    public async Task 積んだあとに取りやめた搬送は予約を残して記録だけを消しあとでワークを取り除いても取りやめを頼まない()
    {
        var f = await SetupAsync();
        await f.Ledger.ReportDeviceAcceptingAsync(Fr1, Token);
        await f.Service.ReplanAsync(Token);
        var id = Assert.Single(f.Dispatching.Orders).Id;
        EventMetadata Metadata() => EventMetadata.Start($"transport:{id}", f.Time);

        await f.Service.OnTransportCanceledAsync(new TransportCanceled(Metadata(), id, WorkTransports.Requester, new AgvSerialNumber("AG0001"), Loaded: true), Token);

        Assert.Single(f.Ledger.Reservations()); // ワークは AGV の中。予約は、ワークの管理が所在と一緒に扱う
        Assert.Empty(f.Service.ActiveTrips()); // 取りやめた搬送に完了は来ないので、ここで消す

        // 所在を直したあとなどに、人がワークを取り除いた：取りやめ済みの搬送に、取りやめを頼まない
        await f.Service.OnWorkRemovedAsync(new WorkRemoved(Metadata(), W1, new WorkLocationUnknown(WorkLostReason.TransferInterrupted), WorkRemovalCause.RemovedByUser), Token);
        Assert.Empty(f.Dispatching.Canceled);
    }
}
