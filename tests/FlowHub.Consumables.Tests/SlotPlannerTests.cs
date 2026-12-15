using FlowHub.Consumables.Contracts;
using FlowHub.Consumables.Domain;
using FlowHub.Dispatching.Contracts;
using FlowHub.Map.Contracts;
using FlowHub.Equipment.Contracts;

namespace FlowHub.Consumables.Tests;

/// <summary>装置のストッカーのスロットの決め方のテスト（docs/domain/consumables.md「装置のストッカー」）。</summary>
public class SlotPlannerTests
{
    private static readonly DeviceSerialNumber Device = new("D1");
    private static readonly DeviceSerialNumber Other = new("D2");
    private static readonly DeviceLayout Layout = new(Device, new PanelId("D"), [3]);
    private static readonly VarietyId DrillA = new("DR-A");
    private static readonly ConsumableId A1 = new("A-1");
    private static readonly ConsumableId A2 = new("A-2");
    private static readonly ConsumableId A3 = new("A-3");
    private static readonly TransportId Transport = new(1);

    private static SlotRef Slot(int slot) => new(1, slot);

    private static ConsumableItem Item(ConsumableId id, ConsumableLocation location) =>
        new(id, DrillA, ConsumableKind.GrinderWheel, ConsumableCondition.New, location);

    private static PendingTransfer Unloading(DeviceSerialNumber device, ConsumableId id, SlotRef slot) =>
        new(new TransferEnd.Stocker(device, new Dictionary<ConsumableId, SlotRef> { [id] = slot }), TransferSide.Unload, [id]);

    [Fact]
    public void 降ろすときは空いているうち番号が一番小さいスロットから入れ先に決める()
    {
        ConsumableItem[] items = [Item(A1, new InStocker(Device, Slot(1)))];

        var decided = Assert.IsType<SlotsDecided>(SlotPlanner.Decide(Layout, TransferSide.Unload, [A2, A3], items, []));

        Assert.Equal([new CargoSlot(A2, Slot(2)), new CargoSlot(A3, Slot(3))], decided.Slots);
    }

    [Fact]
    public void 入れ先に決めたスロットと現物がある所在不明のスロットは使わない()
    {
        ConsumableItem[] items = [Item(A1, new LostInSlot(Device, Slot(1)))];
        PendingTransfer[] pending = [Unloading(Device, A2, Slot(2)), Unloading(Other, A2, Slot(3))]; // ほかの装置の入れ先は関係ない

        var decided = Assert.IsType<SlotsDecided>(SlotPlanner.Decide(Layout, TransferSide.Unload, [A3], items, pending));

        Assert.Equal([new CargoSlot(A3, Slot(3))], decided.Slots);
    }

    [Fact]
    public void 取り込み中の元のスロットは空いているスロットが足りないときだけ使う()
    {
        ConsumableItem[] items = [Item(A1, new InProcessing(Device, ProcessingHome.AtSlot(Slot(1))))];

        var one = Assert.IsType<SlotsDecided>(SlotPlanner.Decide(Layout, TransferSide.Unload, [A2], items, []));
        var three = Assert.IsType<SlotsDecided>(SlotPlanner.Decide(Layout, TransferSide.Unload, [A2, A3, new ConsumableId("A-4")], items, []));

        Assert.Equal(Slot(2), one.Slots[0].Slot);
        Assert.Equal([Slot(2), Slot(3), Slot(1)], three.Slots.Select(s => s.Slot));
    }

    [Fact]
    public void 空いているスロットが足りなければ断る()
    {
        ConsumableItem[] items = [Item(A1, new InStocker(Device, Slot(1))), Item(A2, new AtTransferUnit(Device, SlotHint.At(Slot(2))))];

        var refused = Assert.IsType<SlotsRefused>(SlotPlanner.Decide(Layout, TransferSide.Unload, [A3, new ConsumableId("A-4")], items, []));

        Assert.Equal(TransferRefusalReason.NotEnoughFreeSlots, refused.Reason);
        Assert.Equal(2, refused.Consumables.Count);
    }

