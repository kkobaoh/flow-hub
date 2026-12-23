using FlowHub.Consumables.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;

namespace FlowHub.ToolPlanning.Domain;

/// <summary>回収の判断。</summary>
/// <param name="Recoveries">回収するものと、返すステーション。</param>
/// <param name="Needed">回収が要る消耗品のすべて（返す先がなくて待つものも含む）。</param>
/// <param name="Unreachable">返す先に行けないので、回収を頼まずに待つもの。</param>
/// <param name="NoStation">その種類を扱うステーションがないので、回収を頼まずに待つもの（2026-12-10 に推奨で決定）。</param>
internal sealed record RecoveryPlan(
    IReadOnlyList<Recovery> Recoveries, IReadOnlyList<ConsumableId> Needed, IReadOnlyList<ConsumableId> Unreachable, IReadOnlyList<ConsumableId> NoStation);

/// <summary>
/// 専用 AGV で運ぶ消耗品の、不足と回収の判断（docs/domain/consumables.md「配車」）。1回で写した様子（<see cref="PlanningSnapshot"/>）だけから決める。
/// </summary>
/// <remarks>
/// 距離は、要る組（<see cref="ReturnDistances"/>、<see cref="SupplyDistances"/>）を先に返し、聞いた答えを関数で受け取る（配車に聞くのは、呼ぶ側）。
/// 副作用は、始まった時刻の覚え（<see cref="NeedClock"/>）を進めることだけ。
/// </remarks>
internal static class ConsumableNeeds
{
    /// <summary>ストッカーが詰まっている装置と、足りない品種（装置の並びのまま。品種は ID の順）。</summary>
    public static IReadOnlyList<StockerJam> StockerJams(PlanningSnapshot snapshot) =>
    [
        .. snapshot.Devices
            .Where(view => view.Needs.StockerJammed)
            .Select(view => new StockerJam(
                view.Device,
                [.. view.Needs.Shortages.Where(s => s.Value > 0).OrderBy(s => s.Key.Value, StringComparer.Ordinal).Select(s => new LackingVariety(s.Key, s.Value))])),
    ];

    /// <summary>装置ごとの空きの数。頼んでいる途中の往復で届けるぶんは引く。</summary>
    /// <param name="picking">ステーションに出す消耗品を頼んでいる途中の、届ける往復。</param>
    public static IReadOnlyDictionary<DeviceSerialNumber, int> FreeSlots(PlanningSnapshot snapshot, IReadOnlyCollection<Trip> picking) =>
        snapshot.Devices.ToDictionary(view => view.Device, view => view.Needs.FreeSlots - picking.Where(trip => trip.Device == view.Device).Sum(trip => trip.Cargo.Count));

    /// <summary>専用 AGV で届ける不足（装置の並びのまま）。頼んでいる途中の往復で届けるぶんは、もう手当てしたものとして引く。</summary>
    /// <param name="picking">ステーションに出す消耗品を頼んでいる途中の、届ける往復。</param>
    public static IReadOnlyList<Shortage> Shortages(PlanningSnapshot snapshot, IReadOnlyCollection<Trip> picking, NeedClock clock, DateTimeOffset now) =>
        [.. snapshot.Devices.SelectMany(view => ShortagesOf(view, snapshot, picking, clock, now))];

    private static Shortage[] ShortagesOf(DevicePlanningView view, PlanningSnapshot snapshot, IReadOnlyCollection<Trip> picking, NeedClock clock, DateTimeOffset now)
    {
        var device = view.Device;
        clock.KeepShortages(device, view.Needs.Shortages.Keys);
        return
        [
            .. PendingPicks.Remaining(device, view.Needs.Shortages, picking)
                .Where(pair => CarriedByAgv(snapshot.KindOf(pair.Key), snapshot))
                .Select(pair => new Shortage(device, pair.Key, pair.Value, clock.ShortageSince(device, pair.Key, now), LoadOf(snapshot.KindOf(pair.Key), snapshot))
                {
                    Priority = TransportPriorities.Of(view.PriorityOf(pair.Key)),
                }),
        ];
    }

    // ---- 回収 ----

    /// <summary><see cref="Recoveries"/> に要る距離：回収するものの装置から、返す先の候補のステーションまで。</summary>
    public static IEnumerable<DistanceRequest> ReturnDistances(PlanningSnapshot snapshot) =>
        RecoverableItems(snapshot).SelectMany(r => StationsHandling(r.Item.Kind, snapshot).Select(station => ReturnDistance(r.View, r.Item.Kind, station, snapshot)));

