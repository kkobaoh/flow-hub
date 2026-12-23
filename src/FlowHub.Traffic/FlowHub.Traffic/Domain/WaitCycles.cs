using System.Globalization;
using FlowHub.Map.Contracts;
using FlowHub.PathPlanning.Contracts;
using FlowHub.Traffic.Contracts;

namespace FlowHub.Traffic.Domain;

/// <summary>
/// 待ちのグラフ（どの AGV がどの AGV を待っているか）から、待ちの輪を見つける。
/// </summary>
internal static class WaitCycles
{
    /// <summary>
    /// 待ちの輪を1つ見つけ、輪の AGV を ID の順に返す。輪がなければ空。
    /// 輪がいくつかあるときは、ID の順に辿って最初に見つけた輪にする（同じグラフなら、いつも同じ輪）。
    /// </summary>
    /// <param name="waitsFor">AGV ごとの、待っている相手。</param>
    public static IReadOnlyList<AgvSerialNumber> Find(IReadOnlyDictionary<AgvSerialNumber, IReadOnlyCollection<AgvSerialNumber>> waitsFor)
    {
        ArgumentNullException.ThrowIfNull(waitsFor);
        var done = new HashSet<AgvSerialNumber>();
        foreach (var start in waitsFor.Keys.OrderBy(id => id.Value, StringComparer.Ordinal))
        {
            var path = new List<AgvSerialNumber>();
            if (Visit(start, waitsFor, done, path) is { Count: > 0 } cycle)
            {
                return [.. cycle.OrderBy(id => id.Value, StringComparer.Ordinal)];
            }
        }

        return [];
    }

    /// <summary>深さ優先で辿り、今辿っている道に戻ってきたら、その輪を返す。</summary>
    private static List<AgvSerialNumber> Visit(AgvSerialNumber agv, IReadOnlyDictionary<AgvSerialNumber, IReadOnlyCollection<AgvSerialNumber>> waitsFor, HashSet<AgvSerialNumber> done, List<AgvSerialNumber> path)
    {
        var index = path.IndexOf(agv);
        if (index >= 0)
        {
            return path[index..];
        }

        if (done.Contains(agv))
        {
            return [];
        }

        path.Add(agv);
        foreach (var next in (waitsFor.TryGetValue(agv, out var blockers) ? blockers : []).OrderBy(id => id.Value, StringComparer.Ordinal))
        {
            if (Visit(next, waitsFor, done, path) is { Count: > 0 } cycle)
            {
                return cycle;
            }
        }

        path.RemoveAt(path.Count - 1);
        done.Add(agv);
        return [];
    }
}

/// <summary>逃がす先の待機パネルと、そこまでの移動コスト（そこまでのパネルをすべて予約できるものだけ）。</summary>
internal sealed record EscapeOption(PanelId Standby, TimeSpan Cost);

/// <summary>待ちの輪の中の AGV と、その AGV を逃がせる待機パネル。</summary>
/// <param name="NeededBy">搬送の必要時刻。搬送のない移動なら null。</param>
internal sealed record EscapeCandidate(AgvSerialNumber Agv, DateTimeOffset? NeededBy, IReadOnlyList<EscapeOption> Options)
{
    /// <summary>今の行き先のあいだに、もう逃がした回数。</summary>
    public int Escapes { get; init; }
}

/// <summary>待ちの輪を解くために、逃がすかどうかの判断。</summary>
internal abstract record EscapeDecision;

/// <summary>この AGV を、この待機パネルへ逃がす。</summary>
/// <param name="Reason">選んだ理由（ログと画面に出す）。</param>
internal sealed record Escape(AgvSerialNumber Agv, PanelId Standby, string Reason) : EscapeDecision;

/// <summary>どの AGV も逃がせない（逃がす先までの予約が取れないか、上限まで逃がした）。</summary>
internal sealed record NoEscape : EscapeDecision;

/// <summary>
/// 待ちの輪を解くために逃がす AGV と待機パネルを選ぶ（docs/domain/traffic.md「保険：デッドロックを検出して解消する」）。
/// </summary>
internal static class Escapes
{
    /// <summary>同じ行き先のあいだに、1台を逃がす回数の上限。逃がしても戻るとまた輪になることを、終わりなく繰り返さないため（2026-12-22 に決定）。</summary>
    public const int MaxEscapes = 3;

    /// <summary>
    /// 搬送のない AGV を先に、搬送中どうしなら必要時刻が一番遅い AGV を、同じなら ID の順に選ぶ。逃がす先のない AGV と、上限まで逃がした AGV は飛ばす。
    /// 逃がす先は、移動コストが一番小さい待機パネル（同じならパネルの ID の順）。
    /// </summary>
    public static EscapeDecision Choose(IEnumerable<EscapeCandidate> candidates)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        var chosen = candidates
            .Where(c => c.Options.Count > 0 && c.Escapes < MaxEscapes)
            .OrderBy(c => c.NeededBy is not null)
            .ThenByDescending(c => c.NeededBy)
            .ThenBy(c => c.Agv.Value, StringComparer.Ordinal)
            .FirstOrDefault();
        if (chosen is null)
        {
            return new NoEscape();
        }

