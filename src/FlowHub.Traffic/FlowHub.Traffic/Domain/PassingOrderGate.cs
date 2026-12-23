using FlowHub.Map;
using FlowHub.Map.Contracts;
using FlowHub.PathPlanning.Contracts;
using FlowHub.Traffic.Contracts;

namespace FlowHub.Traffic.Domain;

/// <summary>
/// マップのスナップショットを、全台の経路の計画（PathPlanning）の入力の形に変える。
/// </summary>
internal static class PlanningMapFactory
{
    public static PlanningMap FromMap(MapSnapshot map)
    {
        ArgumentNullException.ThrowIfNull(map);

        return new PlanningMap(
            map.Panels.Select(panel => new PlanningNode(
                panel.Id.Value,
                CanRotate: !panel.IsDeadEnd,
                ForwardEntryOnly: panel.IsDeadEnd,
                BackwardExitOnly: panel.IsDeadEnd,
                IsStandby: panel.Type == PanelType.Standby)),
            map.Connections.Select(c => new PlanningEdge(c.From.Value, c.To.Value, c.DistanceMm, c.Heading.Degrees, c.OneWay)));
    }
}

/// <summary>
/// 全台の計画の「パネルごとの通る順番」を守らせる。区間を渡す前に、その区間のパネルを、
/// 自分より先に通る予定の AGV がすべて通り終えているかを確かめる。
/// </summary>
/// <remarks>
/// 通り終えたかは、通る順番に並んでいる回数と、その AGV がこれからそのパネルを使う回数（残りの経路）の差で数える。
/// 同じパネルを2回通る AGV も扱える。計画にない AGV（動かせない障害物など）は、通り終えることがないものとする。
/// </remarks>
/// <param name="remainingPanelsOf">AGV がこれから使うパネルの並び。わからなければ null。</param>
internal sealed class PassingOrderGate(Func<AgvSerialNumber, IReadOnlyList<PanelId>?> remainingPanelsOf) : ITurnGate
{
    private Dictionary<PanelId, IReadOnlyList<AgvSerialNumber>> _order = [];

    /// <summary>パネルごとの、今通ってよい AGV の覚え（<see cref="ForOneReading"/> の写しだけが持つ）。</summary>
    private readonly Dictionary<PanelId, AgvSerialNumber?>? _turns;

    private PassingOrderGate(Dictionary<PanelId, IReadOnlyList<AgvSerialNumber>> order, Func<AgvSerialNumber, IReadOnlyList<PanelId>?> remainingPanelsOf)
        : this(remainingPanelsOf)
    {
        _order = order;
        _turns = [];
    }

    /// <summary>
    /// 今の順番を、全台ぶんまとめて読むための写し。パネルごと・AGV ごとに1回だけ調べて覚えるので、読むあいだに AGV の様子か計画が変わるなら使わない
    /// （待ちのグラフは、変更のたびに全台ぶんを読むため）。
    /// </summary>
    public PassingOrderGate ForOneReading()
    {
        var known = new Dictionary<AgvSerialNumber, IReadOnlyList<PanelId>?>();
        return new PassingOrderGate(_order, agv =>
        {
            if (!known.TryGetValue(agv, out var panels))
            {
                panels = remainingPanelsOf(agv);
                known[agv] = panels;
            }

            return panels;
        });
    }

    /// <summary>計画を立て直したら、通る順番を入れ替える。</summary>
    public void Update(IReadOnlyDictionary<string, IReadOnlyList<string>> passingOrder)
    {
        ArgumentNullException.ThrowIfNull(passingOrder);
        _order = passingOrder.ToDictionary(
            pair => new PanelId(pair.Key),
            pair => (IReadOnlyList<AgvSerialNumber>)pair.Value.Select(owner => new AgvSerialNumber(owner)).ToArray());
    }

    /// <summary>
    /// 1台だけ足したら、その AGV を、通るパネルごとに今の順番の一番あとに足す。今の順番のほかの AGV は入れ替えない。
    /// その AGV の前の順番の位置は捨てる。
    /// </summary>
    /// <param name="planned">足した計画の、ノードごとの通る順番。足した AGV のぶんだけを使う（ほかの AGV の順番は使わない）。</param>
    public void Append(AgvSerialNumber agv, IReadOnlyDictionary<string, IReadOnlyList<string>> planned)
    {
        ArgumentNullException.ThrowIfNull(planned);
        var order = _order.ToDictionary(pair => pair.Key, pair => pair.Value.Where(owner => owner != agv).ToList());
        foreach (var (node, owners) in planned)
        {
            var visits = owners.Count(owner => owner == agv.Value);
            if (visits == 0)
            {
                continue;
            }

            var panel = new PanelId(node);
            if (!order.TryGetValue(panel, out var queue))
            {
                queue = [];
                order[panel] = queue;
            }

            queue.AddRange(Enumerable.Repeat(agv, visits));
        }

        _order = order.Where(pair => pair.Value.Count > 0).ToDictionary(pair => pair.Key, pair => (IReadOnlyList<AgvSerialNumber>)pair.Value.ToArray());
    }

    public bool IsMyTurn(AgvSerialNumber agv, IReadOnlyList<PanelId> panels) => Ahead(agv, panels).Count == 0;

    /// <summary>
    /// そのパネルの並びのうち、自分より先に通る予定で、まだ通り終えていない AGV（待ちのグラフで、待っている相手）。
    /// </summary>
    public IReadOnlyList<AgvSerialNumber> Ahead(AgvSerialNumber agv, IReadOnlyList<PanelId> panels)
    {
        ArgumentNullException.ThrowIfNull(panels);
        var ahead = new List<AgvSerialNumber>();
        foreach (var panel in panels.Distinct())
        {
            if (TurnOf(panel) is { } owner && owner != agv && !ahead.Contains(owner))
            {
                ahead.Add(owner);
            }
        }

        return ahead;
    }

    /// <summary>そのパネルを、今通ってよい AGV。順番の決まりがないか、みな通り終えていれば null。</summary>
    private AgvSerialNumber? TurnOf(PanelId panel)
    {
        if (_turns is null)
        {
            return FindTurn(panel);
        }

        if (!_turns.TryGetValue(panel, out var turn))
        {
            turn = FindTurn(panel);
            _turns[panel] = turn;
        }

        return turn;
    }

    private AgvSerialNumber? FindTurn(PanelId panel)
    {
        if (!_order.TryGetValue(panel, out var queue))
        {
            return null; // 計画にないパネル（順番の決まりがない）
        }

        // 通り終えた回数だけ、先頭から読み飛ばす（たいてい先頭で決まるので、残りの経路は、順番が来た AGV のぶんだけ読む）
        var finished = new Dictionary<AgvSerialNumber, int>();
        foreach (var owner in queue)
        {
            if (!finished.TryGetValue(owner, out var visits))
            {
                visits = Math.Max(0, queue.Count(o => o == owner) - RemainingVisits(owner, panel));
            }

            if (visits > 0)
            {
                finished[owner] = visits - 1;
                continue;
            }

            return owner;
        }

        return null;
    }

    /// <summary>その AGV が、これからそのパネルを使う回数。わからなければ、通り終えることがないものとする。</summary>
    private int RemainingVisits(AgvSerialNumber owner, PanelId panel) =>
        remainingPanelsOf(owner) is { } panels ? panels.Count(p => p == panel) : int.MaxValue;
}
