namespace FlowHub.Consumables.Contracts;

/// <summary>
/// 品種の優先度（docs/domain.md「搬送の要求のまとめ方」）。不足の合計がキャリアに入る個数より多いときに、どの品種から積むかを決める。
/// 順位を設定した品種（1 が一番先）を、設定していない品種より先に積む。
/// </summary>
public abstract record VarietyPriority
{
    private protected VarietyPriority()
    {
    }

    /// <summary>優先度を設定していない（設定した品種のあとに積む）。</summary>
    public static VarietyPriority Unranked { get; } = new UnrankedPriority();

    /// <summary>順位を設定する。1 が一番先。</summary>
    /// <exception cref="ArgumentOutOfRangeException">順位が 1 未満のとき。</exception>
    public static VarietyPriority Rank(int rank) => new RankedPriority(rank);
}

/// <summary>順位を設定した優先度。1 が一番先で、数が小さいほど先に積む。</summary>
public sealed record RankedPriority : VarietyPriority
{
    internal RankedPriority(int rank)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(rank, 1);
        Rank = rank;
    }

    /// <summary>順位（1 以上）。</summary>
    public new int Rank { get; }
}

/// <summary>優先度を設定していない。</summary>
public sealed record UnrankedPriority : VarietyPriority
{
    internal UnrankedPriority()
    {
    }
}
