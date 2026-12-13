using FlowHub.Consumables.Contracts;

namespace FlowHub.LayoutSimulator.Tests;

/// <summary>
/// スロットのある装置の動き（<see cref="DeviceDemand"/>）が、取り込む新品と、使い終えたものを戻すスロットを選ぶ決まりのテスト。
/// </summary>
public class SlotChoiceTests
{
    private static readonly VarietyId DicingBlade = new("CUT-A");
    private static readonly VarietyId Grinder = new("GRD-B");

    private static SlotRef Slot(int number) => new(1, number);

    private static StockerSlot Empty(int number) => new(Slot(number), new EmptySlot());

    private static StockerSlot Held(
        int number,
        string id,
        VarietyId? variety = null,
        ConsumableCondition condition = ConsumableCondition.New,
        bool mismatched = false,
        bool discardRequested = false,
        RecoveryState? recovery = null) =>
        new(Slot(number), new OccupiedSlot(new HeldConsumable(
            new ConsumableId(id),
            variety is null ? ConsumableVariety.Unknown : ConsumableVariety.Of(variety),
            condition,
            mismatched,
            discardRequested,
            recovery ?? new NotRecovering())));

    [Fact]
    public void 取り込むのはその品種の照合の合った新品でスロットの番号の小さいもの()
    {
        StockerSlot[] slots =
        [
            Held(5, "C5", DicingBlade),
            Empty(1),
            Held(2, "G2", Grinder),
            Held(3, "C3", DicingBlade),
        ];

        Assert.Equal((new ConsumableId("C3"), Slot(3)), SlotChoice.NextNew(slots, DicingBlade));
    }

    [Fact]
    public void 使った物と照合の合わない物と廃棄や回収が決まった物と品種がわからない物は取り込まない()
    {
        StockerSlot[] slots =
        [
            Held(1, "U1", DicingBlade, condition: ConsumableCondition.Used),
            Held(2, "M2", DicingBlade, mismatched: true),
            Held(3, "D3", DicingBlade, discardRequested: true),
            Held(4, "R4", DicingBlade, recovery: new RecoveryRequested()),
            Held(5, "X5"),
        ];

        Assert.Null(SlotChoice.NextNew(slots, DicingBlade));
    }

    [Fact]
    public void 元のスロットが空いていればそこへ戻す()
    {
        Assert.Equal(Slot(3), SlotChoice.ReturnSlot([Empty(1), Empty(3)], Slot(3)));
    }

    [Fact]
    public void 元のスロットがふさがっていれば空いているスロットの番号の小さいところへ戻す()
    {
        Assert.Equal(Slot(2), SlotChoice.ReturnSlot([Held(3, "C3", DicingBlade), Empty(4), Empty(2)], Slot(3)));
    }

    [Fact]
    public void 空いているスロットがなければ戻すところはない()
    {
        Assert.Null(SlotChoice.ReturnSlot([Held(1, "C1", DicingBlade)], Slot(1)));
    }
}
