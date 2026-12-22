using FlowHub.Consumables;
using FlowHub.Consumables.Contracts;
using FlowHub.Dispatching.Contracts;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using FlowHub.Equipment.Contracts;
using Microsoft.Extensions.Time.Testing;

namespace FlowHub.Simulator.Tests;

/// <summary>
/// 装置・ステーション・上位システムのシミュレーター（自動で完了を返す）のテスト。
/// </summary>
public class EquipmentSimulatorTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 20, 9, 0, 0, TimeSpan.Zero);
    private static readonly DeviceSerialNumber Device = new("AA0001");
    private static readonly StationSerialNumber Station1 = new("ST0001");
    private static readonly StationSerialNumber Station2 = new("ST0002");
    private static readonly VarietyId Variety = new("V");
    private static readonly ConsumableId C1 = new("C-1");
    private static readonly ConsumableId C2 = new("C-2");
    private static readonly TransportId Transport = new(7);
    private static readonly PlateTypeId Plate = new("PL");
    private static readonly PlateRequestId Request = new(3);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>シミュレーターからの通知を記録する。</summary>
    private sealed class RecordingTarget : ISimulationTarget
    {
        public List<string> Calls { get; } = [];

        public int FailuresLeft { get; set; }

        public IReadOnlyList<StationSerialNumber> Stations { get; set; } = [Station2, Station1];

        /// <summary>品種ごとの、その品種の種類を扱うステーション（書いていなければ、すべてのステーション）。</summary>
        public Dictionary<VarietyId, IReadOnlyList<StationSerialNumber>> Handling { get; } = [];

        public IReadOnlyList<StationSerialNumber> StationsHandling(VarietyId variety) => Handling.GetValueOrDefault(variety, Stations);

        public Task ReportTransferCompletedAsync(TransportId transport, TransferSide side, IReadOnlyList<ConsumableId> transferred, CancellationToken cancellationToken) =>
            Record($"完了 {transport.Value} {string.Join(",", transferred)}");

        public Task ReportContainerTransferredAsync(TransportId transport, TransferSide side, ContainerId container, CancellationToken cancellationToken) =>
            Record($"入れ物の完了 {transport.Value} {side} {container}");

        public Task ReportShippedFromStationAsync(StationSerialNumber station, ConsumableId id, CancellationToken cancellationToken) =>
            Record($"出庫 {station} {id}");

        /// <summary>廃棄品にしてよい消耗品（どのステーションでも）。</summary>
        public HashSet<ConsumableId> Discardable { get; } = [];

        public bool IsDiscardable(StationSerialNumber station, ConsumableId id) => Discardable.Contains(id);

        public Task ReportDiscardedFromStationAsync(StationSerialNumber station, ConsumableId id, CancellationToken cancellationToken) =>
            Record($"排出 {station} {id}");

        public Task ReportStoredInStockerAsync(DeviceSerialNumber device, ConsumableId id, SlotRef slot, CancellationToken cancellationToken) =>
            Record($"入れた {device} {id} {slot.Stocker}-{slot.Slot}");

        public void RegisterExpectedArrival(ConsumableId id, VarietyId variety) =>
            Record($"予定 {id} {variety}");

        public Task ReportReadAtStationAsync(StationSerialNumber station, ConsumableId id, CancellationToken cancellationToken) =>
            Record($"読み取り {station} {id}");

        /// <summary>ステーションの、届けられる新品（品種ごと。入庫した順）。</summary>
        public Dictionary<VarietyId, List<StationStock>> Stock { get; } = [];

        /// <summary>ステーションの空のプレートの枚数。</summary>
        public Dictionary<(StationSerialNumber, PlateTypeId), int> Empty { get; } = [];

        public Dictionary<PlateRequestId, PlateRequestRecord> Requests { get; } = [];

        public Dictionary<(DeviceSerialNumber, int), PlateTypeId> Placed { get; } = [];

        public IReadOnlyList<StationStock> GetStationStock(VarietyId variety)
        {
            lock (Calls)
            {
                return [.. Stock.GetValueOrDefault(variety, [])];
            }
        }

        public int EmptyPlates(StationSerialNumber station, PlateTypeId plateType)
        {
            lock (Calls)
            {
                return Empty.GetValueOrDefault((station, plateType));
            }
        }

        public async Task<EmptyPlatesReportResult> ReportEmptyPlatesAsync(StationSerialNumber station, PlateTypeId plateType, int count, EmptyPlatesReportNumber number, CancellationToken cancellationToken)
        {
            var label = number is EmptyPlatesReportNumber.Sequence { Value: var value } ? value.ToString(System.Globalization.CultureInfo.InvariantCulture) : "振り直し";
            await Record($"空のプレート {station} {plateType} {count} #{label}");
            lock (Calls)
            {
                Empty[(station, plateType)] = count;
            }

            return EmptyPlatesReportResult.Accepted;
        }

        public Task ReportPlateAnswerAsync(PlateRequestId request, PlateAnswer answer, CancellationToken cancellationToken) =>
            Record($"応答 {request} {answer}");

        public Task ReportPlateMadeAsync(PlateRequestId request, IReadOnlyList<ConsumableId> made, CancellationToken cancellationToken)
        {
            lock (Calls)
            {
                // 載せたものは、在庫から外れる
                foreach (var list in Stock.Values)
                {
                    list.RemoveAll(s => made.Contains(s.Consumable));
                }
            }

            return Record($"作った {request} {string.Join(",", made)}");
        }

        public bool TryGetPlateRequest(PlateRequestId request, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out PlateRequestRecord? record) =>
            Requests.TryGetValue(request, out record);

        public bool TryGetPlacedPlate(DeviceSerialNumber device, int place, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out PlateTypeId? plateType) =>
            Placed.TryGetValue((device, place), out plateType);

        public Task ReportPlateRecoveryRequestedAsync(DeviceSerialNumber device, int place, CancellationToken cancellationToken) =>
            Record($"回収の指示 {device} {place}");

        public bool TryGetVariety(ConsumableId id, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out VarietyId? variety)
        {
            variety = Variety; // テストの消耗品は、どれも品種 V
            return true;
        }

        private Task Record(string call)
        {
            lock (Calls)
            {
                if (FailuresLeft > 0)
                {
                    FailuresLeft--;
                    throw new InvalidOperationException("失敗");
                }

                Calls.Add(call);
            }

            return Task.CompletedTask;
        }
    }

    private static readonly SimulatorOptions Options = new()
    {
        DeviceTransferDelay = TimeSpan.FromSeconds(10),
        StationTransferDelay = TimeSpan.FromSeconds(20),
        ShipmentDelay = TimeSpan.FromSeconds(30),
        ReplenishmentDelay = TimeSpan.FromSeconds(60),
        PlateAnswerDelay = TimeSpan.FromSeconds(5),
        PlateMakeDelay = TimeSpan.FromSeconds(40),
        PlateUseDuration = TimeSpan.FromSeconds(300),
    };

    /// <summary>シミュレーターがログに残したことを覚えておく。</summary>
    private sealed class RecordingLogger : ILogger<EquipmentSimulator>
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            ArgumentNullException.ThrowIfNull(formatter);
            lock (Entries)
            {
                Entries.Add((logLevel, formatter(state, exception)));
            }
        }
    }

    private static (EquipmentSimulator Simulator, RecordingTarget Target, FakeTimeProvider Clock, List<string> AfterNotified) Setup(SimulatorOptions? options = null, ILogger<EquipmentSimulator>? logger = null)
    {
        var clock = new FakeTimeProvider(Start);
        var simulator = new EquipmentSimulator(options ?? Options, clock, logger ?? NullLogger<EquipmentSimulator>.Instance);
        var target = new RecordingTarget();
        var afterNotified = new List<string>();
        simulator.Attach(target, _ =>
        {
            lock (afterNotified)
            {
                afterNotified.Add("届ける");
            }

            return Task.CompletedTask;
        });
        return (simulator, target, clock, afterNotified);
    }

    [Fact]
    public void 既定の待ち時間は装置とステーションの受け渡しと出庫が10秒で補充が60秒()
    {
        var options = new SimulatorOptions();

        Assert.Equal(TimeSpan.FromSeconds(10), options.DeviceTransferDelay);
        Assert.Equal(TimeSpan.FromSeconds(10), options.StationTransferDelay);
        Assert.Equal(TimeSpan.FromSeconds(10), options.ShipmentDelay);
        Assert.Equal(TimeSpan.FromMinutes(10), options.DiscardDelay);
        Assert.Equal(TimeSpan.FromSeconds(60), options.ReplenishmentDelay);
        Assert.Null(options.ReplenishmentStation);
        Assert.Equal(TimeSpan.FromSeconds(5), options.PlateAnswerDelay);
        Assert.Equal(TimeSpan.FromSeconds(30), options.PlateMakeDelay);
        Assert.Equal(TimeSpan.FromMinutes(5), options.PlateUseDuration);
    }

    [Fact]
    public async Task ステーションに戻った廃棄品は待ち時間のあとに排出を通知しそのときにまだ廃棄してよいものだけにする()
    {
        var (simulator, target, clock, _) = Setup();
        var c3 = new ConsumableId("C-3");
        target.Discardable.UnionWith([C1, C2]);
        await simulator.GrantTransferAsync(TransferPartner.Station(Station1), Transport, TransferSide.Unload, new StationTransferContents([C1, C2, c3]), Token);
        clock.Advance(Options.StationTransferDelay);
        await simulator.WhenIdleAsync();
        Assert.Equal(["完了 7 C-1,C-2,C-3"], target.Calls);

        target.Discardable.Remove(C2); // 待つあいだに、出庫した
        clock.Advance(Options.DiscardDelay);
        await simulator.WhenIdleAsync();

        Assert.Equal(["完了 7 C-1,C-2,C-3", $"排出 {Station1} C-1"], target.Calls);
    }

    [Fact]
    public async Task 装置への受け渡しの許可は装置の待ち時間のあとに頼んだとおりの完了を通知する()
    {
        var (simulator, target, clock, _) = Setup();
        await simulator.GrantTransferAsync(TransferPartner.Device(Device), Transport, TransferSide.Unload, new StockerTransferContents([new CargoSlot(C1, new SlotRef(1, 1)), new CargoSlot(C2, new SlotRef(1, 2))]), Token);

        clock.Advance(TimeSpan.FromSeconds(9));
        var before = target.Calls.Count;
        clock.Advance(TimeSpan.FromSeconds(1));
        await simulator.WhenIdleAsync();

        Assert.Equal(0, before);
        // 降ろしたものは、完了のあと、指示された入れ先のスロットに入れたと知らせる
        Assert.Equal(["完了 7 C-1,C-2", "入れた AA0001 C-1 1-1", "入れた AA0001 C-2 1-2"], target.Calls);
    }

    [Fact]
    public async Task 入れ物の受け渡しの許可は相手の待ち時間のあとに許可の入れ物のIDで完了を通知し取り違えるように頼まれた入れ物はほかのIDで通知する()
    {
        var (simulator, target, clock, _) = Setup(new SimulatorOptions { StationTransferDelay = TimeSpan.FromSeconds(10), DeviceTransferDelay = TimeSpan.FromSeconds(20) });
        await simulator.GrantTransferAsync(TransferPartner.Station(Station1), Transport, TransferSide.Load, new ContainerTransferContents(new ContainerId("P-1")), Token);

        clock.Advance(TimeSpan.FromSeconds(10));
        await simulator.WhenIdleAsync();
        Assert.Equal(["入れ物の完了 7 Load P-1"], target.Calls);

        // 照合の確かめのため、仮の相手に、取り違えた入れ物を知らせさせる
        simulator.ReportContainerAs(new ContainerId("P-1"), new ContainerId("P-9"));
        await simulator.GrantTransferAsync(TransferPartner.Device(Device), Transport, TransferSide.Unload, new ContainerTransferContents(new ContainerId("P-1")), Token);
        clock.Advance(TimeSpan.FromSeconds(19));
        await simulator.WhenIdleAsync();
        Assert.Single(target.Calls);
        clock.Advance(TimeSpan.FromSeconds(1));
        await simulator.WhenIdleAsync();
        Assert.Equal("入れ物の完了 7 Unload P-9", target.Calls[^1]);
    }

    [Fact]
    public async Task 装置から積むときはストッカーに入れた知らせを出さない()
    {
        var (simulator, target, clock, _) = Setup();
        await simulator.GrantTransferAsync(TransferPartner.Device(Device), Transport, TransferSide.Load, new StockerTransferContents([new CargoSlot(C1, new SlotRef(1, 1))]), Token);

        clock.Advance(TimeSpan.FromSeconds(10));
        await simulator.WhenIdleAsync();

        Assert.Equal(["完了 7 C-1"], target.Calls);
    }

    [Fact]
    public async Task ステーションへの受け渡しの許可はステーションの待ち時間のあとに完了を通知する()
    {
        var (simulator, target, clock, _) = Setup();
        IStationGateway stations = simulator;
        await simulator.GrantTransferAsync(TransferPartner.Station(Station1), Transport, TransferSide.Load, new StationTransferContents([C1]), Token);

        clock.Advance(TimeSpan.FromSeconds(19));
        var before = target.Calls.Count;
        clock.Advance(TimeSpan.FromSeconds(1));
        await simulator.WhenIdleAsync();

        Assert.Equal(0, before);
        Assert.Equal(["完了 7 C-1"], target.Calls);
    }

    [Fact]
    public async Task 出庫の頼みは出庫の待ち時間のあとに出たと通知する()
    {
        var (simulator, target, clock, _) = Setup();
        IStationGateway stations = simulator;
        await stations.RequestShipmentAsync(Station1, C1, Token);

        clock.Advance(TimeSpan.FromSeconds(29));
        var before = target.Calls.Count;
        clock.Advance(TimeSpan.FromSeconds(1));
        await simulator.WhenIdleAsync();

        Assert.Equal(0, before);
        Assert.Equal(["出庫 ST0001 C-1"], target.Calls);
    }

    [Fact]
    public async Task 補充の頼みは待ち時間のあとに新品を新しいIDで入庫の予定に登録してIDの順で一番目のステーションで読み取らせる()
    {
        var (simulator, target, clock, _) = Setup();
        IUpstreamGateway upstream = simulator;
        await upstream.RequestReplenishmentAsync(Variety, 2, Token);

        clock.Advance(TimeSpan.FromSeconds(59));
        var before = target.Calls.Count;
        clock.Advance(TimeSpan.FromSeconds(1));
        await simulator.WhenIdleAsync();

        Assert.Equal(0, before);
        Assert.Equal(["予定 SIM-V-1 V", "読み取り ST0001 SIM-V-1", "予定 SIM-V-2 V", "読み取り ST0001 SIM-V-2"], target.Calls);
    }

    [Fact]
    public async Task 補充はその品種の種類を扱うステーションのうちIDの順で一番目に入れる()
    {
        var (simulator, target, clock, _) = Setup();
        target.Handling[Variety] = [Station2];
        IUpstreamGateway upstream = simulator;
        await upstream.RequestReplenishmentAsync(Variety, 1, Token);

        clock.Advance(TimeSpan.FromSeconds(60));
        await simulator.WhenIdleAsync();

        Assert.Equal(["予定 SIM-V-1 V", "読み取り ST0002 SIM-V-1"], target.Calls);
    }

    [Fact]
    public async Task ステーションが1つもなければ補充できないとわけをログに残し入庫の予定は出さない()
    {
        var logger = new RecordingLogger();
        var (simulator, target, clock, _) = Setup(logger: logger);
        target.Stations = [];
        IUpstreamGateway upstream = simulator;
        await upstream.RequestReplenishmentAsync(Variety, 2, Token);

        clock.Advance(TimeSpan.FromSeconds(60));
        await simulator.WhenIdleAsync();

        Assert.Empty(target.Calls);
        var entry = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.Contains("品種 V の補充（2 個）を入れるステーションがありません", entry.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 補充で入庫するステーションは設定で指定できる()
    {
        var (simulator, target, clock, _) = Setup(Options with { ReplenishmentStation = "ST0002" });
        IUpstreamGateway upstream = simulator;
        await upstream.RequestReplenishmentAsync(Variety, 1, Token);

        clock.Advance(TimeSpan.FromSeconds(60));
        await simulator.WhenIdleAsync();

        Assert.Equal(["予定 SIM-V-1 V", "読み取り ST0002 SIM-V-1"], target.Calls);
    }

    [Fact]
    public async Task 補充を散らす設定なら頼みごとにステーションを順に替える()
    {
        var (simulator, target, clock, _) = Setup(Options with { SpreadReplenishment = true });
        IUpstreamGateway upstream = simulator;
        await upstream.RequestReplenishmentAsync(Variety, 2, Token);
        await upstream.RequestReplenishmentAsync(Variety, 1, Token);
        await upstream.RequestReplenishmentAsync(Variety, 1, Token);

        clock.Advance(TimeSpan.FromSeconds(60));
        await simulator.WhenIdleAsync();

        // 1回の頼みの分は、同じステーションに入れる
        Assert.Equal(
            ["読み取り ST0001 SIM-V-1", "読み取り ST0001 SIM-V-2", "読み取り ST0002 SIM-V-3", "読み取り ST0001 SIM-V-4"],
            target.Calls.Where(call => call.StartsWith("読み取り", StringComparison.Ordinal)).Order(StringComparer.Ordinal).OrderBy(call => call[^1]));
    }

    [Fact]
    public async Task 補充のIDの連番は品種ごとに続けて振る()
    {
        var (simulator, target, clock, _) = Setup();
        IUpstreamGateway upstream = simulator;
        await upstream.RequestReplenishmentAsync(Variety, 1, Token);
        await upstream.RequestReplenishmentAsync(Variety, 1, Token);
        await upstream.RequestReplenishmentAsync(new VarietyId("W"), 1, Token);

        clock.Advance(TimeSpan.FromSeconds(60));
        await simulator.WhenIdleAsync();

        Assert.Contains("予定 SIM-V-1 V", target.Calls);
        Assert.Contains("予定 SIM-V-2 V", target.Calls);
        Assert.Contains("予定 SIM-W-1 W", target.Calls);
    }

    [Fact]
    public async Task 段取り替えのエラーの知らせは何も起こさない()
    {
        var (simulator, target, clock, afterNotified) = Setup();
        IUpstreamGateway upstream = simulator;

        await upstream.NotifySetupErrorAsync(Device, Variety, Token);
        clock.Advance(TimeSpan.FromMinutes(10));
        await simulator.WhenIdleAsync();

        Assert.Empty(target.Calls);
        Assert.Empty(afterNotified);
    }

    [Fact]
    public async Task 通知のたびに組み立てが渡した後処理を呼ぶ()
    {
        var (simulator, _, clock, afterNotified) = Setup();
        await simulator.GrantTransferAsync(TransferPartner.Device(Device), Transport, TransferSide.Load, new StockerTransferContents([new CargoSlot(C1, new SlotRef(1, 1))]), Token);

        clock.Advance(TimeSpan.FromSeconds(10));
        await simulator.WhenIdleAsync();

        Assert.Equal(["届ける"], afterNotified);
    }

    [Fact]
    public async Task 通知が失敗しても止まらずにほかの頼みは続ける()
    {
        var (simulator, target, clock, _) = Setup();
        target.FailuresLeft = 1;
        IStationGateway stations = simulator;
        await stations.RequestShipmentAsync(Station1, C1, Token);
        await stations.RequestShipmentAsync(Station1, C2, Token);

        clock.Advance(TimeSpan.FromSeconds(30));
        await simulator.WhenIdleAsync();

        Assert.Single(target.Calls);
    }

    // ---- プレート ----

    private static PlateOrder Order(int count, params ConsumableId[] designated) =>
        new(Request, Device, 1, Plate, [new PlaceCount(Variety, count)], designated);

    private static PlateRequestRecord Record(params ConsumableId[] made) =>
        new(Request, Device, 1, Station1, Plate, [new PlaceCount(Variety, made.Length)], [], Start, PlateRequestStage.Made, made, UnansweredNoticed: false);

    private static async Task AdvanceAsync(EquipmentSimulator simulator, FakeTimeProvider clock, TimeSpan by)
    {
        clock.Advance(by);
        await simulator.WhenIdleAsync();
    }

    /// <summary>応答の待ち時間と、作る待ち時間を順に進める。</summary>
    private static async Task MakePlateAsync(EquipmentSimulator simulator, FakeTimeProvider clock)
    {
        await AdvanceAsync(simulator, clock, TimeSpan.FromSeconds(5));
        await AdvanceAsync(simulator, clock, TimeSpan.FromSeconds(40));
    }

    [Fact]
    public async Task プレートの頼みには作れると応えてから在庫の古い順に載せて作ったと知らせ空のプレートを1枚減らす()
    {
        var (simulator, target, clock, _) = Setup();
        target.Stock[Variety] = [new StationStock(C2, Station2), new StationStock(C1, Station1), new StationStock(new ConsumableId("C-3"), Station1)];
        target.Empty[(Station1, Plate)] = 2;
        IStationGateway stations = simulator;

        await stations.RequestPlatesAsync(Station1, [Order(2)], Token);
        await AdvanceAsync(simulator, clock, TimeSpan.FromSeconds(5));
        Assert.Equal(["応答 3 CanMake"], target.Calls);

        await AdvanceAsync(simulator, clock, TimeSpan.FromSeconds(40));

        Assert.Equal(["応答 3 CanMake", "作った 3 C-1,C-3", "空のプレート ST0001 PL 1 #振り直し"], target.Calls); // ほかのステーションの在庫は使わない
    }

    [Fact]
    public async Task 指名したものを先に載せ在庫か空のプレートが足りなければ作れないと応える()
    {
        var (simulator, target, clock, _) = Setup();
        target.Stock[Variety] = [new StationStock(C1, Station1)];
        target.Empty[(Station1, Plate)] = 1;
        IStationGateway stations = simulator;

        await stations.RequestPlatesAsync(Station1, [Order(2, C2)], Token);
        await MakePlateAsync(simulator, clock);
        Assert.Equal(["応答 3 CanMake", "作った 3 C-2,C-1", "空のプレート ST0001 PL 0 #振り直し"], target.Calls);

        target.Calls.Clear();
        await stations.RequestPlatesAsync(Station1, [Order(1)], Token); // もう在庫も空のプレートもない
        await MakePlateAsync(simulator, clock);
        Assert.Equal(["応答 3 CannotMake"], target.Calls);
    }

    [Fact]
    public async Task 空のプレートの知らせの番号は最初が振り直しの印でそのあと1から続ける()
    {
        var (simulator, target, clock, _) = Setup();
        target.Stock[Variety] = [new StationStock(C1, Station1), new StationStock(C2, Station1)];
        target.Empty[(Station1, Plate)] = 2;
        IStationGateway stations = simulator;

        await stations.RequestPlatesAsync(Station1, [Order(1)], Token);
        await MakePlateAsync(simulator, clock);
        await stations.RequestPlatesAsync(Station1, [Order(1)], Token);
        await MakePlateAsync(simulator, clock);

        Assert.Equal(["空のプレート ST0001 PL 1 #振り直し", "空のプレート ST0001 PL 0 #1"], target.Calls.Where(c => c.StartsWith("空のプレート", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task ステーションで積む許可は作ったプレートの中身で完了を知らせる()
    {
        var (simulator, target, clock, _) = Setup();
        target.Requests[Request] = Record(C1, C2);
        IStationGateway stations = simulator;

        await simulator.GrantTransferAsync(TransferPartner.Station(Station1), Transport, TransferSide.Load, new StationPlateTransferContents(Request), Token);
        await AdvanceAsync(simulator, clock, TimeSpan.FromSeconds(20));

        Assert.Equal(["完了 7 C-1,C-2"], target.Calls);
    }

    [Fact]
    public async Task もうないプレートの受け渡しの許可には完了を知らせずログに残す()
    {
        var logger = new RecordingLogger();
        var (simulator, target, clock, afterNotified) = Setup(logger: logger);

        // 頼まれたプレートは、届け終えたか取りやめたかで、もうない
        await simulator.GrantTransferAsync(TransferPartner.Station(Station1), Transport, TransferSide.Load, new StationPlateTransferContents(Request), Token);
        await AdvanceAsync(simulator, clock, TimeSpan.FromSeconds(20));

        Assert.Empty(target.Calls);
        Assert.Empty(afterNotified);
        var entry = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.Contains("プレート 3 は、もうありません", entry.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 作れると応えたあとに在庫がなくなったら作ったと知らせず空のプレートも減らさずログに残す()
    {
        var logger = new RecordingLogger();
        var (simulator, target, clock, _) = Setup(logger: logger);
        target.Stock[Variety] = [new StationStock(C1, Station1)];
        target.Empty[(Station1, Plate)] = 1;
        IStationGateway stations = simulator;

        await stations.RequestPlatesAsync(Station1, [Order(1)], Token);
        await AdvanceAsync(simulator, clock, TimeSpan.FromSeconds(5));
        lock (target.Calls)
        {
            target.Stock[Variety].Clear(); // 作るまでのあいだに、在庫がなくなった
        }

        await AdvanceAsync(simulator, clock, TimeSpan.FromSeconds(40));

        Assert.Equal(["応答 3 CanMake"], target.Calls); // 作れないと知らせ直さない
        Assert.Equal(1, target.EmptyPlates(Station1, Plate));
        var entry = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.Contains("プレート 3 を作れなくなりました", entry.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 装置に降ろす許可は中身で完了を知らせ使い終わる時間のあとに回収の指示を出す()
    {
        var (simulator, target, clock, _) = Setup();

        await simulator.GrantTransferAsync(TransferPartner.Device(Device), Transport, TransferSide.Unload, new DevicePlateTransferContents(1, [C1]), Token);
        await AdvanceAsync(simulator, clock, TimeSpan.FromSeconds(10));
        Assert.Equal(["完了 7 C-1"], target.Calls);

        await AdvanceAsync(simulator, clock, TimeSpan.FromSeconds(299));
        Assert.Single(target.Calls);
        await AdvanceAsync(simulator, clock, TimeSpan.FromSeconds(1));
        Assert.Equal(["完了 7 C-1", "回収の指示 AA0001 1"], target.Calls);
    }

    [Fact]
    public async Task 回収したプレートをステーションで降ろしたら空のプレートを1枚増やす()
    {
        var (simulator, target, clock, _) = Setup();
        target.Placed[(Device, 1)] = Plate;
        target.Empty[(Station1, Plate)] = 3;
        IStationGateway stations = simulator;

        await simulator.GrantTransferAsync(TransferPartner.Device(Device), Transport, TransferSide.Load, new DevicePlateTransferContents(1, [C1]), Token);
        await AdvanceAsync(simulator, clock, TimeSpan.FromSeconds(10));
        await simulator.GrantTransferAsync(TransferPartner.Station(Station1), Transport, TransferSide.Unload, new StationTransferContents([C1]), Token);
        await AdvanceAsync(simulator, clock, TimeSpan.FromSeconds(20));

        Assert.Equal(["完了 7 C-1", "完了 7 C-1", "空のプレート ST0001 PL 4 #振り直し"], target.Calls);
    }

    [Fact]
    public async Task 届ける途中で返したプレートをステーションで降ろしたら空のプレートを1枚増やす()
    {
        var (simulator, target, clock, _) = Setup();
        target.Requests[Request] = Record(C1);
        IStationGateway stations = simulator;

        await simulator.GrantTransferAsync(TransferPartner.Station(Station1), Transport, TransferSide.Unload, new StationPlateTransferContents(Request), Token);
        await AdvanceAsync(simulator, clock, TimeSpan.FromSeconds(20));

        Assert.Equal(["完了 7 C-1", "空のプレート ST0001 PL 1 #振り直し"], target.Calls);
    }

    [Fact]
    public async Task 画面で空のプレートが足りないと知らせたら補充の待ち時間のあとに人が空のプレートを1枚足す()
    {
        var (simulator, target, clock, _) = Setup();

        await simulator.NoticeEmptyPlatesShortAsync(Station1, Plate);
        await AdvanceAsync(simulator, clock, TimeSpan.FromSeconds(60));

        Assert.Equal(["空のプレート ST0001 PL 1 #振り直し"], target.Calls);
    }

    [Fact]
    public async Task 出す消耗品の頼みにはすぐに指名したものとそのステーションの古い順の在庫を返す()
    {
        var (simulator, target, _, _) = Setup();
        target.Stock[Variety] = [new StationStock(C2, Station2), new StationStock(C1, Station1), new StationStock(new ConsumableId("C-3"), Station1)];
        IStationGateway stations = simulator;

        var picked = await stations.PickAsync(Station1, new StationPickOrder([new PickCount(Variety, 2)], [new ConsumableId("C-9")]), Token);

        Assert.Equal([new ConsumableId("C-9"), C1], picked); // 指名したものも数に入る。ほかのステーションの在庫は出さない
        Assert.Empty(target.Calls);
    }
}
