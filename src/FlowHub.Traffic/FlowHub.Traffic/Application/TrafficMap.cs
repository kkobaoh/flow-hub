using FlowHub.Map;
using FlowHub.Map.Contracts;
using FlowHub.Routing.Contracts;
using FlowHub.Traffic.Domain;

namespace FlowHub.Traffic.Application;

/// <summary>
/// 交通整理が読む、今公開されているマップ（版）と、そこから引くもの（特殊消耗品受け渡しパネル、充電ピンのあるパネル）。
/// 交通整理の窓口のロックの中で使う。
/// </summary>
internal sealed class TrafficMap(IMapStore mapStore)
{
    /// <summary>充電ピンのあるパネルを集めたマップの版と、その ID。</summary>
    private (MapSnapshot? Map, HashSet<string> Panels) _chargingPins = (null, []);

    /// <summary>経路のグラフを作ったマップの版と、特殊消耗品受け渡しパネルを走れる AGV・走れない AGV のグラフ（入れ替えは参照の1回の書き込み）。</summary>
    private sealed record RouteGraphs(MapSnapshot Map, RouteGraph WithSpecial, RouteGraph WithoutSpecial);

    private RouteGraphs? _routeGraphs;

    /// <summary>今のマップ。</summary>
    /// <exception cref="InvalidOperationException">マップがまだ公開されていないとき。</exception>
    public MapSnapshot Current =>
        mapStore.Current is PublishedMap { Snapshot: var map } ? map : throw new InvalidOperationException("マップがまだ公開されていません。");

    /// <summary>
    /// 今のマップの、経路のグラフ（移動コストの見積もりや、1台の経路に使う）。見積もりのたびに作り直すと重いので、マップの版ごとに1回だけ作って持つ
    /// （グラフは、作ったあとは変わらない）。
    /// </summary>
    /// <param name="canTravelSpecialTransfer">特殊消耗品受け渡しパネルを走れるか。走れなければ、そのパネルを取り除いたグラフ。</param>
    /// <exception cref="InvalidOperationException">マップがまだ公開されていないとき。</exception>
    public RouteGraph RouteGraphFor(bool canTravelSpecialTransfer)
    {
        var map = Current;
        var graphs = _routeGraphs;
        if (graphs is null || !ReferenceEquals(graphs.Map, map))
        {
            graphs = new RouteGraphs(map, RouteGraphFactory.FromMap(map, canTravelSpecialTransfer: true), RouteGraphFactory.FromMap(map, canTravelSpecialTransfer: false));
            _routeGraphs = graphs;
        }

        return canTravelSpecialTransfer ? graphs.WithSpecial : graphs.WithoutSpecial;
    }

    /// <summary>特殊消耗品受け渡しパネルと、そのキャリアを下ろす角度。</summary>
    public Dictionary<string, int> SpecialPanelHeadings() =>
        Current.Panels
            .Where(panel => panel.Type == PanelType.SpecialTransfer && panel.CarrierLoweringHeading is LoweringHeadingAt)
            .ToDictionary(panel => panel.Id.Value, panel => ((LoweringHeadingAt)panel.CarrierLoweringHeading).Heading.Degrees);

    /// <summary>特殊消耗品受け渡しパネル（走れない AGV が入れないノード）。</summary>
    public HashSet<string> SpecialTransferPanels() =>
        Current.Panels.Where(panel => panel.Type == PanelType.SpecialTransfer).Select(panel => panel.Id.Value).ToHashSet();

    /// <summary>予約されている充電ポート（充電ピンのあるパネル）。マップがまだ公開されていなければ空。</summary>
    public HashSet<PanelId> ReservedChargingPorts(PanelReservations reservations) =>
        (mapStore.Current is PublishedMap { Snapshot: var map } ? map.Panels : [])
            .Where(panel => panel.HasChargingPin && reservations.OwnerOf(panel.Id) is not null)
            .Select(panel => panel.Id)
            .ToHashSet();

    /// <summary>
    /// 充電ピンのあるパネルか。マップがまだ公開されていなければ false。
    /// 後始末のたびに全台で引くので、充電ピンのあるパネルは、マップの版ごとに1回だけ集める。
    /// </summary>
    public bool HasChargingPin(string panel)
    {
        if (mapStore.Current is not PublishedMap { Snapshot: var map })
        {
            return false;
        }

        if (!ReferenceEquals(_chargingPins.Map, map))
        {
            _chargingPins = (map, map.Panels.Where(p => p.HasChargingPin).Select(p => p.Id.Value).ToHashSet());
        }

        return _chargingPins.Panels.Contains(panel);
    }
}
