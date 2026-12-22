using FlowHub.Consumables.Contracts;
using FlowHub.Consumables.Domain;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.Map.Contracts;

namespace FlowHub.Consumables.Tests;

/// <summary>入れ物を運ぶために要る、消耗品の構成の写し（受け渡す場所と、受けられる入れ物の種類）の決め方。</summary>
public sealed class ContainerSitesTests
{
    private static readonly PlateTypeId Blade = new("BLADE");
    private static readonly PlateTypeId Board = new("BOARD");
    private static readonly StationSerialNumber St1 = new("ST0001");
    private static readonly StationSerialNumber St2 = new("ST0002");
    private static readonly DeviceSerialNumber Aa1 = new("AA0001");
    private static readonly DeviceSerialNumber Bb1 = new("BB0001");

    private static ConsumablesCatalog Catalog()
    {
        var catalog = new ConsumablesCatalog();
        catalog.PutProcessType(new ProcessTypeId("カット"));
        catalog.PutPlateType(new PlateTypeSettings(Board, 5));
        catalog.PutPlateType(new PlateTypeSettings(Blade, 10));
        catalog.PutKind(new ConsumableKindSettings(ConsumableKind.DicingBlade, new ProcessTypeId("カット"), new PlateCarriage(Blade)));
        catalog.PutStation(new StationLayout(St2, new PanelId("S2"), [ConsumableKind.DicingBlade, ConsumableKind.PrecutBoard]));
        catalog.PutStation(new StationLayout(St1, new PanelId("S1"), [ConsumableKind.GrinderWheel]));
        catalog.PutDevice(new DeviceLayout(Bb1, new PanelId("B"), [3]));
        catalog.PutDevice(new DeviceLayout(Aa1, new PanelId("A"), [], PlatePlaces: 2));
        return catalog;
    }

    [Fact]
    public void ステーションはそこで扱う消耗品の種類が使うプレートの種類を受け装置は置き場所があればどの種類も受ける()
    {
        var setup = ContainerSites.Setup(Catalog(), PlateCarrier.Of(new CarrierTypeId("X")));

        Assert.Equal([Blade, Board], setup.Kinds);
        Assert.Equal(PlateCarrier.Of(new CarrierTypeId("X")), setup.Carrier);
        Assert.Equal(
            [
                new ContainerSite(ContainerPlace.Station(St1), new PanelId("S1"), []),
                new ContainerSite(ContainerPlace.Station(St2), new PanelId("S2"), [Blade]), // プリカットボードは、プレートの種類を決めていない
                new ContainerSite(ContainerPlace.Device(Aa1), new PanelId("A"), [Blade, Board]),
                new ContainerSite(ContainerPlace.Device(Bb1), new PanelId("B"), []), // 置き場所がない
            ],
            setup.Sites);
        Assert.True(setup.TryFindSite(ContainerPlace.Device(Aa1), out var site));
        Assert.Equal(new PanelId("A"), site.Panel);
        Assert.False(setup.TryFindSite(ContainerPlace.Device(new DeviceSerialNumber("ZZ0001")), out _));
    }
}
