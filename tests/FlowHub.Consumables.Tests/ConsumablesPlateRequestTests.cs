using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Consumables.Application;
using FlowHub.Consumables.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Map.Contracts;
using FlowHub.Equipment.Contracts;

namespace FlowHub.Consumables.Tests;

/// <summary>
/// プレートの要る置き場所と、ステーションへのプレートの頼みのテスト（docs/domain.md「ステーション」「装置のストッカー」）。
/// </summary>
public class ConsumablesPlateRequestTests
{
    private static readonly DeviceSerialNumber Device = new("D1");
    private static readonly StationSerialNumber Near = new("S1");
    private static readonly StationSerialNumber Far = new("S2");
    private static readonly ProcessTypeId Cut = new("カット");
    private static readonly PlateTypeId Plate = new("PL");
    private static readonly VarietyId CutterA = new("CA");
    private static readonly VarietyId CutterB = new("CB");
    private static readonly DateTimeOffset T0 = new(2026, 12, 4, 9, 0, 0, TimeSpan.Zero);
    private static readonly CancellationToken None = CancellationToken.None;

    private sealed class NoDispatching : IDispatchingService
    {
        public bool IsRunning => true;

        public TransferReadiness TransferReadinessOf(TransportId id) => TransferReadiness.Ready;

        public Task<TravelDistance> EstimateDistanceAsync(DistanceStart from, PanelId destination, CarrierTypeId carrier, CancellationToken cancellationToken) =>
            Task.FromResult(TravelDistance.Unreachable);

