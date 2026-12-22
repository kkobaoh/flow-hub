using FlowHub.BuildingBlocks;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Consumables.Application;
using FlowHub.Dispatching.Contracts;
using FlowHub.Map;
using FlowHub.Map.Contracts;
using FlowHub.Consumables.Contracts;
using FlowHub.Equipment.Contracts;

namespace FlowHub.Consumables.Tests;

/// <summary>
/// 消耗品の構成（加工の種類、消耗品の種類、プレートの種類、品種、入庫の予定）を、動いている間に加える・変える・消すテスト。
/// </summary>
public class ConsumablesConfigurationTests
{
    private static readonly DeviceSerialNumber Device = new("D1");
    private static readonly StationSerialNumber Station = new("S1");
    private static readonly ProcessTypeId Process = new("P");
    private static readonly ProcessTypeId OtherProcess = new("Q");
    private static readonly VarietyId VarietyA = new("A");
    private static readonly VarietyId VarietyB = new("B");
    private static readonly CancellationToken None = CancellationToken.None;

    private sealed record Fixture(ConsumablesService Service, RecordingPersistence Saved, RecordingPublisher Events, RecordingUpstream Upstream);

    /// <summary>
    /// 装置 D1（スロット4つ）、ステーション S1、加工の種類 P と Q、プレートの種類 PL（4個）。
    /// グラインダーホイールは P（キャリア X、2個）、ダイシングブレードは Q（プレート PL）、プリカットボードはまだ決めていない。品種 A、B はグラインダーホイール。
    /// </summary>
    private static Fixture Setup()
    {
        var saved = new RecordingPersistence();
        var events = new RecordingPublisher();
        var upstream = new RecordingUpstream();
        var service = ConsumablesFixture.Create(upstream: upstream, publisher: events, persistence: saved);
        service.RegisterDevice(new DeviceLayout(Device, new PanelId("D"), SlotsPerStocker: [4]));
        service.RegisterStation(new StationLayout(Station, new PanelId("S"), [ConsumableKind.GrinderWheel]));
        service.RegisterProcessType(Process);
        service.RegisterKind(new ConsumableKindSettings(ConsumableKind.GrinderWheel, Process, new CarrierCarriage(new CarrierTypeId("X"), 2)));
        service.RegisterProcessType(OtherProcess);
        service.RegisterPlateType(new PlateTypeSettings(new PlateTypeId("PL"), 4));
        service.RegisterKind(new ConsumableKindSettings(ConsumableKind.DicingBlade, OtherProcess, new PlateCarriage(new PlateTypeId("PL"))));
        service.RegisterVariety(VarietyA, ConsumableKind.GrinderWheel);
        service.RegisterVariety(VarietyB, ConsumableKind.GrinderWheel);
        return new Fixture(service, saved, events, upstream);
    }

    private static Task<ManualEntryResult> StockAsync(Fixture f, string id, VarietyId variety) =>
        f.Service.RegisterManuallyAsync(new ConsumableId(id), variety, ConsumableCondition.New, new AtStation(Station), new OperatorName("tester"), None);

    // ---- 加工の種類 ----

    [Fact]
    public async Task 加工の種類を加えると保存する()
    {
        var f = Setup();

        var result = await f.Service.AddProcessTypeAsync(new ProcessTypeId("R"), None);

        Assert.Equal(ConfigurationChangeResult.Saved, result);
        Assert.Equal(["process R"], f.Saved.Calls);
        Assert.Equal([Process, OtherProcess, new ProcessTypeId("R")], f.Service.ReadConfiguration().ProcessTypes);
        Assert.Single(f.Events.Published.OfType<StockChanged>());
    }

    [Fact]
    public async Task 同じ名前の加工の種類は加えるのを断る()
    {
        var f = Setup();

        Assert.Equal(ConfigurationChangeResult.AlreadyRegistered, await f.Service.AddProcessTypeAsync(Process, None));
        Assert.Empty(f.Saved.Calls);
        Assert.Empty(f.Events.Published);
    }

    [Fact]
    public async Task 消耗品の種類を入れていない加工の種類は消せる()
    {
        var f = Setup();
        await f.Service.AddProcessTypeAsync(new ProcessTypeId("R"), None);

        var result = await f.Service.DeleteProcessTypeAsync(new ProcessTypeId("R"), None);

        Assert.Equal(ConfigurationChangeResult.Saved, result);
        Assert.Contains("process- R", f.Saved.Calls);
        Assert.Equal([Process, OtherProcess], f.Service.ReadConfiguration().ProcessTypes);
    }

