namespace FlowHub.Dispatching.Contracts;

/// <summary>
/// 搬送の優先度（docs/domain/dispatching.md「搬送の優先度」）。生産を止めないための順位。
/// 待ち行列は、優先度 → 必要時刻 → 頼まれた順に並べる。優先度は、必要時刻より先に比べる。
/// </summary>
/// <remarks>
/// 並べる順は、一番先（<see cref="First"/>）→ 順位（1 が一番先）→ 順位なし（<see cref="Unranked"/>）。
/// 配車は運ぶものを知らないので、順位をどう付けるかは頼む側（搬送計画）が決める。
/// </remarks>
public abstract record TransportPriority
{
    private protected TransportPriority()
    {
    }

    /// <summary>一番先（どの順位よりも先）。異常の復旧や、取りやめの後始末に使う。</summary>
    public static TransportPriority First { get; } = new FirstTransportPriority();

    /// <summary>順位を設定していない（順位のある搬送のあと）。</summary>
    public static TransportPriority Unranked { get; } = new UnrankedTransportPriority();

    /// <summary>順位を付ける。1 が一番先で、数が小さいほど先。</summary>
    /// <exception cref="ArgumentOutOfRangeException">順位が 1 未満のとき。</exception>
    public static TransportPriority Rank(int rank) => new RankedTransportPriority(rank);
}

/// <summary>一番先の優先度。</summary>
public sealed record FirstTransportPriority : TransportPriority
{
    internal FirstTransportPriority()
    {
    }
}

/// <summary>順位を付けた優先度。1 が一番先で、数が小さいほど先。</summary>
public sealed record RankedTransportPriority : TransportPriority
{
    internal RankedTransportPriority(int rank)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(rank, 1);
        Rank = rank;
    }

    /// <summary>順位（1 以上）。</summary>
    public new int Rank { get; }
}

/// <summary>順位を設定していない優先度。</summary>
public sealed record UnrankedTransportPriority : TransportPriority
{
    internal UnrankedTransportPriority()
    {
    }
}
