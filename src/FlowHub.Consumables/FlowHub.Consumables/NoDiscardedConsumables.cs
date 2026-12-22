using System.Diagnostics.CodeAnalysis;
using FlowHub.Consumables.Contracts;

namespace FlowHub.Consumables;

/// <summary>
/// 「廃棄した」記録を残さない（DB を使わないとき）。読むと、いつもない。
/// </summary>
internal sealed class NoDiscardedConsumables : IDiscardedConsumableStore
{
    public static readonly NoDiscardedConsumables Instance = new();

    private NoDiscardedConsumables()
    {
    }

    public void SaveDiscarded(DiscardedConsumable discarded)
    {
    }

    public void DeleteDiscarded(ConsumableId id)
    {
    }

    public bool TryFindDiscarded(ConsumableId id, [NotNullWhen(true)] out DiscardedConsumable? discarded)
    {
        discarded = null;
        return false;
    }

    public void DeleteDiscardedOlderThan(DateTimeOffset cutoff)
    {
    }
}