    [Fact]
    public async Task 消耗品の種類を入れた加工の種類は品種がなくても消すのを断る()
    {
        var f = Setup();

        Assert.Equal(ConfigurationChangeResult.InUse, await f.Service.DeleteProcessTypeAsync(OtherProcess, None));
        Assert.Equal(ConfigurationChangeResult.NotFound, await f.Service.DeleteProcessTypeAsync(new ProcessTypeId("R"), None));
        Assert.Empty(f.Saved.Calls);
    }

    // ---- 消耗品の種類 ----

    [Fact]
    public void 消耗品の種類はコードで決めた順にすべて出し決めていないものも出す()
    {
        var f = Setup();

        var kinds = f.Service.ReadConfiguration().Kinds;

        Assert.Equal([ConsumableKind.DicingBlade, ConsumableKind.PrecutBoard, ConsumableKind.GrinderWheel], kinds.Select(k => k.Kind));
        Assert.Equal(KindSetup.NotSetUp, kinds.Single(k => k.Kind == ConsumableKind.PrecutBoard).Setup);
        var grinderWheel = kinds.Single(k => k.Kind == ConsumableKind.GrinderWheel);
        Assert.True(grinderWheel.HasVarieties);
        Assert.Equal(Process, Assert.IsType<KindSetUp>(grinderWheel.Setup).Settings.ProcessType);
        Assert.False(kinds.Single(k => k.Kind == ConsumableKind.DicingBlade).HasVarieties);
    }

    [Fact]
    public async Task まだ決めていない消耗品の種類を決めると品種を加えられるようになる()
    {
        var f = Setup();
        var settings = new ConsumableKindSettings(ConsumableKind.PrecutBoard, OtherProcess, new PlateCarriage(new PlateTypeId("PL")));
        Assert.Equal(ConfigurationChangeResult.NotFound, await f.Service.AddVarietyAsync(new VarietyId("G"), ConsumableKind.PrecutBoard, None));

        var result = await f.Service.UpdateKindAsync(settings, None);

        Assert.Equal(ConfigurationChangeResult.Saved, result);
        Assert.Equal(["kind precutBoard Q PL"], f.Saved.Calls);
        Assert.Equal(settings, f.Service.SettingsOf(ConsumableKind.PrecutBoard));
        Assert.Equal(ConfigurationChangeResult.Saved, await f.Service.AddVarietyAsync(new VarietyId("G"), ConsumableKind.PrecutBoard, None));
    }

    [Fact]
    public async Task 品種のある消耗品の種類はキャリアの設定は変えられるが加工の種類は変えられない()
    {
        var f = Setup();

        var carrier = await f.Service.UpdateKindAsync(new ConsumableKindSettings(ConsumableKind.GrinderWheel, Process, new CarrierCarriage(new CarrierTypeId("Z"), 5)), None);
        var process = await f.Service.UpdateKindAsync(new ConsumableKindSettings(ConsumableKind.GrinderWheel, OtherProcess, new CarrierCarriage(new CarrierTypeId("Z"), 5)), None);

        Assert.Equal(ConfigurationChangeResult.Saved, carrier);
        Assert.Equal(ConfigurationChangeResult.InUse, process);
        Assert.Equal(["kind grinderWheel P Z 5"], f.Saved.Calls);
        Assert.Equal(new CarrierCarriage(new CarrierTypeId("Z"), 5), f.Service.SettingsOf(ConsumableKind.GrinderWheel).Carriage);
        Assert.Equal([new CarrierTypeId("Z")], f.Service.CarrierTypes);
    }

    [Fact]
    public async Task 品種のない消耗品の種類は加工の種類を変えられる()
    {
        var f = Setup();

        var result = await f.Service.UpdateKindAsync(new ConsumableKindSettings(ConsumableKind.DicingBlade, Process, new PlateCarriage(new PlateTypeId("PL"))), None);

        Assert.Equal(ConfigurationChangeResult.Saved, result);
        Assert.Equal(Process, f.Service.SettingsOf(ConsumableKind.DicingBlade).ProcessType);
    }

