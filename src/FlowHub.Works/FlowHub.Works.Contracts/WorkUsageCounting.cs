namespace FlowHub.Works.Contracts;

/// <summary>
/// ローダーと装置を「ワークが使っている」の数え方（docs/domain/system.md「ワークを使っているローダーと装置の設定」、docs/domain/host-link.md「モードごとの原則に合わせて決めたこと」）。
/// 使っているあいだは、そのローダー・装置を消す、形を変える、ワークの設定を外すことを断る。
/// どちらで数えるかは、組み立てが決めて渡す（ワークの管理は、上位システムとの連携のモードを知らない）。
/// </summary>
public abstract record WorkUsageCounting
{
    private WorkUsageCounting()
    {
    }

    /// <summary>
    /// 予定も数える（このシステムが運ぶ先を決めるとき）：今そこにワークがある、予約した運ぶ先、戻る予定（入庫したローダー）、
    /// 行く予定（写したレシピの、まだ終わっていない工程の装置）。
    /// </summary>
    public static WorkUsageCounting PresentAndPlanned { get; } = new CountingPlans();

    /// <summary>
    /// 今あるものと、運んでいる途中だけを数える（上位が運ぶ先を決めるとき。このシステムは、ワークの中身と行き先の予定を知らない）：
    /// 今そこにワークがある、予約した運ぶ先、そこへ運んでいる途中の搬送の搬送先。戻る予定と行く予定は、数えない。
    /// </summary>
    /// <param name="onTheWayTo">まだ終わっていない搬送の、搬送先（頼んだ側から読む。ロックを取らずに読める写しを返すこと）。</param>
    public static WorkUsageCounting PresentAndOnTheWay(Func<IReadOnlyCollection<WorkAcceptor>> onTheWayTo)
    {
        ArgumentNullException.ThrowIfNull(onTheWayTo);
        return new CountingPresence(onTheWayTo);
    }

    /// <summary>予定も数える。</summary>
    public sealed record CountingPlans : WorkUsageCounting
    {
        internal CountingPlans()
        {
        }
    }

    /// <summary>今あるものと、運んでいる途中だけを数える。</summary>
    public sealed record CountingPresence : WorkUsageCounting
    {
        internal CountingPresence(Func<IReadOnlyCollection<WorkAcceptor>> onTheWayTo)
        {
            OnTheWayTo = onTheWayTo;
        }

        /// <summary>まだ終わっていない搬送の、搬送先。</summary>
        public Func<IReadOnlyCollection<WorkAcceptor>> OnTheWayTo { get; }
    }
}
