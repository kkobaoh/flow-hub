using FlowHub.Equipment.Contracts;

namespace FlowHub.Consumables.Contracts;

/// <summary>
/// 操作した利用者（そのときのログイン名）。消耗品のこれまでの動きに残す。
/// </summary>
public sealed record OperatorName
{
    public OperatorName(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        Value = value;
    }

    public string Value { get; }

    public override string ToString() => Value;
}

/// <summary>
/// 消耗品のこれまでの動きの1件（docs/domain/consumables.md「消耗品のこれまでの動き」）。
/// </summary>
/// <param name="Consumable">消耗品の ID。削除したあとも、同じ ID で残す。</param>
/// <param name="At">起きた日時。</param>
/// <param name="Change">何が起きたか。</param>
public sealed record ConsumableHistoryEntry(ConsumableId Consumable, DateTimeOffset At, HistoryChange Change);

/// <summary>
/// これまでの動きの種類（画面で、種類ごとに出す・出さないを選ぶ）。
/// </summary>
public enum HistoryCategory
{
    /// <summary>所在の変化。</summary>
    Location,

    /// <summary>手入力（登録・修正・削除、ステーションでの修正）。</summary>
    ManualEntry,

    /// <summary>新品・中古品の変化。</summary>
    Condition,

    /// <summary>指名と、指名の取り消し。</summary>
    Designation,

    /// <summary>入れ先のスロットを決めた。</summary>
    PlannedSlot,

    /// <summary>要確認になった・解けた。</summary>
    Check,

    /// <summary>出庫を頼んだ。</summary>
    Shipment,
}

/// <summary>
/// これまでの動きの中身。
/// </summary>
public abstract record HistoryChange
{
    public abstract HistoryCategory Category { get; }
}

/// <summary>所在が変わった（システムに入った、出た、も含む）。</summary>
public sealed record Moved(HistoryPlace From, HistoryPlace To) : HistoryChange
{
    public override HistoryCategory Category => HistoryCategory.Location;
}

/// <summary>新品・中古品が変わった。</summary>
public sealed record ConditionChanged(ConsumableCondition From, ConsumableCondition To) : HistoryChange
{
    public override HistoryCategory Category => HistoryCategory.Condition;
}

/// <summary>装置の受け渡し部にある消耗品の、入れ先のスロットを決めた。</summary>
public sealed record SlotPlanned(DeviceSerialNumber Device, SlotRef Slot) : HistoryChange
{
    public override HistoryCategory Category => HistoryCategory.PlannedSlot;
}

/// <summary>要確認になった。</summary>
public sealed record CheckRaised(NeedsCheckReason Reason) : HistoryChange
{
    public override HistoryCategory Category => HistoryCategory.Check;
}

/// <summary>要確認が解けた。</summary>
public sealed record CheckResolved : HistoryChange
{
    public override HistoryCategory Category => HistoryCategory.Check;
}

/// <summary>手入力で登録した。</summary>
public sealed record ManuallyRegistered(OperatorName Operator, VarietyId Variety, ConsumableCondition Condition, ConsumableLocation Location) : HistoryChange
{
    public override HistoryCategory Category => HistoryCategory.ManualEntry;
}

/// <summary>手入力で修正した（修正したあとの中身）。</summary>
public sealed record ManuallyEdited(OperatorName Operator, VarietyId Variety, ConsumableCondition Condition, ConsumableLocation Location) : HistoryChange
{
    public override HistoryCategory Category => HistoryCategory.ManualEntry;
}

/// <summary>手入力で削除した（システムの外に出た）。</summary>
public sealed record ManuallyDeleted(OperatorName Operator) : HistoryChange
{
    public override HistoryCategory Category => HistoryCategory.ManualEntry;
}

/// <summary>ステーションで、品種と新品・中古品を直した（直したあとの中身）。</summary>
public sealed record CorrectedAtStation(OperatorName Operator, VarietyId Variety, ConsumableCondition Condition) : HistoryChange
{
    public override HistoryCategory Category => HistoryCategory.ManualEntry;
}

/// <summary>装置に指名した。</summary>
public sealed record Designated(OperatorName Operator, DeviceSerialNumber Device) : HistoryChange
{
    public override HistoryCategory Category => HistoryCategory.Designation;
}

/// <summary>指名を取り消した。</summary>
public sealed record DesignationCanceled(OperatorName Operator, DeviceSerialNumber Device) : HistoryChange
{
    public override HistoryCategory Category => HistoryCategory.Designation;
}

/// <summary>出庫を頼んだ。</summary>
public sealed record ShipmentRequested(OperatorName Operator) : HistoryChange
{
    public override HistoryCategory Category => HistoryCategory.Shipment;
}

/// <summary>出庫の頼みを取り消した。</summary>
public sealed record ShipmentCanceled(OperatorName Operator) : HistoryChange
{
    public override HistoryCategory Category => HistoryCategory.Shipment;
}

/// <summary>
/// これまでの動きの、所在（システムの外も含む）。
/// </summary>
public abstract record HistoryPlace;

/// <summary>システムの中の所在。</summary>
public sealed record InSystem(ConsumableLocation Location) : HistoryPlace;

/// <summary>システムの外（入庫する前、出庫したあと）。</summary>
public sealed record OutsideSystem : HistoryPlace;

/// <summary>廃棄した（ステーションが、廃棄品として排出した）。</summary>
public sealed record DiscardedFrom(StationSerialNumber Station) : HistoryPlace;

/// <summary>
/// これまでの動きの1ページ（新しい順）。
/// </summary>
/// <param name="Entries">新しい順。</param>
/// <param name="HasMore">これより古い記録が、まだあるか。</param>
public sealed record ConsumableHistoryPage(IReadOnlyList<ConsumableHistoryEntry> Entries, bool HasMore);

/// <summary>
/// 消耗品のこれまでの動きの保存先（DB）。
/// </summary>
public interface IConsumableHistoryStore
{
    /// <summary>記録を足す（並びの順に、起きた順とする）。</summary>
    void Append(IReadOnlyList<ConsumableHistoryEntry> entries);

    /// <summary>その消耗品の記録を、新しい順に読む。</summary>
    /// <param name="skip">新しいほうから読み飛ばす件数（0以上）。</param>
    /// <param name="take">読む件数（1以上）。</param>
    ConsumableHistoryPage Read(ConsumableId consumable, int skip, int take);

    /// <summary>その日時より古い記録を消す。</summary>
    void DeleteOlderThan(DateTimeOffset cutoff);
}