    [Fact]
    public void 積むときはストッカーか現物がある所在不明のスロットから取り出しなければ断る()
    {
        ConsumableItem[] items = [Item(A1, new InStocker(Device, Slot(2))), Item(A2, new LostInSlot(Device, Slot(3))), Item(A3, new InStocker(Other, Slot(1)))];

        var decided = Assert.IsType<SlotsDecided>(SlotPlanner.Decide(Layout, TransferSide.Load, [A1, A2], items, []));
        var refused = Assert.IsType<SlotsRefused>(SlotPlanner.Decide(Layout, TransferSide.Load, [A1, A3, new ConsumableId("X-9")], items, []));

        Assert.Equal([new CargoSlot(A1, Slot(2)), new CargoSlot(A2, Slot(3))], decided.Slots);
        Assert.Equal(TransferRefusalReason.NotInStocker, refused.Reason);
        Assert.Equal([A3, new ConsumableId("X-9")], refused.Consumables); // ほかの装置のものと、登録されていないもの
    }

    [Fact]
    public void スロットがふさがっているかは自分を除き取り込み中の元のスロットは空きとする()
    {
        ConsumableItem[] items = [Item(A1, new InStocker(Device, Slot(1))), Item(A2, new InProcessing(Device, ProcessingHome.AtSlot(Slot(2))))];
        PendingTransfer[] pending = [Unloading(Device, A3, Slot(3))];

        Assert.True(SlotPlanner.IsTaken(new InStocker(Device, Slot(1)), except: null, items, pending));
        Assert.False(SlotPlanner.IsTaken(new InStocker(Device, Slot(1)), except: A1, items, pending));
        Assert.False(SlotPlanner.IsTaken(new InStocker(Device, Slot(2)), except: null, items, pending));
        Assert.True(SlotPlanner.IsTaken(new InStocker(Device, Slot(3)), except: null, items, pending)); // 届ける入れ先に決めた
        Assert.False(SlotPlanner.IsTaken(new InStocker(Other, Slot(1)), except: null, items, pending));
    }

    [Fact]
    public void ふさがっているスロットには加工中の元のスロットと受け渡しで決めたスロットも入る()
    {
        ConsumableItem[] items = [Item(A1, new InStocker(Device, Slot(1))), Item(A2, new InProcessing(Device, ProcessingHome.AtSlot(Slot(2)))), Item(A3, new InStocker(Other, Slot(3)))];
        PendingTransfer[] pending = [Unloading(Device, A3, Slot(3))];

        Assert.Equal([Slot(1), Slot(2), Slot(3)], SlotPlanner.Occupied(Device, items, pending).Order());
        Assert.Equal([Slot(3)], SlotPlanner.Occupied(Other, items, []));
    }

    [Fact]
    public void 受け渡しのあとの所在は積んだらAGVの中で降ろしたら相手で決まる()
    {
        var atDevice = Unloading(Device, A1, Slot(2));
        var atStation = new PendingTransfer(new TransferEnd.Station(new StationSerialNumber("S1")), TransferSide.Unload, [A1]);
        var plate = new PendingTransfer(new TransferEnd.PlatePlace(Device, 2), TransferSide.Unload, [A1]) { Plate = new PlateRequestId(1) };

        Assert.Equal(new OnAgv(Transport), (atDevice with { Side = TransferSide.Load }).LocationAfter(Transport, A1));
        Assert.Equal(new AtTransferUnit(Device, SlotHint.At(Slot(2))), atDevice.LocationAfter(Transport, A1));
        Assert.Equal(new AtTransferUnit(Device, SlotHint.None), atDevice.LocationAfter(Transport, A2)); // 入れ先を決めていないもの
        Assert.Equal(new AtStation(new StationSerialNumber("S1")), atStation.LocationAfter(Transport, A1));
        Assert.Equal(new OnPlate(Device, 2), plate.LocationAfter(Transport, A1));
    }
}
