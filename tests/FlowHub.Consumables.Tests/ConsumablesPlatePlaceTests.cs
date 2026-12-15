using FlowHub.BuildingBlocks;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Consumables.Application;
using FlowHub.Consumables.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Map;
using FlowHub.Map.Contracts;
using FlowHub.Equipment.Contracts;

namespace FlowHub.Consumables.Tests;

/// <summary>
/// プレートに載ったまま置く装置の、置き場所の枚数と、置き場所ごとのストッカーの設定のテスト（docs/domain/consumables.md「装置のストッカー」）。
/// </summary>
public class ConsumablesPlatePlaceTests
{
    private static readonly DeviceSerialNumber Device = new("D1");
    private static readonly ProcessTypeId Cut = new("カット");
    private static readonly ProcessTypeId Peel = new("ピール");
    private static readonly PlateTypeId DicingBladePlate = new("ダイシングブレード用");
    private static readonly PlateTypeId SmallPlate = new("小さいプレート");
    private static readonly VarietyId DicingBladeA = new("DA");
    private static readonly VarietyId DicingBladeB = new("DB");
    private static readonly VarietyId PrecutBoardA = new("PA");
    private static readonly VarietyId GrinderWheelA = new("GA");
    private static readonly IReadOnlySet<PanelId> Panels = new HashSet<PanelId> { new("PD1"), new("PD2") };
    private static readonly CancellationToken None = CancellationToken.None;

    private sealed record Fixture(ConsumablesService Service, RecordingUpstream Upstream);

    /// <summary>
    /// 装置 D1（スロット2つのストッカー1つと、プレートの置き場所2枚）。ダイシングブレードとプリカットボードはカット（ダイシングブレード用プレート、5個）、グラインダーホイールはピール。
    /// 品種 DA と DB はダイシングブレード、PA はプリカットボード、GA はグラインダーホイール。
    /// </summary>
    private static Fixture Setup()
    {
        var upstream = new RecordingUpstream();
        var service = ConsumablesFixture.Create(upstream: upstream);
        service.RegisterDevice(new DeviceLayout(Device, new PanelId("PD1"), [2], PlatePlaces: 2));
        service.RegisterProcessType(Cut);
        service.RegisterProcessType(Peel);
        service.RegisterPlateType(new PlateTypeSettings(DicingBladePlate, 5));
        service.RegisterPlateType(new PlateTypeSettings(SmallPlate, 2));
        service.RegisterKind(new ConsumableKindSettings(ConsumableKind.DicingBlade, Cut, new PlateCarriage(DicingBladePlate)));
        service.RegisterKind(new ConsumableKindSettings(ConsumableKind.PrecutBoard, Cut, new PlateCarriage(DicingBladePlate)));
        service.RegisterKind(new ConsumableKindSettings(ConsumableKind.GrinderWheel, Peel, new CarrierCarriage(new CarrierTypeId("X"), 1)));
        service.RegisterVariety(DicingBladeA, ConsumableKind.DicingBlade);
        service.RegisterVariety(DicingBladeB, ConsumableKind.DicingBlade);
        service.RegisterVariety(PrecutBoardA, ConsumableKind.PrecutBoard);
        service.RegisterVariety(GrinderWheelA, ConsumableKind.GrinderWheel);
        return new Fixture(service, upstream);
    }

    private static PlatePlaceSetting Place(params (VarietyId Variety, int Count)[] counts) =>
        new(counts.ToDictionary(c => c.Variety, c => c.Count));

    private static Task<StockerSettingResult> SetAsync(Fixture f, IReadOnlyDictionary<VarietyId, int> slots, IReadOnlyDictionary<int, PlatePlaceSetting> places) =>
        f.Service.SetStockerSettingAsync(Device, slots, new Dictionary<VarietyId, DevicePriority>(), places, None);

    private static Dictionary<VarietyId, int> NoSlots => [];

    private static DeviceStatus Status(Fixture f) => f.Service.ReadStatuses().Devices.Single(d => d.Device == Device);

    // ---- 装置の構成 ----