        public Task<TransportCancelResult> CancelAsync(TransportId id, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<TransportId> RequestTransportFromAgvAsync(AgvTransportOrder order, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<TransportId> RequestTransportAsync(TransportOrder order, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<bool> CancelTransportAsync(TransportId id, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task ReportTransferCompletedAsync(TransportId id, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class NoDevices : IDeviceGateway
    {
        public Task GrantPlateTransferAsync(DeviceSerialNumber device, TransportId transport, TransferSide side, int place, IReadOnlyList<ConsumableId> cargo, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task GrantTransferAsync(DeviceSerialNumber device, TransportId transport, TransferSide side, IReadOnlyList<CargoSlot> cargo, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    /// <summary>プレートの頼みと取りやめを覚える。Fail にすると、頼む通信が失敗する。</summary>
    private sealed class RecordingStations : IStationGateway
    {
        public Task GrantPlateTransferAsync(StationSerialNumber station, TransportId transport, TransferSide side, PlateRequestId request, CancellationToken cancellationToken) => Task.CompletedTask;

        public List<(StationSerialNumber Station, IReadOnlyList<PlateOrder> Orders)> Requests { get; } = [];

        public bool Fail { get; set; }

        /// <summary>応答を返さない（時間切れになるまで待たせる）。</summary>
        public bool Hang { get; set; }

        public Task GrantTransferAsync(StationSerialNumber station, TransportId transport, TransferSide side, IReadOnlyList<ConsumableId> cargo, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task RequestShipmentAsync(StationSerialNumber station, ConsumableId consumable, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<IReadOnlyList<ConsumableId>> PickAsync(StationSerialNumber station, StationPickOrder order, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ConsumableId>>([]);

        public Task RequestPlatesAsync(StationSerialNumber station, IReadOnlyList<PlateOrder> orders, CancellationToken cancellationToken)
        {
            Requests.Add((station, orders));
            return Fail ? throw new TimeoutException("ステーションにつながらない")
                : Hang ? Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken)
                : Task.CompletedTask;
        }
    }

    private sealed class RecordingUpstream : IUpstreamGateway
    {
        public List<(VarietyId Variety, int Quantity)> Replenishments { get; } = [];

        public List<(StationSerialNumber Station, PlateTypeId PlateType)> EmptyShort { get; } = [];

        public Task RequestReplenishmentAsync(VarietyId variety, int quantity, CancellationToken cancellationToken)
        {
            Replenishments.Add((variety, quantity));
            return Task.CompletedTask;
        }

        public Task NotifySetupErrorAsync(DeviceSerialNumber device, VarietyId variety, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task NotifyEmptyPlatesShortAsync(StationSerialNumber station, PlateTypeId plateType, CancellationToken cancellationToken)
        {
            EmptyShort.Add((station, plateType));
            return Task.CompletedTask;
        }
    }

    private sealed record Fixture(ConsumablesService Service, RecordingStations Stations, RecordingUpstream Upstream, EventRecorder Events, ManualTimeProvider Time);

    /// <summary>装置 D1（置き場所2枚）。ステーション S1 と S2 はカッターを扱う。カッターは PL（5個載る）。品種 CA と CB はカッター。</summary>
    private static Fixture Setup()
    {
        var time = new ManualTimeProvider(T0);
        var stations = new RecordingStations();
        var upstream = new RecordingUpstream();
        var events = new EventRecorder();
        var service = new ConsumablesService(new NoDispatching(), new NoDevices(), stations, upstream, events, time);
        service.RegisterDevice(new DeviceLayout(Device, new PanelId("D"), [], PlatePlaces: 2));
        service.RegisterStation(new StationLayout(Near, new PanelId("P1"), [ConsumableKind.Cutter]));
        service.RegisterStation(new StationLayout(Far, new PanelId("P2"), [ConsumableKind.Cutter]));
        service.RegisterProcessType(Cut);
        service.RegisterPlateType(new PlateTypeSettings(Plate, 5));
        service.RegisterKind(new ConsumableKindSettings(ConsumableKind.Cutter, Cut, new PlateCarriage(Plate)));
        service.RegisterVariety(CutterA, ConsumableKind.Cutter);
        service.RegisterVariety(CutterB, ConsumableKind.Cutter);
        return new Fixture(service, stations, upstream, events, time);
    }

    private static void Stock(Fixture f, StationSerialNumber station, VarietyId variety, params string[] ids)
    {
        foreach (var id in ids)
        {
            f.Service.RegisterConsumable(new ConsumableId(id), variety, ConsumableKind.Cutter, ConsumableCondition.New, new AtStation(station));
        }
    }

    private static Task<StockerSettingResult> SetAsync(Fixture f, params (int Place, VarietyId Variety, int Count)[] rows) =>
        f.Service.SetStockerSettingAsync(
            Device,
            new Dictionary<VarietyId, int>(),
            new Dictionary<VarietyId, DevicePriority>(),
            rows.GroupBy(r => r.Place).ToDictionary(g => g.Key, g => new PlatePlaceSetting(g.ToDictionary(r => r.Variety, r => r.Count))),
            None);

    private static PlateNeed Need(Fixture f, int place) => f.Service.PlateNeeds().Single(n => n.Place == place);

    [Fact]
    public async Task 設定した空いている置き場所がプレートの要るところになり必要時刻は設定した時刻()
    {
        var f = Setup();
        f.Time.Advance(TimeSpan.FromMinutes(3));

        await SetAsync(f, (1, CutterB, 2), (1, CutterA, 1), (2, CutterA, 0));

        var need = Assert.Single(f.Service.PlateNeeds()); // 置き場所2は 0 個なので要らない
        Assert.Equal(
            new PlateNeed(Device, 1, ConsumableKind.Cutter, Plate, [new PlaceCount(CutterA, 1), new PlaceCount(CutterB, 2)], [], DevicePriority.Unranked, T0.AddMinutes(3)),
            need);
    }

    [Fact]
    public async Task 品種と個数と空のプレートがそろうステーションだけが候補になる()
    {
        var f = Setup();
        Stock(f, Near, CutterA, "A-1");
        Stock(f, Far, CutterA, "A-2", "A-3");
        await f.Service.ReportEmptyPlatesAsync(Near, Plate, 1, ReportNumbers.Next(), None);
        await f.Service.ReportEmptyPlatesAsync(Far, Plate, 1, ReportNumbers.Next(), None);
        await SetAsync(f, (1, CutterA, 2));

        var candidates = f.Service.PlateStationCandidates(Need(f, 1));

        Assert.Equal([Far], candidates.Select(c => c.Station));
    }

    [Fact]
    public async Task 頼むとステーションに頼みその置き場所は要るところから外れ在庫と空のプレートを取っておく()
    {
        var f = Setup();
        Stock(f, Near, CutterA, "A-1", "A-2");
        await f.Service.ReportEmptyPlatesAsync(Near, Plate, 1, ReportNumbers.Next(), None);
        await SetAsync(f, (1, CutterA, 2), (2, CutterA, 2));

        var requested = await f.Service.RequestPlatesAsync(Near, [Need(f, 1)], None);

        var order = Assert.Single(Assert.Single(f.Stations.Requests).Orders);
        Assert.Equal(new PlateOrder(Assert.Single(requested), Device, 1, Plate, [new PlaceCount(CutterA, 2)], []), order);
        Assert.Equal([2], f.Service.PlateNeeds().Select(n => n.Place));
        Assert.Empty(f.Service.PlateStationCandidates(Need(f, 2))); // A-1、A-2 と空のプレートは頼んだぶんで取ってある
    }

    [Fact]
    public async Task 頼む通信が失敗しても頼んだものとして扱う()
    {
        var f = Setup();
        Stock(f, Near, CutterA, "A-1");
        await f.Service.ReportEmptyPlatesAsync(Near, Plate, 1, ReportNumbers.Next(), None);
        await SetAsync(f, (1, CutterA, 1));
        f.Stations.Fail = true;

        await f.Service.RequestPlatesAsync(Near, [Need(f, 1)], None);

        Assert.Empty(f.Service.PlateNeeds());
    }

    [Fact]
    public async Task 作れないと応答したら頼みを消しそのステーションには在庫か空のプレートが増えるまで頼まない()
    {
        var f = Setup();
        Stock(f, Near, CutterA, "A-1");
        await f.Service.ReportEmptyPlatesAsync(Near, Plate, 1, ReportNumbers.Next(), None);
        await SetAsync(f, (1, CutterA, 1));
        var id = Assert.Single(await f.Service.RequestPlatesAsync(Near, [Need(f, 1)], None));

        await f.Service.ReportPlateAnswerAsync(id, PlateAnswer.CannotMake, None);

        Assert.Empty(f.Service.PlateStationCandidates(Need(f, 1)));
        await f.Service.ReportEmptyPlatesAsync(Near, Plate, 2, ReportNumbers.Next(), None);
        Assert.Equal([Near], f.Service.PlateStationCandidates(Need(f, 1)).Select(c => c.Station));
    }

    [Fact]
    public async Task 応答もできた知らせもなく5分たったら1回だけ知らせ作れると応答があれば知らせない()
    {
        var f = Setup();
        Stock(f, Near, CutterA, "A-1", "A-2");
        await f.Service.ReportEmptyPlatesAsync(Near, Plate, 2, ReportNumbers.Next(), None);
        await SetAsync(f, (1, CutterA, 1), (2, CutterA, 1));
        var first = Assert.Single(await f.Service.RequestPlatesAsync(Near, [Need(f, 1)], None));
        var second = Assert.Single(await f.Service.RequestPlatesAsync(Near, [Need(f, 2)], None));
        await f.Service.ReportPlateAnswerAsync(second, PlateAnswer.CanMake, None);

        f.Time.Advance(TimeSpan.FromMinutes(5));
        f.Time.Advance(TimeSpan.FromMinutes(5));

        var unanswered = Assert.Single(f.Events.Published.OfType<PlateRequestUnanswered>());
        Assert.Equal((first, Near, Device, 1), (unanswered.Request, unanswered.Station, unanswered.Device, unanswered.Place));
    }

    [Fact]
    public async Task できた知らせのIDを在庫から外し頼んだ中身と合わなければ知らせる()
    {
        var f = Setup();
        Stock(f, Near, CutterA, "A-1", "A-2");
        Stock(f, Near, CutterB, "B-1");
        await f.Service.ReportEmptyPlatesAsync(Near, Plate, 1, ReportNumbers.Next(), None);
        await SetAsync(f, (1, CutterA, 2));
        var id = Assert.Single(await f.Service.RequestPlatesAsync(Near, [Need(f, 1)], None));

        await f.Service.ReportPlateMadeAsync(id, [new ConsumableId("A-1"), new ConsumableId("B-1")], None);

        Assert.Equal([new StationStock(new ConsumableId("A-2"), Near)], f.Service.GetStationStock(CutterA));
        Assert.Empty(f.Service.GetStationStock(CutterB));
        var mismatch = Assert.Single(f.Events.Published.OfType<PlateContentsMismatched>());
        Assert.Equal([new ConsumableId("A-1"), new ConsumableId("B-1")], mismatch.Made);
    }

    [Fact]
    public async Task 設定を変えても頼んだプレートは取り消さずできたあと頼みを終えたら新しい設定でまた要るところになる()
    {
        var f = Setup();
        Stock(f, Near, CutterA, "A-1", "A-2");
        await f.Service.ReportEmptyPlatesAsync(Near, Plate, 1, ReportNumbers.Next(), None);
        await SetAsync(f, (1, CutterA, 1));
        var id = Assert.Single(await f.Service.RequestPlatesAsync(Near, [Need(f, 1)], None));
        f.Time.Advance(TimeSpan.FromMinutes(1));

        await SetAsync(f, (1, CutterA, 2));

        Assert.NotNull(f.Service.PlateRequest(id)); // 頼みは、そのまま
        Assert.False(f.Service.PlateMatchesSetting(id));
        Assert.Empty(f.Service.PlateNeeds()); // もとの置き場所は、頼んでいるまま
        Assert.Empty(f.Service.PlateDestinationsFor(id)); // できる前は、頼んだ中身（1個）で比べる。合う置き場所はない

        await f.Service.ReportPlateMadeAsync(id, [new ConsumableId("A-1")], None);
        f.Service.ReleaseMadePlate(id); // 合う置き場所がないので、ステーションに置いたまま頼みを終える

        Assert.Null(f.Service.PlateRequest(id));
        Assert.Equal(2, f.Service.GetStationStock(CutterA).Count); // 載せたものは、在庫に戻る
        Assert.Equal(new PlaceCount(CutterA, 2), Assert.Single(Need(f, 1).Contents));
        Assert.Equal(T0.AddMinutes(1), Need(f, 1).NeededBy);
    }

    [Fact]
    public async Task 作れないことは置き場所ごとに1回だけ知らせ上位システムに補充と空のプレートの不足を知らせる()
    {
        var f = Setup();
        Stock(f, Near, CutterA, "A-1");
        await SetAsync(f, (1, CutterA, 3));
        var need = Need(f, 1);

        var lack = f.Service.PlateLackOf(need);
        await f.Service.NotifyPlateShortageAsync(need, lack, None);
        await f.Service.NotifyPlateShortageAsync(need, lack, None);

        Assert.Equal(new PlateLack([new PlaceCount(CutterA, 2)], [Near, Far]), lack);
        Assert.Single(f.Events.Published.OfType<PlateShortageNoticed>());
        Assert.Equal([(CutterA, 2)], f.Upstream.Replenishments);
        Assert.Equal([(Near, Plate), (Far, Plate)], f.Upstream.EmptyShort);
    }

    [Fact]
    public async Task 頼む通信が失敗したら頼んだものとして扱い失敗したことを知らせる()
    {
        var f = Setup();
        Stock(f, Near, CutterA, "A-1");
        await f.Service.ReportEmptyPlatesAsync(Near, Plate, 1, ReportNumbers.Next(), None);
        await SetAsync(f, (1, CutterA, 1));
        f.Stations.Fail = true;

        var id = Assert.Single(await f.Service.RequestPlatesAsync(Near, [Need(f, 1)], None));

        Assert.NotNull(f.Service.PlateRequest(id)); // 状態は戻さない
        var failed = Assert.Single(f.Events.Published.OfType<ExternalCallFailed>());
        Assert.Equal((new StationPartner(Near), ExternalCall.PlateRequest), (failed.Partner, failed.Call));
    }

    [Fact]
    public async Task 通信をためる先を渡すと頼んだと記録して通信は送るまで出さない()
    {
        var f = Setup();
        Stock(f, Near, CutterA, "A-1");
        await f.Service.ReportEmptyPlatesAsync(Near, Plate, 1, ReportNumbers.Next(), None);
        await SetAsync(f, (1, CutterA, 1));
        var outbox = new OutboundCalls();

        var id = Assert.Single(await f.Service.RequestPlatesAsync(Near, [Need(f, 1)], outbox, None));

        Assert.NotNull(f.Service.PlateRequest(id)); // 頼んだと記録した
        Assert.Empty(f.Stations.Requests);
        await outbox.SendAsync(None);
        await outbox.SendAsync(None);
        Assert.Single(f.Stations.Requests); // 送ったものは2回出さない
    }

    [Fact]
    public async Task 通信は決まった時間で切り失敗として扱ってやり直さない()
    {
        var f = Setup();
        Stock(f, Near, CutterA, "A-1");
        await f.Service.ReportEmptyPlatesAsync(Near, Plate, 1, ReportNumbers.Next(), None);
        await SetAsync(f, (1, CutterA, 1));
        f.Stations.Hang = true;

        var requesting = f.Service.RequestPlatesAsync(Near, [Need(f, 1)], None);
        Assert.False(requesting.IsCompleted); // 応答を待っている
        f.Time.Advance(TimeSpan.FromSeconds(10));
        await requesting;

        Assert.Single(f.Stations.Requests); // 出し直さない
        Assert.Single(f.Events.Published.OfType<ExternalCallFailed>());
    }
}
