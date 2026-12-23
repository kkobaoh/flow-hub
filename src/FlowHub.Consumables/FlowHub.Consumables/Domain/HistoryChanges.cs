using FlowHub.Consumables.Contracts;

namespace FlowHub.Consumables.Domain;

/// <summary>
/// これまでの動きに残す、消耗品の様子（所在、新品・中古品、要確認のわけ）。
/// </summary>
internal sealed record HistorySnapshot(ConsumableLocation Location, ConsumableCondition Condition, NeedsCheckReason Check);

/// <summary>
/// 消耗品の様子の変わり方から、これまでの動きに残す中身を求める。
/// </summary>
internal static class HistoryChanges
{
    /// <summary>
    /// 様子の変わり方（所在、新品・中古品、入れ先のスロット、要確認の順）。
    /// </summary>
    /// <param name="before">変わる前。システムの外から入ったなら null。</param>
    /// <param name="after">変わったあと。システムの外に出たなら null。</param>
    /// <param name="exit">システムの外に出たときの行き先（省けば、システムの外。廃棄したなら <see cref="DiscardedFrom"/>）。</param>
    public static IReadOnlyList<HistoryChange> Between(HistorySnapshot? before, HistorySnapshot? after, HistoryPlace? exit = null)
    {
        var changes = new List<HistoryChange>();
        if (!SamePlace(before?.Location, after?.Location))
        {
            changes.Add(new Moved(Place(before?.Location), after is null && exit is not null ? exit : Place(after?.Location)));
        }

        if (before is not null && after is not null && before.Condition != after.Condition)
        {
            changes.Add(new ConditionChanged(before.Condition, after.Condition));
        }

        if (after?.Location is AtTransferUnit { PlannedSlot: KnownSlot { Slot: var slot } } unit
            && !(before?.Location is AtTransferUnit previous && previous.Device == unit.Device && previous.PlannedSlot == SlotHint.At(slot)))
        {
            changes.Add(new SlotPlanned(unit.Device, slot));
        }

        changes.AddRange(CheckChanges(before?.Check ?? NeedsCheckReason.NotNeeded, after?.Check ?? NeedsCheckReason.NotNeeded));
        return changes;
    }

    /// <summary>要確認の変わり方。要確認でなくなれば「解けた」、わけが変われば、新しいわけで「なった」。</summary>
    public static IReadOnlyList<HistoryChange> CheckChanges(NeedsCheckReason before, NeedsCheckReason after) =>
        before == after ? []
        : after == NeedsCheckReason.NotNeeded ? [new CheckResolved()]
        : [new CheckRaised(after)];

    /// <summary>同じ所在か。受け渡し部の入れ先のスロットだけが違うなら、同じ所在とみなす（入れ先を決めたことは別に残す）。</summary>
    private static bool SamePlace(ConsumableLocation? before, ConsumableLocation? after) =>
        (before, after) switch
        {
            (null, null) => true,
            (AtTransferUnit a, AtTransferUnit b) => a.Device == b.Device,
            _ => Equals(before, after),
        };

    private static HistoryPlace Place(ConsumableLocation? location) =>
        location is null ? new OutsideSystem() : new InSystem(location);
}