    /// <summary>
    /// 回収するものと、返すステーション（<see cref="StationChooser.ReturnTo"/>）。返す先がなければ、頼まずに待つ。
    /// 必要時刻は、回収が必要だと最初に判断した時刻（返す先が決まってから数える）。
    /// </summary>
    /// <param name="distance">経路の距離（行けなければ null）。<see cref="ReturnDistances"/> の組だけを聞く。</param>
    /// <param name="traffic">ステーションの混み具合（返すことにしたぶんを、ここに足していく）。</param>
    public static RecoveryPlan Recoveries(PlanningSnapshot snapshot, Func<DistanceRequest, int?> distance, StationTraffic traffic, NeedClock clock, DateTimeOffset now)
    {
        var (recoveries, needed, unreachable, noStation) = (new List<Recovery>(), new List<ConsumableId>(), new List<ConsumableId>(), new List<ConsumableId>());
        foreach (var (view, item) in RecoverableItems(snapshot))
        {
            needed.Add(item.Consumable);
            var handling = StationsHandling(item.Kind, snapshot);
            if (handling.Count == 0)
            {
                noStation.Add(item.Consumable);
            }
            else if (StationChooser.ReturnTo(
                snapshot.OriginOf(item.Consumable),
                handling,
                station => distance(ReturnDistance(view, item.Kind, station, snapshot)),
                station => traffic.IsCrowdedFor(view.Device, station)) is not { } station)
            {
                unreachable.Add(item.Consumable);
            }
            else
            {
                traffic.NoteReturn(view.Device, station.Station);
                recoveries.Add(new Recovery(view.Device, item, clock.RecoverySince(item.Consumable, now), LoadOf(item.Kind, snapshot), station)
                {
                    Priority = TransportPriorities.OfRecovery(item, view.PriorityOf),
                });
            }
        }

        clock.KeepRecoveries(needed);
        return new RecoveryPlan(recoveries, needed, unreachable, noStation);
    }

    private static IEnumerable<(DevicePlanningView View, DeviceRecovery Item)> RecoverableItems(PlanningSnapshot snapshot) =>
        snapshot.Devices.SelectMany(view => view.Needs.Recoveries.Where(item => CarriedByAgv(item.Kind, snapshot)).Select(item => (view, item)));

    private static DistanceRequest ReturnDistance(DevicePlanningView view, ConsumableKind kind, StationSerialNumber station, PlanningSnapshot snapshot) =>
        new(DistanceStart.FromPanel(view.Endpoint.Panel, LoadOf(kind, snapshot).Carriage.Carrier), snapshot.StationEndpoint(station).Panel);

    // ---- 届ける ----

    /// <summary><see cref="SupplyDistance"/> に要る距離：不足している種類を扱うステーションから、その装置まで。</summary>
    public static IEnumerable<DistanceRequest> SupplyDistances(IEnumerable<Shortage> shortages, PlanningSnapshot snapshot) =>
        shortages.SelectMany(shortage => snapshot.StationsHandling(shortage.Load.Kind).Select(station => SupplyRequest(station, shortage, snapshot)));

    /// <summary>そのステーションから、不足している装置までの距離。行けないか、その種類を扱わないステーションなら null。</summary>
    /// <param name="distance">経路の距離（行けなければ null）。<see cref="SupplyDistances"/> の組だけを聞く。</param>
    public static int? SupplyDistance(StationSerialNumber station, Shortage shortage, PlanningSnapshot snapshot, Func<DistanceRequest, int?> distance) =>
        snapshot.StationsHandling(shortage.Load.Kind).Contains(station) ? distance(SupplyRequest(station, shortage, snapshot)) : null;

    private static DistanceRequest SupplyRequest(StationSerialNumber station, Shortage shortage, PlanningSnapshot snapshot) =>
        new(
            DistanceStart.FromPanel(snapshot.StationEndpoint(station).Panel, shortage.Load.Carriage.Carrier),
            snapshot.Devices.Single(view => view.Device == shortage.Device).Endpoint.Panel);

    // ---- 種類の設定 ----

    private static IReadOnlyList<StationSerialNumber> StationsHandling(ConsumableKind kind, PlanningSnapshot snapshot) =>
        StationChooser.HandlingAll([kind], snapshot.Stations, snapshot.StationsHandling);

    /// <summary>専用 AGV 搬送の消耗品の種類か（プレート搬送は、プレートごと届ける）。</summary>
    private static bool CarriedByAgv(ConsumableKind kind, PlanningSnapshot snapshot) => Carriages.IsCarriedByAgv(snapshot.SettingsOf(kind));

    /// <summary>専用 AGV 搬送の消耗品の種類の、キャリアの設定。</summary>
    private static CarrierLoad LoadOf(ConsumableKind kind, PlanningSnapshot snapshot) => Carriages.LoadOf(snapshot.SettingsOf(kind));
}