    [Fact]
    public async Task プレートの置き場所だけの装置を加えられ構成に置き場所の枚数を出す()
    {
        var f = Setup();
        var only = new DeviceLayout(new DeviceSerialNumber("D2"), new PanelId("PD2"), [], PlatePlaces: 3);

        Assert.Equal(ConfigurationChangeResult.Saved, await f.Service.AddDeviceAsync(only, Panels, None));

        var view = f.Service.ReadConfiguration().Devices.Single(d => d.Device == only.Id);
        Assert.Equal(3, view.PlatePlaces);
        Assert.Empty(view.SlotsPerStocker);
    }

    [Fact]
    public void プレートの置き場所の枚数が負の装置は作れない()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new DeviceLayout(new DeviceSerialNumber("D2"), new PanelId("PD2"), [1], PlatePlaces: -1));
    }

    [Fact]
    public async Task 置き場所を減らすと減った置き場所の設定も消える()
    {
        var f = Setup();
        await SetAsync(f, NoSlots, new Dictionary<int, PlatePlaceSetting> { [1] = Place((DicingBladeA, 2)), [2] = Place((DicingBladeB, 3)) });

        var result = await f.Service.UpdateDeviceAsync(new DeviceLayout(Device, new PanelId("PD1"), [2], PlatePlaces: 1), Panels, None);

        Assert.Equal(ConfigurationChangeResult.Saved, result);
        Assert.Equal([1], Status(f).PlatePlaces.Select(p => p.Place));
        Assert.Equal([new PlaceCount(DicingBladeA, 2)], Status(f).PlatePlaces[0].Counts);
    }

    // ---- 置き場所ごとの設定 ----

    [Fact]
    public async Task 置き場所ごとに品種と個数と優先度を設定し同じ品種を複数の置き場所に設定できる()
    {
        var f = Setup();
        var places = new Dictionary<int, PlatePlaceSetting>
        {
            [1] = Place((DicingBladeB, 2), (DicingBladeA, 3)) with { Priority = DevicePriority.Rank(1) },
            [2] = Place((DicingBladeA, 5)),
        };

        var result = await SetAsync(f, new Dictionary<VarietyId, int> { [GrinderWheelA] = 1 }, places);

        Assert.Equal(StockerSettingResult.Saved, result);
        var status = Status(f);
        Assert.Equal([new StockerLine(GrinderWheelA, 1, 0)], status.Stocker);
        Assert.Equal(
            [
                new PlatePlaceLine(1, [new PlaceCount(DicingBladeA, 3), new PlaceCount(DicingBladeB, 2)]) { Priority = DevicePriority.Rank(1) },
                new PlatePlaceLine(2, [new PlaceCount(DicingBladeA, 5)]),
            ],
            status.PlatePlaces);
    }

    [Fact]
    public void 設定していない置き場所も空の行として出す()
    {
        var f = Setup();

        Assert.Equal([new PlatePlaceLine(1, []), new PlatePlaceLine(2, [])], Status(f).PlatePlaces);
    }

    [Fact]
    public async Task 運び方の合わない品種は断る()
    {
        var f = Setup();

        Assert.Equal(StockerSettingResult.WrongCarriage, await SetAsync(f, new Dictionary<VarietyId, int> { [DicingBladeA] = 1 }, new Dictionary<int, PlatePlaceSetting>()));
        Assert.Equal(StockerSettingResult.WrongCarriage, await SetAsync(f, NoSlots, new Dictionary<int, PlatePlaceSetting> { [1] = Place((GrinderWheelA, 1)) }));
        Assert.Empty(Status(f).Stocker);
    }

    [Fact]
    public async Task 一つの置き場所に違う消耗品の種類を混ぜるのは断る()
    {
        var f = Setup();

        var result = await SetAsync(f, NoSlots, new Dictionary<int, PlatePlaceSetting> { [1] = Place((DicingBladeA, 1), (PrecutBoardA, 1)) });

        Assert.Equal(StockerSettingResult.MixedKinds, result);
        Assert.All(Status(f).PlatePlaces, p => Assert.Empty(p.Counts));
    }

    [Fact]
    public async Task 置き場所の個数の合計が一枚に載る個数を超えるのとない置き場所は断る()
    {
        var f = Setup();

        Assert.Equal(StockerSettingResult.ExceedsPlateCapacity, await SetAsync(f, NoSlots, new Dictionary<int, PlatePlaceSetting> { [1] = Place((DicingBladeA, 4), (DicingBladeB, 2)) }));
        Assert.Equal(StockerSettingResult.Saved, await SetAsync(f, NoSlots, new Dictionary<int, PlatePlaceSetting> { [1] = Place((DicingBladeA, 3), (DicingBladeB, 2)) }));
        Assert.Equal(StockerSettingResult.NoSuchPlace, await SetAsync(f, NoSlots, new Dictionary<int, PlatePlaceSetting> { [3] = Place((DicingBladeA, 1)) }));
        Assert.Equal(StockerSettingResult.NoSuchPlace, await SetAsync(f, NoSlots, new Dictionary<int, PlatePlaceSetting> { [0] = Place((DicingBladeA, 1)) }));
    }

    [Fact]
    public async Task スロットだけの設定を変えても置き場所の設定は残る()
    {
        var f = Setup();
        await SetAsync(f, NoSlots, new Dictionary<int, PlatePlaceSetting> { [1] = Place((DicingBladeA, 2)) });

        Assert.Equal(StockerSettingResult.Saved, await f.Service.SetStockerSettingAsync(Device, new Dictionary<VarietyId, int> { [GrinderWheelA] = 2 }, None));

        Assert.Equal([new PlaceCount(DicingBladeA, 2)], Status(f).PlatePlaces[0].Counts);
    }

    // ---- 構成の変更とのかかわり ----

    [Fact]
    public async Task 置き場所の設定にある品種は使われているので消耗品の種類を変えられず消せない()
    {
        var f = Setup();
        await SetAsync(f, NoSlots, new Dictionary<int, PlatePlaceSetting> { [1] = Place((DicingBladeA, 1)) });

        Assert.Equal(ConfigurationChangeResult.InUse, await f.Service.UpdateVarietyAsync(DicingBladeA, ConsumableKind.PrecutBoard, None));
        Assert.Equal(ConfigurationChangeResult.InUse, await f.Service.DeleteVarietyAsync(DicingBladeA, None));
    }

    [Fact]
    public async Task 品種を消すと置き場所の設定の0個の行も消える()
    {
        var f = Setup();
        await SetAsync(f, NoSlots, new Dictionary<int, PlatePlaceSetting> { [1] = Place((DicingBladeA, 0), (DicingBladeB, 1)) });

        Assert.Equal(ConfigurationChangeResult.Saved, await f.Service.DeleteVarietyAsync(DicingBladeA, None));

        Assert.Equal([new PlaceCount(DicingBladeB, 1)], Status(f).PlatePlaces[0].Counts);
    }

    [Fact]
    public async Task 置き場所の設定が載る個数を超えることになるプレートの種類と消耗品の種類の変更は断る()
    {
        var f = Setup();
        await SetAsync(f, NoSlots, new Dictionary<int, PlatePlaceSetting> { [1] = Place((DicingBladeA, 3)) });

        Assert.Equal(ConfigurationChangeResult.ExceedsStockerSetting, await f.Service.UpdatePlateTypeAsync(new PlateTypeSettings(DicingBladePlate, 2), None));
        Assert.Equal(ConfigurationChangeResult.ExceedsStockerSetting, await f.Service.UpdateKindAsync(new ConsumableKindSettings(ConsumableKind.DicingBlade, Cut, new PlateCarriage(SmallPlate)), None));
        Assert.Equal(ConfigurationChangeResult.Saved, await f.Service.UpdatePlateTypeAsync(new PlateTypeSettings(DicingBladePlate, 3), None));
        Assert.Equal(ConfigurationChangeResult.Saved, await f.Service.UpdateKindAsync(new ConsumableKindSettings(ConsumableKind.PrecutBoard, Cut, new PlateCarriage(SmallPlate)), None));
    }

    [Fact]
    public async Task 段取り替えでは置き場所の設定に1個以上あれば含まれている()
    {
        var f = Setup();
        await SetAsync(f, NoSlots, new Dictionary<int, PlatePlaceSetting> { [2] = Place((DicingBladeA, 1), (DicingBladeB, 0)) });

        await f.Service.ReportSetupRequestedAsync(Device, DicingBladeA, None);
        await f.Service.ReportSetupRequestedAsync(Device, DicingBladeB, None);

        Assert.Equal([(Device, DicingBladeB)], f.Upstream.SetupErrors);
    }
}
