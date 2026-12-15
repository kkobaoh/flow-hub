using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using FlowHub.Dispatching.Contracts;
using FlowHub.Map.Contracts;
using FlowHub.Traffic.Contracts;

namespace FlowHub.Dispatching.Domain;

/// <summary>寄せる AGV の選び方の結果（わけを添える）。</summary>
internal abstract record AgvApproachChoice
{
    private AgvApproachChoice()
    {
    }

    /// <summary>この AGV を寄せる。</summary>
    /// <param name="Cost">寄せる先までの移動コスト。</param>
    /// <param name="Why">選んだわけ。</param>
    /// <param name="Spot">寄せる先のパネル（受け渡しパネルの手前のパネル。もう受け渡しパネルにいる AGV は、その受け渡しパネル）。</param>
    public sealed record Chosen(AgvSerialNumber Agv, PanelId Spot, TimeSpan Cost, string Why) : AgvApproachChoice;

    /// <summary>寄せられる AGV がいない。</summary>
    public sealed record None(string Why) : AgvApproachChoice;
}

/// <summary>
/// 寄せておく頼みの判断（docs/domain/host-link.md「コネクテッドの中身」の「先回り」）。副作用のない計算。
/// </summary>
internal static class AgvApproachRules
{
    /// <summary>
    /// 寄せる先のパネル：受け渡しパネルの手前のパネル（受け渡しパネルに隣り合う通常パネル）。受け渡しパネルは行き止まりなので、ふつうは1枚だけ。
    /// 複数あれば、パネルの ID の順で最初のもの。受け渡しパネルでない、マップにない、隣り合う通常パネルがないときは、選べない（null）。
    /// </summary>
    public static PanelId? SpotOf(MapSnapshot map, PanelId near)
    {
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(near);
        if (!map.Panels.Any(p => p.Id == near && p.Type == PanelType.Transfer))
        {
            return null;
        }

        var normal = map.Panels.Where(p => p.Type == PanelType.Normal).Select(p => p.Id).ToHashSet();
        return map.Connections
            .Where(c => c.From == near || c.To == near)
            .Select(c => c.From == near ? c.To : c.From)
            .Where(normal.Contains)
            .OrderBy(p => p.Value, StringComparer.Ordinal)
            .FirstOrDefault();
    }

    /// <summary>
    /// 寄せる AGV を選ぶ：搬送も充電も抱えていない（搬送を割り当ててよい）、ものを積んでいない、そのキャリアを付けた、ほかへ寄せていない AGV のうち、
    /// 寄せる先に一番近い1台。近さが同じなら累計の走行距離が短い AGV、それも同じなら AGV の ID の順（搬送の割り当てと同じ）。
    /// </summary>
    /// <param name="approaching">もう、ほかの頼みで寄せている AGV。</param>
    /// <param name="near">頼まれた受け渡しパネル。</param>
    /// <param name="spot">その手前のパネル（寄せる先）。</param>
    /// <param name="costOf">AGV の今の位置から、手前のパネルまでの移動コスト。行けなければ null。</param>
    public static AgvApproachChoice Choose(
        CarrierTypeId carrier,
        IEnumerable<AgvCandidate> candidates,
        IReadOnlySet<AgvSerialNumber> approaching,
        PanelId near,
        PanelId spot,
        Func<AgvCandidate, TimeSpan?> costOf)
    {
        ArgumentNullException.ThrowIfNull(carrier);
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(approaching);
        ArgumentNullException.ThrowIfNull(near);
        ArgumentNullException.ThrowIfNull(spot);
        ArgumentNullException.ThrowIfNull(costOf);

        var all = candidates.ToArray();
        var usable = all
            .Where(agv => agv.CanTakeTransport && !agv.Loaded && agv.Carrier == carrier && !approaching.Contains(agv.Id))
            .ToArray();

        // もう、その受け渡しパネルにいる（降ろしたまま、空で止まっている）AGV は、動かさず、寄せ終えたものとして扱う（2026-12-15 に決定）。
        // 手前のパネルへ下がらせて、積む頼みが来たら入り直す、という無駄な動きをさせない。
        var staying = usable
            .Where(agv => agv.Position.NodeId == near.Value)
            .OrderBy(agv => agv.CumulativeDistanceMm)
            .ThenBy(agv => agv.Id.Value, StringComparer.Ordinal)
            .FirstOrDefault();
        if (staying is not null)
        {
            return new AgvApproachChoice.Chosen(
                staying.Id, near, TimeSpan.Zero, $"{staying.Id} が、もう受け渡しパネル {near} に空で止まっているので、動かしません（寄せ終えたものとして扱います）。");
        }

        var reachable = usable
            .Select(agv => (Agv: agv, Cost: costOf(agv)))
            .Where(pair => pair.Cost is not null)
            .OrderBy(pair => pair.Cost)
            .ThenBy(pair => pair.Agv.CumulativeDistanceMm)
            .ThenBy(pair => pair.Agv.Id.Value, StringComparer.Ordinal)
            .ToArray();
        if (reachable is not [var (chosen, cost), ..])
        {
            return new AgvApproachChoice.None(
                $"搬送も充電も抱えていない、キャリアの種類 {carrier.Value} の空の AGV で、寄せる先へ行けるものがいません（位置のわかる AGV は {all.Length} 台）。");
        }

        return new AgvApproachChoice.Chosen(
            chosen.Id,
            spot,
            cost!.Value,
            string.Create(CultureInfo.InvariantCulture, $"寄せられる AGV {reachable.Length} 台のうち、寄せる先に一番近い {chosen.Id}（移動コスト {cost.Value.TotalSeconds:0.#} 秒）を選びました。"));
    }
}