    [Fact]
    public async Task 登録していない加工の種類やプレートの種類では消耗品の種類を決めるのを断る()
    {
        var f = Setup();

        Assert.Equal(ConfigurationChangeResult.NotFound, await f.Service.UpdateKindAsync(
            new ConsumableKindSettings(ConsumableKind.PrecutBoard, new ProcessTypeId("R"), new PlateCarriage(new PlateTypeId("PL"))), None));
        Assert.Equal(ConfigurationChangeResult.NotFound, await f.Service.UpdateKindAsync(
            new ConsumableKindSettings(ConsumableKind.PrecutBoard, OtherProcess, new PlateCarriage(new PlateTypeId("NONE"))), None));
        Assert.Empty(f.Saved.Calls);
        Assert.Equal(KindSetup.NotSetUp, f.Service.ReadConfiguration().Kinds.Single(k => k.Kind == ConsumableKind.PrecutBoard).Setup);
    }

    [Fact]
    public void 消耗品の種類の運び方に合わない設定は作れない()
    {
        Assert.Throws<ArgumentException>(() => new ConsumableKindSettings(ConsumableKind.GrinderWheel, Process, new PlateCarriage(new PlateTypeId("PL"))));
        Assert.Throws<ArgumentException>(() => new ConsumableKindSettings(ConsumableKind.DicingBlade, Process, new CarrierCarriage(new CarrierTypeId("X"), 1)));
    }

    // ---- プレートの種類 ----

    [Fact]
    public async Task プレートの種類を加えて変えて使っていなければ消せる()
    {
        var f = Setup();
        var plate = new PlateTypeId("PL2");

        Assert.Equal(ConfigurationChangeResult.Saved, await f.Service.AddPlateTypeAsync(new PlateTypeSettings(plate, 3), None));
        Assert.Equal(ConfigurationChangeResult.AlreadyRegistered, await f.Service.AddPlateTypeAsync(new PlateTypeSettings(plate, 9), None));
        Assert.Equal(ConfigurationChangeResult.Saved, await f.Service.UpdatePlateTypeAsync(new PlateTypeSettings(plate, 6), None));
        Assert.Equal(6, f.Service.ReadConfiguration().PlateTypes.Single(p => p.Settings.Id == plate).Settings.Capacity);
        Assert.Equal(ConfigurationChangeResult.Saved, await f.Service.DeletePlateTypeAsync(plate, None));

        Assert.Equal(["plate PL2 3", "plate PL2 6", "plate- PL2"], f.Saved.Calls);
        Assert.DoesNotContain(f.Service.ReadConfiguration().PlateTypes, p => p.Settings.Id == plate);
    }

    [Fact]
    public async Task 消耗品の種類が使っているプレートの種類は消すのを断り兼用もできる()
    {
        var f = Setup();
        await f.Service.UpdateKindAsync(new ConsumableKindSettings(ConsumableKind.PrecutBoard, OtherProcess, new PlateCarriage(new PlateTypeId("PL"))), None);
        f.Saved.Calls.Clear();

        Assert.Equal(ConfigurationChangeResult.InUse, await f.Service.DeletePlateTypeAsync(new PlateTypeId("PL"), None));
        Assert.Equal(ConfigurationChangeResult.NotFound, await f.Service.DeletePlateTypeAsync(new PlateTypeId("NONE"), None));
        Assert.Equal(ConfigurationChangeResult.NotFound, await f.Service.UpdatePlateTypeAsync(new PlateTypeSettings(new PlateTypeId("NONE"), 1), None));
        Assert.Empty(f.Saved.Calls);
        Assert.Equal(
            [ConsumableKind.DicingBlade, ConsumableKind.PrecutBoard],
            f.Service.ReadConfiguration().PlateTypes.Single(p => p.Settings.Id == new PlateTypeId("PL")).UsedBy);
    }

    // ---- 品種 ----

    [Fact]
    public async Task 品種を加えると保存する()
    {
        var f = Setup();
        var variety = new VarietyId("C");

        var result = await f.Service.AddVarietyAsync(variety, ConsumableKind.DicingBlade, None);

        Assert.Equal(ConfigurationChangeResult.Saved, result);
        Assert.Contains("variety C dicingBlade", f.Saved.Calls);
        Assert.Equal(ConsumableKind.DicingBlade, f.Service.KindOf(variety));
        Assert.Single(f.Events.Published.OfType<StockChanged>());
    }

    [Fact]
    public async Task 同じ名前の品種と決めていない消耗品の種類の品種は加えるのを断る()
    {
        var f = Setup();

        Assert.Equal(ConfigurationChangeResult.AlreadyRegistered, await f.Service.AddVarietyAsync(VarietyA, ConsumableKind.DicingBlade, None));
        Assert.Equal(ConfigurationChangeResult.NotFound, await f.Service.AddVarietyAsync(new VarietyId("C"), ConsumableKind.PrecutBoard, None));
        Assert.Empty(f.Saved.Calls);
        Assert.Equal(ConsumableKind.GrinderWheel, f.Service.KindOf(VarietyA));
    }