        var standby = chosen.Options
            .OrderBy(o => o.Cost)
            .ThenBy(o => o.Standby.Value, StringComparer.Ordinal)
            .First();
        var who = chosen.NeededBy is { } neededBy
            ? $"搬送のない AGV がいないので、搬送の必要時刻（{neededBy.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)}）が一番遅い AGV を選びました"
            : "搬送のない AGV を選びました";
        var where = $"逃がす先は、移動コスト（{standby.Cost.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture)}秒）が一番小さい空きの待機パネル {standby.Standby} です";
        return new Escape(chosen.Agv, standby.Standby, $"{who}。{where}。");
    }
}

/// <summary>待ちのグラフの作り方（docs/domain/traffic.md「デッドロックの防止」）。</summary>
internal static class WaitGraphs
{
    /// <summary>
    /// その AGV が、走る途中で待っているわけ（画面の AGV のカードに出す）。塞がれていて計画が立たなければ、塞がれている。
    /// 次の区間を渡してもらえずにいれば、区間のパネルの順に見て、最初にパネルを予約しているか、先に通る予定のほかの AGV と、そのパネル。
    /// マニュアルで1つずつ動かしている AGV と、逃がしている AGV は、通る順番を待たないので、予約だけを見る。
    /// </summary>
    /// <param name="gate">パネルごとの通る順番。計画がまだなければ null。</param>
    public static AgvWaiting WaitOf(AgvOperation agv, PanelReservations reservations, PassingOrderGate? gate)
    {
        ArgumentNullException.ThrowIfNull(agv);
        ArgumentNullException.ThrowIfNull(reservations);
        if (agv.PlanStatus == PlanStatus.Blocked)
        {
            return AgvWaiting.Blocked;
        }

        var id = agv.Travel.Id;
        var followsOrder = !agv.IsManualStepping && agv.EscapingTo is null;
        foreach (var panel in agv.Travel.WaitingPanels.Distinct())
        {
            if (reservations.OwnerOf(panel) is { } owner && owner != id)
            {
                return AgvWaiting.For(owner, panel);
            }

            if (followsOrder && gate?.Ahead(id, [panel]) is [var ahead, ..])
            {
                return AgvWaiting.For(ahead, panel);
            }
        }

        return AgvWaiting.None;
    }

    /// <summary>
    /// 待ちのグラフを作る。次の区間を渡してもらえずにいる AGV が、その区間のパネルを予約している AGV と、
    /// そのパネルを先に通る予定の AGV を待っている。マニュアルで1つずつ動かしている AGV と、逃がしている AGV は、通る順番を待たないので入れない。
    /// 塞がれていて計画が立たない AGV は、全台の計画が返した、塞いでいる AGV を待っている（計画で動かせない AGV は入れない）。
    /// </summary>
    /// <param name="gate">パネルごとの通る順番。計画がまだなければ null。</param>
    public static Dictionary<AgvSerialNumber, IReadOnlyCollection<AgvSerialNumber>> Of(IEnumerable<AgvOperation> agvs, PanelReservations reservations, PassingOrderGate? gate)
    {
        ArgumentNullException.ThrowIfNull(agvs);
        ArgumentNullException.ThrowIfNull(reservations);
        var order = gate?.ForOneReading();
        var graph = new Dictionary<AgvSerialNumber, IReadOnlyCollection<AgvSerialNumber>>();
        foreach (var agv in agvs)
        {
            var id = agv.Travel.Id;
            // 塞がれていても、待機パネルへ退く途中で順番を待っていれば、下の決まりで、その区間のパネルの相手を待っている
            if (agv.PlanStatus == PlanStatus.Blocked && !agv.IsFixedInPlan && agv.BlockedBy.Count > 0 && agv.Travel.WaitingPanels.Count == 0)
            {
                graph[id] = agv.BlockedBy;
                continue;
            }

            var panels = agv.Travel.WaitingPanels;
            if (panels.Count == 0 || agv.IsManualStepping || agv.EscapingTo is not null)
            {
                continue; // 待っていないか、通る順番を待たない
            }

            var blockers = panels
                .Select(panel => reservations.OwnerOf(panel))
                .OfType<AgvSerialNumber>()
                .Concat(order?.Ahead(id, panels) ?? [])
                .Where(other => other != id)
                .Distinct()
                .ToArray();
            if (blockers.Length > 0)
            {
                graph[id] = blockers;
            }
        }

        return graph;
    }
}