/// <summary>寄せておく頼み1つ（続いているもの）。</summary>
/// <param name="Id">番号。</param>
/// <param name="Order">頼み。</param>
/// <param name="Agv">寄せる AGV。</param>
/// <param name="Spot">寄せる先のパネル。</param>
internal sealed class AgvApproach(ApproachId id, ApproachOrder order, AgvSerialNumber agv, PanelId spot)
{
    public ApproachId Id { get; } = id;

    public ApproachOrder Order { get; } = order;

    public AgvSerialNumber Agv { get; } = agv;

    public PanelId Spot { get; } = spot;

    /// <summary>寄せる先に着いたか（着くまでは、寄せている途中）。</summary>
    public bool Arrived { get; private set; }

    /// <summary>AGV がパネルに着いた。寄せる先なら、寄せ終えた。</summary>
    public void OnArrived(PanelId panel)
    {
        if (panel == Spot)
        {
            Arrived = true;
        }
    }
}

/// <summary>
/// 続いている寄せておく頼みの台帳。1台の AGV は、同時に1つの頼みでだけ寄せる。メモリーにだけ持つ（再起動したら残らない。搬送と同じ）。
/// </summary>
/// <remarks>ロックは持たない。呼び出す側（配車の窓口）が、ロックの中で使う。</remarks>
internal sealed class AgvApproachBook
{
    private readonly Dictionary<ApproachId, AgvApproach> _approaches = [];
    private long _lastId;

    /// <summary>続いている頼み（番号の順）。</summary>
    public IReadOnlyList<AgvApproach> All => [.. _approaches.Values.OrderBy(a => a.Id.Value)];

    /// <summary>寄せている AGV（途中のものも、寄せ終えたものも）。</summary>
    public IReadOnlySet<AgvSerialNumber> Agvs => _approaches.Values.Select(a => a.Agv).ToHashSet();

    /// <summary>寄せ始める。</summary>
    /// <exception cref="InvalidOperationException">その AGV を、もうほかの頼みで寄せているとき。</exception>
    public AgvApproach Start(ApproachOrder order, AgvSerialNumber agv, PanelId spot)
    {
        ArgumentNullException.ThrowIfNull(order);
        if (OfAgv(agv) is { } other)
        {
            throw new InvalidOperationException($"{agv} は、もう寄せておく頼み {other.Id} で寄せています。");
        }

        var approach = new AgvApproach(new ApproachId(++_lastId), order, agv, spot);
        _approaches.Add(approach.Id, approach);
        return approach;
    }

    /// <summary>その AGV を寄せている頼み。なければ null。</summary>
    public AgvApproach? OfAgv(AgvSerialNumber agv) => _approaches.Values.FirstOrDefault(a => a.Agv == agv);

    /// <summary>同じ要求元の、同じパネルへの、続いている頼み。なければ null。</summary>
    public AgvApproach? Find(ApproachOrder order)
    {
        ArgumentNullException.ThrowIfNull(order);
        return _approaches.Values.FirstOrDefault(a => a.Order.Requester == order.Requester && a.Order.Near == order.Near);
    }

    public bool TryGet(ApproachId id, [MaybeNullWhen(false)] out AgvApproach approach) => _approaches.TryGetValue(id, out approach);

    /// <summary>頼みを終える（台帳から外す）。</summary>
    public void End(ApproachId id) => _approaches.Remove(id);
}
