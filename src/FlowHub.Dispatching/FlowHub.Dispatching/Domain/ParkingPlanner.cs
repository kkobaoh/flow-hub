using FlowHub.Map.Contracts;
using FlowHub.Traffic.Contracts;

namespace FlowHub.Dispatching.Domain;

/// <summary>停止にしたときに止める先の候補（選ぶ順）。</summary>
/// <param name="Pins">充電ピンのある待機パネル。</param>
/// <param name="Standbys">充電ピンのない待機パネル。</param>
/// <param name="Transfers">受け渡しパネル。</param>
internal sealed record ParkingSpots(IReadOnlyList<PanelId> Pins, IReadOnlyList<PanelId> Standbys, IReadOnlyList<PanelId> Transfers)
{
    /// <summary>すべての候補（選ぶ順）。</summary>
    public IReadOnlyList<PanelId> All => [.. Pins, .. Standbys, .. Transfers];
}

/// <summary>
/// スタートから停止にしたときに、通路にいる AGV を止める先の決め方（docs/domain/dispatching.md「スタートから停止にしたとき」）。副作用のない計算。
/// 交通整理に聞くこと（予約、移動コスト）は、引数の関数で受け取る。
/// </summary>
internal static class ParkingPlanner
{
    /// <summary>通路のパネル。特殊消耗品受け渡しパネルは通過できるので、通路と同じに扱う。</summary>
    public static IReadOnlySet<PanelId> CorridorOf(MapSnapshot map)
    {
        ArgumentNullException.ThrowIfNull(map);
        return map.Panels.Where(p => p.Type is PanelType.Normal or PanelType.SpecialTransfer).Select(p => p.Id).ToHashSet();
    }

    /// <summary>止める先の候補：充電ピンのある待機パネル、ほかの待機パネル、受け渡しパネル。</summary>
    public static ParkingSpots SpotsOf(MapSnapshot map)
    {
        ArgumentNullException.ThrowIfNull(map);
        return new ParkingSpots(
            [.. map.Panels.Where(p => p.Type == PanelType.Standby && p.HasChargingPin).Select(p => p.Id)],
            [.. map.Panels.Where(p => p.Type == PanelType.Standby && !p.HasChargingPin).Select(p => p.Id)],
            [.. map.Panels.Where(p => p.Type == PanelType.Transfer).Select(p => p.Id)]);
    }

    /// <summary>空いていないパネル：AGV がいる・止まるところと、充電ポートへ向かっている先。</summary>
    public static HashSet<PanelId> TakenBy(IEnumerable<(AgvDispatch Agv, AgvView View)> agvs)
    {
        var all = agvs.ToArray();
        var taken = new HashSet<PanelId>(all
            .SelectMany(a => new[] { a.View.Position, a.View.StopsAt })
            .OfType<KnownAgvPosition>()
            .Select(position => position.Panel));
        taken.UnionWith(all.Select(a => a.Agv.Charging.Port).OfType<PanelId>());
        return taken;
    }

    /// <summary>
    /// 待機パネルへ動かす AGV か。システムが動かす（オートか割り当て停止）、止まれる最初の位置が通路、
    /// 走れる状態（待機中か走行中。緊急停止中は含めない）、充電ポートへ向かっていない・充電していない、のすべてを満たすもの。
    /// </summary>
    public static bool ShouldPark(AgvDispatch agv, AgvView view, IReadOnlySet<PanelId> corridor) =>
        IsSystemMovedInCorridor(view, corridor)
        && view.State is AgvState.Idle or AgvState.Moving
        && !IsCharging(agv);

    /// <summary>
    /// 通路で緊急停止中の、システムが動かす AGV か（充電ポートへ向かっているものは除く）。待機パネルへ向かわせず、
    /// アラームクリアのあとも続きを走らないように、その場を行き先にしておく。
    /// </summary>
    public static bool IsStoppedInCorridor(AgvDispatch agv, AgvView view, IReadOnlySet<PanelId> corridor) =>
        IsSystemMovedInCorridor(view, corridor)
        && view.State == AgvState.EmergencyStopped
        && !IsCharging(agv);

    /// <summary>空いていて行ける候補のうち、一番近いもの（同じならパネルの ID の順）。なければ null。</summary>
    /// <param name="cost">そのパネルまでの移動コスト（行けなければ null）。</param>
    public static (PanelId Panel, TimeSpan Cost)? Nearest(IEnumerable<PanelId> panels, Func<PanelId, bool> isFree, Func<PanelId, TimeSpan?> cost) =>
        panels
            .Where(isFree)
            .Select(panel => (Panel: panel, Cost: cost(panel)))
            .Where(c => c.Cost is not null)
            .Select(c => (c.Panel, Cost: c.Cost!.Value))
            .OrderBy(c => c.Cost)
            .ThenBy(c => c.Panel.Value, StringComparer.Ordinal)
            .Cast<(PanelId, TimeSpan)?>()
            .FirstOrDefault();

    /// <summary>
    /// 止める先を決める順。取り合うときは、充電残量が少ない AGV（わからなければ最後）、同じなら空いている候補に近い AGV、同じなら ID の順。
    /// </summary>
    /// <param name="nearestCost">その AGV から、空いている候補のうち一番近いものまでの移動コスト（なければ null）。</param>
    public static IReadOnlyList<AgvSerialNumber> Order(IEnumerable<AgvDispatch> parking, Func<AgvSerialNumber, TimeSpan?> nearestCost) =>
        LowestBatteryFirst.Order(parking, agv => nearestCost(agv) ?? TimeSpan.MaxValue);

    /// <summary>
    /// 止める先を選ぶ。充電ピンのある待機パネル、一番近い待機パネル、一番近い受け渡しパネルの順。どれも空いていなければ null。
    /// </summary>
    public static PanelId? Choose(ParkingSpots spots, Func<PanelId, bool> isFree, Func<PanelId, TimeSpan?> cost)
    {
        ArgumentNullException.ThrowIfNull(spots);
        return (Nearest(spots.Pins, isFree, cost) ?? Nearest(spots.Standbys, isFree, cost) ?? Nearest(spots.Transfers, isFree, cost))?.Panel;
    }

    private static bool IsCharging(AgvDispatch agv) => agv.Charging.State is ChargingState.GoingToPort or ChargingState.Charging;

    private static bool IsSystemMovedInCorridor(AgvView view, IReadOnlySet<PanelId> corridor) =>
        view.Control.IsSystemControlled()
        && view.StopsAt is KnownAgvPosition stopsAt
        && corridor.Contains(stopsAt.Panel);
}
