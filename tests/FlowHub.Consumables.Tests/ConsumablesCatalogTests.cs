using FlowHub.Consumables.Contracts;
using FlowHub.Consumables.Domain;
using FlowHub.Dispatching.Contracts;
using FlowHub.Map.Contracts;
using FlowHub.Equipment.Contracts;

namespace FlowHub.Consumables.Tests;

/// <summary>構成（加工の種類、プレートの種類、消耗品の種類、品種、装置、ステーション、ストッカーの設定）の決まりのテスト。</summary>
public class ConsumablesCatalogTests
{
    private static readonly DeviceSerialNumber Device = new("D1");
    private static readonly ProcessTypeId Cut = new("カット");
    private static readonly ProcessTypeId Peel = new("ピール");
    private static readonly PlateTypeId Plate = new("PL");
    private static readonly VarietyId CutterA = new("CA");
    private static readonly VarietyId GrindA = new("GA");
    private static readonly VarietyId PeelA = new("PA");
    private static readonly DeviceLayout Layout = new(Device, new PanelId("D"), [2], PlatePlaces: 1);

    private static ConsumableKindSettings CutterOnPlate => new(ConsumableKind.Cutter, Cut, new PlateCarriage(Plate));

    /// <summary>カッターと砥石はプレート（1枚に3個）、ピールは専用 AGV で運ぶ構成。</summary>
    private static ConsumablesCatalog Catalog()
    {
        var catalog = new ConsumablesCatalog();
        catalog.RegisterProcessType(Cut);
        catalog.RegisterProcessType(Peel);
        catalog.RegisterPlateType(new PlateTypeSettings(Plate, 3));
        catalog.RegisterKind(CutterOnPlate);
        catalog.RegisterKind(new ConsumableKindSettings(ConsumableKind.Grindstone, Cut, new PlateCarriage(Plate)));
        catalog.RegisterKind(new ConsumableKindSettings(ConsumableKind.Peeler, Peel, new CarrierCarriage(new CarrierTypeId("CT"), 2)));
        catalog.RegisterVariety(CutterA, ConsumableKind.Cutter);
        catalog.RegisterVariety(GrindA, ConsumableKind.Grindstone);
        catalog.RegisterVariety(PeelA, ConsumableKind.Peeler);
        catalog.RegisterDevice(Layout);
        return catalog;
    }

    private static DeviceStockerSetting Setting(Dictionary<VarietyId, int>? slots = null, Dictionary<VarietyId, int>? place = null, int placeNumber = 1) =>
        new(
            slots ?? [],
            new Dictionary<VarietyId, DevicePriority>(),
            place is null ? new Dictionary<int, PlatePlaceSetting>() : new Dictionary<int, PlatePlaceSetting> { [placeNumber] = new(place) });

    [Fact]
    public void 同じものは2回登録できず登録されていないものは引けない()
    {
        var catalog = Catalog();

        Assert.Throws<InvalidOperationException>(() => catalog.RegisterDevice(Layout));
        Assert.Throws<InvalidOperationException>(() => catalog.RegisterProcessType(Cut));
        Assert.Throws<InvalidOperationException>(() => catalog.RegisterVariety(CutterA, ConsumableKind.Cutter));
        Assert.Throws<InvalidOperationException>(() => catalog.Layout(new DeviceSerialNumber("D9")));
        Assert.Throws<InvalidOperationException>(() => catalog.Station(new StationSerialNumber("S9")));
        Assert.Throws<InvalidOperationException>(() => catalog.VarietyKind(new VarietyId("X")));
        Assert.Equal(ConsumableKind.Cutter, catalog.VarietyKind(CutterA));
        Assert.Equal(Layout, catalog.Layout(Device));
    }

