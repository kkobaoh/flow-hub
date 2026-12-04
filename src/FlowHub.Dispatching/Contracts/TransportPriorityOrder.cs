namespace FlowHub.Dispatching.Contracts;

/// <summary>
/// 搬送の優先度を、先に割り当てる順に並べる（一番先 → 順位の小さい順 → 順位なし）。
/// 頼む側が、まとめた搬送の優先度（一番先のもの）を決めるときにも使う。
/// </summary>
public static class TransportPriorityOrder
{
    /// <summary>並べ方（先のものが小さい）。</summary>
    public static IComparer<TransportPriority> Comparer { get; } = Comparer<TransportPriority>.Create((x, y) => Compare(x!, y!));

    /// <summary>2つを比べる。x が先なら負、同じなら 0、y が先なら正。</summary>
    public static int Compare(TransportPriority x, TransportPriority y)
    {
        ArgumentNullException.ThrowIfNull(x);
        ArgumentNullException.ThrowIfNull(y);
        return KeyOf(x).CompareTo(KeyOf(y));
    }

    /// <summary>2つのうち、先のほう。</summary>
    public static TransportPriority Earlier(TransportPriority x, TransportPriority y) => Compare(x, y) <= 0 ? x : y;

    private static (int Group, int Rank) KeyOf(TransportPriority priority) => priority switch
    {
        FirstTransportPriority => (0, 0),
        RankedTransportPriority ranked => (1, ranked.Rank),
        UnrankedTransportPriority => (2, 0),
        _ => throw new ArgumentOutOfRangeException(nameof(priority), priority, "知らない優先度です。"),
    };
}
