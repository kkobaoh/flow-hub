namespace FlowHub.Consumables.Contracts;

/// <summary>
/// 装置ごとの優先度（docs/domain/dispatching.md「搬送の優先度」）。生産を止めないための順位で、ストッカーの設定の品種ごとに持つ。
/// 搬送の待ち行列の順と、ステーションの在庫が足りないときの割り振りに使う。1 が一番先で、設定していなければ設定したもののあと。
/// </summary>
public abstract record DevicePriority
{
    private protected DevicePriority()
    {
    }

    /// <summary>優先度を設定していない（設定したもののあと）。</summary>
    public static DevicePriority Unranked { get; } = new UnrankedDevicePriority();

    /// <summary>順位を設定する。1 が一番先。</summary>
    /// <exception cref="ArgumentOutOfRangeException">順位が 1 未満のとき。</exception>
    public static DevicePriority Rank(int rank) => new RankedDevicePriority(rank);
}

/// <summary>順位を設定した装置ごとの優先度。1 が一番先で、数が小さいほど先。</summary>
public sealed record RankedDevicePriority : DevicePriority
{
    internal RankedDevicePriority(int rank)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(rank, 1);
        Rank = rank;
    }

    /// <summary>順位（1 以上）。</summary>
    public new int Rank { get; }
}

/// <summary>優先度を設定していない。</summary>
public sealed record UnrankedDevicePriority : DevicePriority
{
    internal UnrankedDevicePriority()
    {
    }
}