    [Fact]
    public async Task 使われていない品種は消耗品の種類を変えられる()
    {
        var f = Setup();

        var result = await f.Service.UpdateVarietyAsync(VarietyB, ConsumableKind.DicingBlade, None);

        Assert.Equal(ConfigurationChangeResult.Saved, result);
        Assert.Equal(ConsumableKind.DicingBlade, f.Service.KindOf(VarietyB));
        Assert.Contains("variety B dicingBlade", f.Saved.Calls);
    }

    [Fact]
    public async Task 消耗品の記録にある品種は消耗品の種類を変えるのも消すのも断る()
    {
        var f = Setup();
        Assert.Equal(ManualEntryResult.Saved, await StockAsync(f, "C1", VarietyA));
        f.Saved.Calls.Clear();

        Assert.Equal(ConfigurationChangeResult.InUse, await f.Service.UpdateVarietyAsync(VarietyA, ConsumableKind.DicingBlade, None));
        Assert.Equal(ConfigurationChangeResult.InUse, await f.Service.DeleteVarietyAsync(VarietyA, None));
        Assert.Equal(ConsumableKind.GrinderWheel, f.Service.KindOf(VarietyA));
        Assert.Empty(f.Saved.Calls);
    }

    [Fact]
    public async Task ストッカーの設定で1個以上にしている品種は消耗品の種類を変えるのも消すのも断る()
    {
        var f = Setup();
        await f.Service.SetStockerSettingAsync(Device, new Dictionary<VarietyId, int> { [VarietyA] = 1 }, None);
        f.Saved.Calls.Clear();

        Assert.Equal(ConfigurationChangeResult.InUse, await f.Service.UpdateVarietyAsync(VarietyA, ConsumableKind.DicingBlade, None));
        Assert.Equal(ConfigurationChangeResult.InUse, await f.Service.DeleteVarietyAsync(VarietyA, None));
        Assert.Empty(f.Saved.Calls);
    }

    [Fact]
    public async Task ストッカーの設定で0個の品種は使っていない扱いで消すと設定の0の行も消える()
    {
        var f = Setup();
        await f.Service.SetStockerSettingAsync(Device, new Dictionary<VarietyId, int> { [VarietyA] = 0, [VarietyB] = 2 }, None);
        f.Saved.Calls.Clear();

        var result = await f.Service.DeleteVarietyAsync(VarietyA, None);

        Assert.Equal(ConfigurationChangeResult.Saved, result);
        Assert.Equal(["variety- A"], f.Saved.Calls);
        var configuration = f.Service.ReadConfiguration();
        Assert.DoesNotContain(configuration.Varieties, v => v.Variety == VarietyA);
        Assert.Equal([new StockerLine(VarietyB, 2, 0)], f.Service.ReadStatuses().Devices.Single().Stocker);
    }

    [Fact]
    public async Task 品種を消すと入庫の予定も一緒に消えそのIDは未登録として入庫する()
    {
        var f = Setup();
        f.Service.RegisterExpectedArrival(new ConsumableId("C9"), VarietyB);
        f.Saved.Calls.Clear();

        Assert.Equal(ConfigurationChangeResult.Saved, await f.Service.DeleteVarietyAsync(VarietyB, None));
        Assert.Equal(["variety- B"], f.Saved.Calls);

        await f.Service.ReportReadAtStationAsync(Station, new ConsumableId("C9"), None);
        var view = f.Service.GetConsumable(new ConsumableId("C9"));
        Assert.Null(view.Variety);
        Assert.True(view.NeedsCheck);
    }

    [Fact]
    public async Task 品種を消すと補充を頼んだ数も忘れる()
    {
        var f = Setup();
        await f.Service.RequestReplenishmentAsync(VarietyB, 2, None);

        Assert.Equal(ConfigurationChangeResult.Saved, await f.Service.DeleteVarietyAsync(VarietyB, None));
        Assert.Equal(ConfigurationChangeResult.Saved, await f.Service.AddVarietyAsync(VarietyB, ConsumableKind.GrinderWheel, None));
        await f.Service.RequestReplenishmentAsync(VarietyB, 2, None);

        Assert.Equal([(VarietyB, 2), (VarietyB, 2)], f.Upstream.Replenishments);
    }

