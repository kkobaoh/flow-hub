using System.Diagnostics.CodeAnalysis;
using FlowHub.Equipment.Contracts;

namespace FlowHub.Consumables.Contracts;

/// <summary>
/// 「廃棄した」消耗品の記録（docs/domain/consumables.md「ステーション」）。ステーションが廃棄品として排出したもの。在庫には数えず、消耗品の一覧にも出さない。
/// </summary>
/// <param name="Variety">品種（わからないこともある）。</param>
/// <param name="Kind">消耗品の種類（わからないこともある）。</param>
/// <param name="Condition">排出したときの、新品か中古品か。</param>
/// <param name="Station">排出したと知らせてきたステーション。</param>
/// <param name="At">排出の知らせを受けた日時。</param>
public sealed record DiscardedConsumable(
    ConsumableId Id, ConsumableVariety Variety, StoredKind Kind, ConsumableCondition Condition, StationSerialNumber Station, DateTimeOffset At);

/// <summary>
/// 「廃棄した」記録の保存先（DB）。たまり続けるので、メモリーには持たず、要るときに読む。
/// </summary>
public interface IDiscardedConsumableStore
{
    /// <summary>「廃棄した」記録を残す（同じ ID があれば置き換える）。</summary>
    void SaveDiscarded(DiscardedConsumable discarded);

    /// <summary>「廃棄した」記録を消す（その ID が、またシステムに入った。なければ何もしない）。</summary>
    void DeleteDiscarded(ConsumableId id);

    /// <summary>その ID の「廃棄した」記録を読む（なければ false）。</summary>
    bool TryFindDiscarded(ConsumableId id, [NotNullWhen(true)] out DiscardedConsumable? discarded);

    /// <summary>その日時より古い記録を消す。</summary>
    void DeleteDiscardedOlderThan(DateTimeOffset cutoff);
}
