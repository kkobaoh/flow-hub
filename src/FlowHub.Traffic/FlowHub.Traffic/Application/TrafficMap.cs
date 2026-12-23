using FlowHub.Map;
using FlowHub.Map.Contracts;
using FlowHub.PathPlanning.Contracts;
using FlowHub.Routing.Contracts;
using FlowHub.Traffic.Domain;

namespace FlowHub.Traffic.Application;

/// <summary>
/// 交通整理が読む、今公開されているマップ（版）と、そこから引くもの（特殊消耗品受け渡しパネル、充電ピンのあるパネル）。
/// 交通整理の窓口のロックの中で使う。
/// </summary>
internal sealed class TrafficMap(IMapReader mapReader)
{
    /// <summary>
    /// マップの版ごとに1回だけ作って持つもの（どれも、作ったあとは変わらない。入れ替えは参照の1回の書き込み）：
    /// 経路のグラフ（特殊消耗品受け渡しパネルを走れる AGV・走れない AGV）、全台の計画用のマップ、特殊消耗品受け渡しパネルとその角度、充電ピンのあるパネル。
    /// </summary>
    private sealed record Derived(
        MapSnapshot Map,
        RouteGraph WithSpecial,
        RouteGraph WithoutSpecial,
        PlanningMap Planning,
        IReadOnlyDictionary<string, int> SpecialHeadings,
        IReadOnlySet<string> SpecialPanels,
        IReadOnlySet<string> ChargingPins)
    {
        public static Derived Of(MapSnapshot map) => new(
            map,
            RouteGraphFactory.FromMap(map, canTravelSpecialTransfer: true),
            RouteGraphFactory.FromMap(map, canTravelSpecialTransfer: false),
            PlanningMapFactory.FromMap(map),
            map.Panels
                .Where(panel => panel.Type == PanelType.SpecialTransfer && panel.CarrierLoweringHeading is LoweringHeadingAt)
                .ToDictionary(panel => panel.Id.Value, panel => ((LoweringHeadingAt)panel.CarrierLoweringHeading).Heading.Degrees),
            map.Panels.Where(panel => panel.Type == PanelType.SpecialTransfer).Select(panel => panel.Id.Value).ToHashSet(),
            map.Panels.Where(panel => panel.HasChargingPin).Select(panel => panel.Id.Value).ToHashSet());
    }

    private Derived? _derived;

    /// <summary>今のマップ。</summary>
    /// <exception cref="InvalidOperationException">マップがまだ公開されていないとき。</exception>
    public MapSnapshot Current =>
        mapReader.Current is PublishedMap { Snapshot: var map } ? map : throw new InvalidOperationException("マップがまだ公開されていません。");

    /// <summary>
    /// 今のマップの、経路のグラフ（移動コストの見積もりや、1台の経路に使う）。見積もりのたびに作り直すと重いので、マップの版ごとに1回だけ作って持つ。
    /// </summary>
    /// <param name="canTravelSpecialTransfer">特殊消耗品受け渡しパネルを走れるか。走れなければ、そのパネルを取り除いたグラフ。</param>
    /// <exception cref="InvalidOperationException">マップがまだ公開されていないとき。</exception>
    public RouteGraph RouteGraphFor(bool canTravelSpecialTransfer) =>
        canTravelSpecialTransfer ? DerivedOf(Current).WithSpecial : DerivedOf(Current).WithoutSpecial;

    /// <summary>今のマップの、全台の経路の計画に渡すマップ（マップの版ごとに1回だけ作る）。</summary>
    /// <exception cref="InvalidOperationException">マップがまだ公開されていないとき。</exception>
    public PlanningMap PlanningMap() => DerivedOf(Current).Planning;

    /// <summary>特殊消耗品受け渡しパネルと、そのキャリアを下ろす角度。</summary>
    public IReadOnlyDictionary<string, int> SpecialPanelHeadings() => DerivedOf(Current).SpecialHeadings;

    /// <summary>特殊消耗品受け渡しパネル（走れない AGV が入れないノード）。</summary>
    public IReadOnlySet<string> SpecialTransferPanels() => DerivedOf(Current).SpecialPanels;

    /// <summary>予約されている充電ポート（充電ピンのあるパネル）。マップがまだ公開されていなければ空。</summary>
    public HashSet<PanelId> ReservedChargingPorts(PanelReservations reservations) =>
        (mapReader.Current is PublishedMap { Snapshot: var map } ? map.Panels : [])
            .Where(panel => panel.HasChargingPin && reservations.OwnerOf(panel.Id) is not null)
            .Select(panel => panel.Id)
            .ToHashSet();

    /// <summary>
    /// 充電ピンのあるパネルか。マップがまだ公開されていなければ false。
    /// 後始末のたびに全台で引くので、充電ピンのあるパネルは、マップの版ごとに1回だけ集める。
    /// </summary>
    public bool HasChargingPin(string panel) =>
        mapReader.Current is PublishedMap { Snapshot: var map } && DerivedOf(map).ChargingPins.Contains(panel);

    /// <summary>その版から引いたもの。版が変わっていたら作り直す。</summary>
    private Derived DerivedOf(MapSnapshot map)
    {
        var derived = _derived;
        if (derived is null || !ReferenceEquals(derived.Map, map))
        {
            derived = Derived.Of(map);
            _derived = derived;
        }

        return derived;
    }
}
