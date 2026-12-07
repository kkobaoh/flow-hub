using FlowHub.Consumables.Contracts;
using FlowHub.Consumables.Domain;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;

namespace FlowHub.Consumables.Tests;

/// <summary>
/// 消耗品の様子の変わり方から、これまでの動きに残す中身を求めるテスト。
/// </summary>
public class HistoryChangesTests
{
    private static readonly DeviceSerialNumber Dev1 = new("AA0001");
    private static readonly AtStation Station = new(new StationSerialNumber("ST0001"));

    private static ConsumableState State(ConsumableLocation location, ConsumableCondition condition = ConsumableCondition.New, NeedsCheckReason check = NeedsCheckReason.NotNeeded) =>
        new(location, condition, check);

    [Fact]
    public void システムに入ったら外から入ったとし要確認なら要確認になったも残す()
    {
        var changes = HistoryChanges.Between(null, State(Station, check: NeedsCheckReason.UnregisteredId));

        Assert.Equal<HistoryChange>([new Moved(new OutsideSystem(), new InSystem(Station)), new CheckRaised(NeedsCheckReason.UnregisteredId)], changes);
    }

    [Fact]
    public void システムから出たら外へ出たとする()
    {
        Assert.Equal<HistoryChange>([new Moved(new InSystem(Station), new OutsideSystem())], HistoryChanges.Between(State(Station), null));
    }

    [Fact]
    public void 所在と新品中古品が変わったらその順に残す()
    {
        var processing = new InProcessing(Dev1, ProcessingHome.AtSlot(new SlotRef(1, 2)));

        var changes = HistoryChanges.Between(State(new InStocker(Dev1, new SlotRef(1, 2))), State(processing, ConsumableCondition.Used));

        Assert.Equal<HistoryChange>(
            [new Moved(new InSystem(new InStocker(Dev1, new SlotRef(1, 2))), new InSystem(processing)), new ConditionChanged(ConsumableCondition.New, ConsumableCondition.Used)],
            changes);
    }

    [Fact]
    public void 受け渡し部で入れ先のスロットだけ決まったら所在の変化とせず入れ先を決めたとする()
    {
        var changes = HistoryChanges.Between(State(new AtTransferUnit(Dev1, SlotHint.None)), State(new AtTransferUnit(Dev1, SlotHint.At(new SlotRef(2, 1)))));

        Assert.Equal<HistoryChange>([new SlotPlanned(Dev1, new SlotRef(2, 1))], changes);
    }

    [Fact]
    public void 入れ先を決めて受け渡し部に降ろしたら所在の変化と入れ先を決めたの両方を残す()
    {
        var onAgv = new OnAgv(new TransportId(7));
        var unit = new AtTransferUnit(Dev1, SlotHint.At(new SlotRef(1, 1)));

        var changes = HistoryChanges.Between(State(onAgv), State(unit));

        Assert.Equal<HistoryChange>([new Moved(new InSystem(onAgv), new InSystem(unit)), new SlotPlanned(Dev1, new SlotRef(1, 1))], changes);
    }

    [Fact]
    public void 何も変わらなければ残さない()
    {
        Assert.Empty(HistoryChanges.Between(State(Station), State(Station)));
    }

    [Theory]
    [InlineData(NeedsCheckReason.NotNeeded, NeedsCheckReason.IdMismatch, "raised")]
    [InlineData(NeedsCheckReason.IdMismatch, NeedsCheckReason.FoundAfterLost, "raised")]
    [InlineData(NeedsCheckReason.IdMismatch, NeedsCheckReason.NotNeeded, "resolved")]
    public void 要確認になったら新しいわけで残し解けたら解けたとする(NeedsCheckReason before, NeedsCheckReason after, string expected)
    {
        var change = Assert.Single(HistoryChanges.CheckChanges(before, after));

        Assert.Equal(expected == "raised" ? new CheckRaised(after) : new CheckResolved(), change);
    }
}