    [Fact]
    public async Task 登録していない品種は変えるのも消すのも断る()
    {
        var f = Setup();
        var unknown = new VarietyId("C");

        Assert.Equal(ConfigurationChangeResult.NotFound, await f.Service.UpdateVarietyAsync(unknown, ConsumableKind.GrinderWheel, None));
        Assert.Equal(ConfigurationChangeResult.NotFound, await f.Service.UpdateVarietyAsync(VarietyB, ConsumableKind.PrecutBoard, None));
        Assert.Equal(ConfigurationChangeResult.NotFound, await f.Service.DeleteVarietyAsync(unknown, None));
        Assert.Empty(f.Saved.Calls);
    }

    // ---- 入庫の予定 ----

    [Fact]
    public async Task 入庫の予定を加えて外せる()
    {
        var f = Setup();
        var id = new ConsumableId("C5");

        Assert.Equal(ConfigurationChangeResult.Saved, await f.Service.AddExpectedArrivalAsync(id, VarietyA, None));
        Assert.Equal([id], f.Service.ReadConfiguration().Varieties.Single(v => v.Variety == VarietyA).ExpectedIds);

        Assert.Equal(ConfigurationChangeResult.Saved, await f.Service.RemoveExpectedArrivalAsync(id, None));
        Assert.Empty(f.Service.ReadConfiguration().Varieties.Single(v => v.Variety == VarietyA).ExpectedIds);
        Assert.Equal(["arrival+ C5 A", "arrival- C5"], f.Saved.Calls);
        Assert.Equal(2, f.Events.Published.OfType<StockChanged>().Count());
    }

    [Fact]
    public async Task 入庫の予定にあるIDと消耗品の記録にあるIDは加えるのを断る()
    {
        var f = Setup();
        Assert.Equal(ConfigurationChangeResult.Saved, await f.Service.AddExpectedArrivalAsync(new ConsumableId("C5"), VarietyA, None));
        Assert.Equal(ManualEntryResult.Saved, await StockAsync(f, "C1", VarietyA));
        f.Saved.Calls.Clear();

        Assert.Equal(ConfigurationChangeResult.AlreadyRegistered, await f.Service.AddExpectedArrivalAsync(new ConsumableId("C5"), VarietyB, None));
        Assert.Equal(ConfigurationChangeResult.AlreadyRegistered, await f.Service.AddExpectedArrivalAsync(new ConsumableId("C1"), VarietyB, None));
        Assert.Equal(ConfigurationChangeResult.NotFound, await f.Service.AddExpectedArrivalAsync(new ConsumableId("C6"), new VarietyId("C"), None));
        Assert.Empty(f.Saved.Calls);
    }

    [Fact]
    public async Task 入庫の予定にないIDは外すのを断る()
    {
        var f = Setup();
        Assert.Equal(ManualEntryResult.Saved, await StockAsync(f, "C1", VarietyA));
        f.Saved.Calls.Clear();

        Assert.Equal(ConfigurationChangeResult.NotFound, await f.Service.RemoveExpectedArrivalAsync(new ConsumableId("C1"), None));
        Assert.Equal(ConfigurationChangeResult.NotFound, await f.Service.RemoveExpectedArrivalAsync(new ConsumableId("C2"), None));
        Assert.Empty(f.Saved.Calls);
    }

    // ---- 読む ----

    [Fact]
    public async Task 構成を読むと加工の種類と品種ごとの入庫の予定記録にあるID使われているかがIDの順に出る()
    {
        var f = Setup();
        await f.Service.AddExpectedArrivalAsync(new ConsumableId("C7"), VarietyA, None);
        await f.Service.AddExpectedArrivalAsync(new ConsumableId("C5"), VarietyA, None);
        await StockAsync(f, "C2", VarietyA);
        await StockAsync(f, "C1", VarietyA);

        var configuration = f.Service.ReadConfiguration();

        Assert.Equal([Process, OtherProcess], configuration.ProcessTypes);
        Assert.Equal([VarietyA, VarietyB], configuration.Varieties.Select(v => v.Variety));
        var a = configuration.Varieties[0];
        Assert.Equal(ConsumableKind.GrinderWheel, a.Kind);
        Assert.Equal([new ConsumableId("C5"), new ConsumableId("C7")], a.ExpectedIds);
        Assert.Equal([new ConsumableId("C1"), new ConsumableId("C2")], a.StockedIds);
        Assert.True(a.InUse);
        Assert.False(configuration.Varieties[1].InUse);
    }
}
