using FlowHub.Consumables.Contracts;

namespace FlowHub.Consumables;

/// <summary>
/// これまでの動きを残さない（DB を使わないとき）。読むと、いつも空。
/// </summary>
public sealed class NoConsumableHistory : IConsumableHistoryStore
{
    public static readonly NoConsumableHistory Instance = new();

    private NoConsumableHistory()
    {
    }

    public void Append(IReadOnlyList<ConsumableHistoryEntry> entries)
    {
    }

    public ConsumableHistoryPage Read(ConsumableId consumable, int skip, int take) => new([], HasMore: false);

    public void DeleteOlderThan(DateTimeOffset cutoff)
    {
    }
}