    [Fact]
    public void 消耗品の種類の設定には登録した加工の種類とプレートの種類だけを使える()
    {
        var catalog = new ConsumablesCatalog();
        catalog.RegisterProcessType(Cut);

        Assert.NotNull(catalog.CannotUse(new ConsumableKindSettings(ConsumableKind.Cutter, Peel, new PlateCarriage(Plate)))); // 加工の種類がない
        Assert.NotNull(catalog.CannotUse(CutterOnPlate)); // プレートの種類がない
        Assert.Throws<InvalidOperationException>(() => catalog.RegisterKind(CutterOnPlate));
        Assert.Throws<InvalidOperationException>(() => catalog.RegisterVariety(CutterA, ConsumableKind.Cutter)); // 消耗品の種類を決めていない

        catalog.RegisterPlateType(new PlateTypeSettings(Plate, 3));
        Assert.Null(catalog.CannotUse(CutterOnPlate));
    }

    [Fact]
    public void スロットには専用AGV搬送の品種だけを合計がスロットの数まで設定できる()
    {
        var catalog = Catalog();

        Assert.Null(catalog.Refusal(Layout, Setting(slots: new() { [PeelA] = 2 })));
        Assert.Equal(StockerSettingResult.ExceedsSlots, catalog.Refusal(Layout, Setting(slots: new() { [PeelA] = 3 })));
        Assert.Equal(StockerSettingResult.WrongCarriage, catalog.Refusal(Layout, Setting(slots: new() { [CutterA] = 1 })));
        Assert.Equal(StockerSettingResult.WrongCarriage, catalog.Refusal(Layout, Setting(place: new() { [PeelA] = 1 })));
    }

    [Fact]
    public void 置き場所は装置にある番号だけで同じ消耗品の種類を1枚に載る個数まで設定できる()
    {
        var catalog = Catalog();

        Assert.Null(catalog.Refusal(Layout, Setting(place: new() { [CutterA] = 3 })));
        Assert.Equal(StockerSettingResult.NoSuchPlace, catalog.Refusal(Layout, Setting(place: new() { [CutterA] = 1 }, placeNumber: 2)));
        Assert.Equal(StockerSettingResult.MixedKinds, catalog.Refusal(Layout, Setting(place: new() { [CutterA] = 1, [GrindA] = 1 })));
        Assert.Equal(StockerSettingResult.ExceedsPlateCapacity, catalog.Refusal(Layout, Setting(place: new() { [CutterA] = 4 })));
    }

    [Fact]
    public void プレートに載る個数を減らすと置き場所の設定が超えるかを変える前に確かめられる()
    {
        var catalog = Catalog();
        catalog.PutSetting(Device, Setting(place: new() { [CutterA] = 3 }));

        Assert.False(catalog.PlacesWouldExceed(catalog.KindSettings, _ => 3));
        Assert.True(catalog.PlacesWouldExceed(catalog.KindSettings, _ => 2));

        catalog.RemoveSetting(Device);
        Assert.False(catalog.PlacesWouldExceed(catalog.KindSettings, _ => 2));
    }

    [Fact]
    public void 置き換えと削除は読むところに出る()
    {
        var catalog = Catalog();
        var wider = new DeviceLayout(Device, new PanelId("D"), [4], PlatePlaces: 1);

        catalog.PutDevice(wider);
        catalog.PutPlateType(new PlateTypeSettings(Plate, 5));
        catalog.PutVariety(CutterA, ConsumableKind.Grindstone);
        catalog.RemoveVariety(PeelA);
        catalog.RemoveProcessType(Peel);

        Assert.Equal(wider, catalog.Devices[Device]);
        Assert.Equal(5, catalog.PlateTypes[Plate].Capacity);
        Assert.Equal(ConsumableKind.Grindstone, catalog.VarietyKind(CutterA));
        Assert.False(catalog.Varieties.ContainsKey(PeelA));
        Assert.DoesNotContain(Peel, catalog.ProcessTypes);

        catalog.RemoveDevice(Device);
        Assert.Empty(catalog.Devices);
    }
}
