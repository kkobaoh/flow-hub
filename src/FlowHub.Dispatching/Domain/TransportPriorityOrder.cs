using FlowHub.Dispatching.Contracts;

namespace FlowHub.Dispatching.Domain;

/// <summary>
/// 搬送の優先度を、先に割り当てる順に並べる（一番先 → 順位の小さい順 → 順位なし）。
/// </summary>
internal sealed class TransportPriorityOrder : IComparer<TransportPriority>
{
    public static TransportPriorityOrder Instance { get; } = new();

    public int Compare(TransportPriority? x, TransportPriority? y)
    {
        ArgumentNullException.ThrowIfNull(x);
        ArgumentNullException.ThrowIfNull(y);
        return KeyOf(x).CompareTo(KeyOf(y));
    }

    private static (int Group, int Rank) KeyOf(TransportPriority priority) => priority switch
    {
        FirstTransportPriority => (0, 0),
        RankedTransportPriority ranked => (1, ranked.Rank),
        UnrankedTransportPriority => (2, 0),
        _ => throw new ArgumentOutOfRangeException(nameof(priority), priority, "知らない優先度です。"),
    };
}
