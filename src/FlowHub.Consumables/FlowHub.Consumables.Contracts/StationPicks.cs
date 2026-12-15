using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Equipment.Contracts;

namespace FlowHub.Consumables.Contracts;

/// <summary>ステーションに出してもらう、ある品種の個数（1 以上）。</summary>
public sealed record PickCount
{
    public PickCount(VarietyId Variety, int Count)
    {
        ArgumentNullException.ThrowIfNull(Variety);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(Count);
        this.Variety = Variety;
        this.Count = Count;
    }

    public VarietyId Variety { get; }

    public int Count { get; }
}

/// <summary>
/// ステーションに出してもらう、1往復ぶんの消耗品（docs/domain/dispatching.md「搬送の優先度」）。どの消耗品を出すかはステーションが決める（先入れ先出し）。
/// </summary>
/// <param name="Counts">品種ごとの個数（指名したものも数に入る）。</param>
/// <param name="Designated">出してもらうよう指名した消耗品。</param>
public sealed record StationPickOrder(IReadOnlyList<PickCount> Counts, IReadOnlyList<ConsumableId> Designated)
{
    /// <summary>
    /// 除いてほしい消耗品（そのステーションにある、もうほかの往復に予約した、まだ積んでいないもの）。ステーションは、これを除いて選ぶ
    /// （2026-12-05 に決定。予約はシステムが知っている事実なので渡し、どれを出すかは引き続きステーションが決める）。
    /// </summary>
    public IReadOnlyList<ConsumableId> Excluded { get; init; } = [];

    public bool Equals(StationPickOrder? other) =>
        other is not null && Counts.SequenceEqual(other.Counts) && Designated.SequenceEqual(other.Designated) && Excluded.SequenceEqual(other.Excluded);

    public override int GetHashCode() => HashCode.Combine(Counts.Count, Designated.Count);
}

/// <summary>ステーションが出すと返した消耗品のうち、届けられるもの（品種ごとに確かめた結果）。</summary>
/// <param name="Picked">届けられると確かめた消耗品（この ID に予約を付けて届ける）。</param>
/// <param name="Refused">この回は届けない品種（返ってこなかった、届けられない ID だった）。</param>
public sealed record StationPickResult(IReadOnlyList<ConsumableId> Picked, IReadOnlyList<VarietyId> Refused)
{
    public bool Equals(StationPickResult? other) =>
        other is not null && Picked.SequenceEqual(other.Picked) && Refused.SequenceEqual(other.Refused);

    public override int GetHashCode() => HashCode.Combine(Picked.Count, Refused.Count);
}

/// <summary>ステーションに出す消耗品を頼んで、うまくいかなかったわけ。</summary>
public enum StationPickProblem
{
    /// <summary>決まった時間のうちに返ってこなかった（つながらない、時間切れ）。</summary>
    NoAnswer,

    /// <summary>返った ID が、記録上届けられないもの（そのステーションにない、要確認、予約済み、品種が違う、数が合わない）だった。</summary>
    Undeliverable,
}

/// <summary>
/// ステーションに出す消耗品を頼んだが、その品種はこの回は届けない（ログに毎回残す。画面では、ステーションと品種ごとに、うまくいくまで1回だけ知らせる）。
/// </summary>
/// <param name="Varieties">この回は届けない品種。</param>
/// <param name="Returned">ステーションが返した ID（返ってこなければ空）。</param>
/// <param name="FirstTime">画面で知らせるか（そのステーションと品種で、うまくいってから初めてのとき）。</param>
public sealed record StationPickFailed(
    EventMetadata Metadata, StationSerialNumber Station, IReadOnlyList<VarietyId> Varieties, StationPickProblem Problem, IReadOnlyList<ConsumableId> Returned, bool FirstTime) : IIntegrationEvent;
