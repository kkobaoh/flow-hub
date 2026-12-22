using FlowHub.Consumables.Contracts;
using FlowHub.Consumables.Domain;
using FlowHub.Map.Contracts;
using FlowHub.Equipment.Contracts;

namespace FlowHub.Consumables.Tests;

/// <summary>装置の不足と回収の判断のテスト（台帳から中身を集めるところと、照合のエラー・廃棄リクエストの回収）。</summary>
public class DeviceEvaluatorTests
{
    private static readonly DeviceSerialNumber Device = new("D1");
    private static readonly DeviceLayout Layout = new(Device, new PanelId("D"), [4]);
    private static readonly StationSerialNumber Station = new("S1");
    private static readonly VarietyId DrillA = new("DR-A");
    private static readonly ConsumableId A1 = new("A-1");
    private static readonly ConsumableId A2 = new("A-2");
    private static readonly ConsumableId A3 = new("A-3");

    private static SlotRef Slot(int slot) => new(1, slot);

    private static DeviceStockerSetting Setting(int count) =>
        new(new Dictionary<VarietyId, int> { [DrillA] = count }, new Dictionary<VarietyId, DevicePriority>(), new Dictionary<int, PlatePlaceSetting>());

    private static ConsumableLedger Ledger(params (ConsumableId Id, ConsumableLocation Location, ConsumableCondition Condition)[] items)
    {
        var ledger = new ConsumableLedger();
        foreach (var (id, location, condition) in items)
        {
            ledger.Put(new ConsumableItem(id, DrillA, ConsumableKind.GrinderWheel, condition, location));
        }

        return ledger;
    }

    [Fact]
    public void 設定の個数に足りないぶんを不足とし届ける予約と受け渡し部の新品は届ける途中に数える()
    {
        var ledger = Ledger(
            (A1, new InStocker(Device, Slot(1)), ConsumableCondition.New),
            (A2, new AtStation(Station), ConsumableCondition.New),
            (A3, new AtTransferUnit(Device, SlotHint.At(Slot(2))), ConsumableCondition.New));
        ledger.ReserveForDelivery(A2, Device);

        var needs = DeviceEvaluator.Evaluate(Layout, Setting(4), ledger);

        Assert.Equal(1, needs.Shortages[DrillA]); // 4個のうち、1個はあり、2個は届ける途中
        Assert.Equal(1, needs.FreeSlots); // 4スロットのうち、ストッカー1、受け渡し部1、届ける予約1
        Assert.Empty(needs.Recoveries);
    }

    [Fact]
    public void 設定がない装置は不足も回収もなく現物がスロットにある所在不明だけを回収する()
    {
        var ledger = Ledger(
            (A1, new InStocker(Device, Slot(1)), ConsumableCondition.New),
            (A2, new LostInSlot(Device, Slot(2)), ConsumableCondition.New));

        var needs = DeviceEvaluator.Evaluate(Layout, setting: null, ledger);

        Assert.Empty(needs.Shortages);
        Assert.Equal([new DeviceRecovery(A2, ConsumableVariety.Of(DrillA), ConsumableKind.GrinderWheel, RecoveryReason.Mismatch)], needs.Recoveries);
        Assert.Equal(2, needs.FreeSlots);
    }

    [Fact]
    public void 回収の予約をしたものはもう一度回収にしない()
    {
        var ledger = Ledger(
            (A1, new LostInSlot(Device, Slot(1)), ConsumableCondition.New),
            (A2, new InStocker(Device, Slot(2)), ConsumableCondition.Used));
        ledger.RequestDiscard(A2, Device);

        var before = DeviceEvaluator.Evaluate(Layout, Setting(1), ledger);
        ledger.ReserveForRecovery(A1);
        ledger.ReserveForRecovery(A2);
        var after = DeviceEvaluator.Evaluate(Layout, Setting(1), ledger);

        Assert.Equal([(A1, RecoveryReason.Mismatch), (A2, RecoveryReason.Discard)], before.Recoveries.Select(r => (r.Consumable, r.Reason)));
        Assert.Empty(after.Recoveries);
    }

    [Fact]
    public void ほかの装置にあるものは数えない()
    {
        var other = new DeviceSerialNumber("D2");
        var ledger = Ledger(
            (A1, new InStocker(other, Slot(1)), ConsumableCondition.New),
            (A2, new LostInSlot(other, Slot(2)), ConsumableCondition.New));

        var needs = DeviceEvaluator.Evaluate(Layout, Setting(1), ledger);

        Assert.Equal(1, needs.Shortages[DrillA]);
        Assert.Empty(needs.Recoveries);
        Assert.Equal(4, needs.FreeSlots);
    }

    // ---- ストッカーの詰まり（plan.md ST0002） ----

    private static ConsumableLedger FullOfUsed() => Ledger(
        (A1, new InStocker(Device, Slot(1)), ConsumableCondition.Used),
        (A2, new InStocker(Device, Slot(2)), ConsumableCondition.Used),
        (A3, new InStocker(Device, Slot(3)), ConsumableCondition.Used),
        (new ConsumableId("A-4"), new InStocker(Device, Slot(4)), ConsumableCondition.Used));

    [Fact]
    public void 不足があるのに空きがなく空きを作る回収もなければ詰まっている()
    {
        var needs = DeviceEvaluator.Evaluate(Layout, Setting(1), FullOfUsed());

        Assert.Equal(1, needs.Shortages[DrillA]);
        Assert.Equal(0, needs.FreeSlots);
        Assert.True(needs.StockerJammed);
    }

    [Fact]
    public void 空きを作る回収を頼む予定か頼んだものがあれば詰まっていない()
    {
        var toRequest = FullOfUsed();
        toRequest.RequestDiscard(A1, Device);
        var requested = FullOfUsed();
        requested.RequestDiscard(A1, Device);
        requested.ReserveForRecovery(A1);

        Assert.False(DeviceEvaluator.Evaluate(Layout, Setting(1), toRequest).StockerJammed);
        Assert.False(DeviceEvaluator.Evaluate(Layout, Setting(1), requested).StockerJammed);
    }

    [Fact]
    public void 空きがあるか不足がなければ詰まっていない()
    {
        var withSpace = Ledger((A1, new InStocker(Device, Slot(1)), ConsumableCondition.Used));

        Assert.False(DeviceEvaluator.Evaluate(Layout, Setting(1), withSpace).StockerJammed);
        Assert.False(DeviceEvaluator.Evaluate(Layout, Setting(0), FullOfUsed()).StockerJammed);
    }
}
