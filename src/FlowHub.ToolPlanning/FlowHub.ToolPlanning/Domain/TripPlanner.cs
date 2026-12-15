using System.Diagnostics.CodeAnalysis;
using FlowHub.Consumables;
using FlowHub.Consumables.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.ToolPlanning.Contracts;
using FlowHub.Equipment.Contracts;

namespace FlowHub.ToolPlanning.Domain;

/// <summary>
/// 専用 AGV 搬送で運ぶときの、消耗品の種類と、キャリアの設定。まとめて運ぶのは、同じ消耗品の種類だけ。
/// </summary>
internal sealed record CarrierLoad(ConsumableKind Kind, CarrierCarriage Carriage);

/// <summary>
/// 装置のある品種の不足。
/// </summary>
/// <param name="Since">最初に不足を見つけた時刻。</param>
internal sealed record Shortage(DeviceSerialNumber Device, VarietyId Variety, int Count, DateTimeOffset Since, CarrierLoad Load)
{
    /// <summary>搬送の優先度（docs/domain/dispatching.md「搬送の優先度」。その装置のストッカーの設定の、装置ごとの優先度）。</summary>
    public TransportPriority Priority { get; init; } = TransportPriority.Unranked;
}

/// <summary>
/// 装置から回収する消耗品。
/// </summary>
/// <param name="Since">回収が必要だと判断した時刻。</param>
/// <param name="Station">返すステーション。</param>
/// <param name="Station">返すステーションと、選んだわけ。</param>
internal sealed record Recovery(DeviceSerialNumber Device, DeviceRecovery Item, DateTimeOffset Since, CarrierLoad Load, StationChoice Station)
{
    /// <summary>搬送の優先度（不整合は一番先、設定にある品種はその装置ごとの優先度、ほかは順位なし）。</summary>
    public TransportPriority Priority { get; init; } = TransportPriority.Unranked;
}

/// <summary>
/// 往復の向き。
/// </summary>
internal enum TripKind
{
    /// <summary>ステーションから装置へ届ける。</summary>
    Delivery,

    /// <summary>装置からステーションへ回収する。</summary>
    Recovery,
}

/// <summary>
/// 1往復ぶんの搬送の要求。
/// </summary>
/// <param name="Priority">搬送の優先度（まとめたものの中で一番先のもの）。</param>
/// <param name="NeededBy">必要時刻（まとめたものの中で一番早い時刻）。</param>
/// <param name="Station">届けるなら届ける元、回収するなら返す先のステーション。</param>
internal sealed record Trip(TripKind Kind, DeviceSerialNumber Device, StationSerialNumber Station, CarrierLoad Load, IReadOnlyList<ConsumableId> Cargo, TransportPriority Priority, DateTimeOffset NeededBy)
{
    /// <summary>搬送の方式。指名したものを届けるなら1回きりのカンバン、不整合を回収するなら異常の復旧、ほかはカンバン。</summary>
    public TransportMethod Method { get; init; } = TransportMethod.Kanban;

    /// <summary>ステーションを選んだわけと、往復のまとめ方（ログに出す文）。</summary>
    public string Reason { get; init; } = string.Empty;

    /// <summary>届けるなら、品種ごとの個数（ステーションに出してもらう数。指名したものも数に入る）。</summary>
    public IReadOnlyList<PickCount> PickCounts { get; init; } = [];

    /// <summary>届けるなら、そのうち指名したもの。</summary>
    public IReadOnlyList<ConsumableId> Designated { get; init; } = [];

    /// <summary>ステーションに出してもらう頼み（届ける往復の、品種ごとの個数と指名したもの）。</summary>
    public StationPickOrder PickOrder => new(PickCounts, Designated);
}

/// <summary>
/// 届ける往復と、ステーションに足りないぶん（補充を頼む数）。
/// </summary>
internal sealed record DeliveryPlan(IReadOnlyList<Trip> Trips, IReadOnlyDictionary<VarietyId, int> Lacking)
{
    /// <summary>指名されたのに、装置へ行けないステーションにあるので、届けなかった消耗品（待っていることを知らせる）。</summary>
    public IReadOnlyList<ConsumableId> UnreachableDesignated { get; init; } = [];
}

/// <summary>
/// 不足と回収から、1往復ぶんずつの搬送の要求を組み立てる。
/// </summary>
internal static class TripPlanner
{
    /// <summary>
    /// 届ける往復を組み立てる。搬送の優先度の順、同じなら不足を見つけた時刻の順、それも同じなら品種の ID の順（複数の装置なら装置の ID の順）に、
    /// ステーションにあるぶんを、装置の空きの数まで割り当てる。どのステーションから取るかは、ステーションの選び方で決める（<see cref="StationChooser"/>）。
    /// 同じ装置・同じステーション・同じ消耗品の種類ごとに、キャリアに入る個数で分ける。
    /// </summary>
    /// <param name="freeSlots">装置ごとの、届ける要求を出せる数。</param>
    /// <param name="stationStock">ステーションにある、届けられる品種の消耗品（入庫した順。指名されたものは入らない）。</param>
    /// <param name="designated">その装置へ届けるように指名された、その品種の消耗品（選ぶ順）。ステーションの選び方より先に使う。</param>
    /// <param name="distance">ステーションから不足している装置までの経路の距離（行けないか、その種類を扱わないステーションなら null。そこからは取らない）。</param>
    public static DeliveryPlan PlanDeliveries(
        IEnumerable<Shortage> shortages,
        IReadOnlyDictionary<DeviceSerialNumber, int> freeSlots,
        Func<VarietyId, IReadOnlyList<StationStock>> stationStock,
        Func<DeviceSerialNumber, VarietyId, IReadOnlyList<StationStock>> designated,
        StationSelectionRule rule,
        Func<StationSerialNumber, Shortage, int?> distance)
    {
        ArgumentNullException.ThrowIfNull(shortages);
        ArgumentNullException.ThrowIfNull(freeSlots);
        ArgumentNullException.ThrowIfNull(stationStock);
        ArgumentNullException.ThrowIfNull(designated);
        ArgumentNullException.ThrowIfNull(distance);

        var pools = new Dictionary<VarietyId, StockPool>();
        var free = new Dictionary<DeviceSerialNumber, int>(freeSlots);
        var lacking = new Dictionary<VarietyId, int>();
        var picks = new List<(Shortage Shortage, StationStock Stock, bool Designated, string Why)>();
        var unreachable = new List<ConsumableId>();

        var ordered = shortages
            .OrderBy(s => s.Priority, TransportPriorityOrder.Comparer)
            .ThenBy(s => s.Since)
            .ThenBy(s => s.Variety.Value, StringComparer.Ordinal)
            .ThenBy(s => s.Device.Value, StringComparer.Ordinal);
        foreach (var shortage in ordered)
        {
            if (!pools.TryGetValue(shortage.Variety, out var pool))
            {
                pool = new StockPool(stationStock(shortage.Variety));
                pools.Add(shortage.Variety, pool);
            }

            // 足りないかは、行けないステーションにあるものも数えて決める（補充を頼むのは、システムのどこにもないときだけ）
            var candidates = new Queue<StationStock>(designated(shortage.Device, shortage.Variety));
            var available = candidates.Count + pool.Count;
            if (available < shortage.Count)
            {
                lacking[shortage.Variety] = lacking.GetValueOrDefault(shortage.Variety) + shortage.Count - available;
            }

            var count = Math.Min(shortage.Count, free.GetValueOrDefault(shortage.Device));
            var taken = 0;

            // 指名されたものを先に（行けるステーションにあるものだけ）
            while (taken < count && candidates.TryDequeue(out var named))
            {
                if (distance(named.Station, shortage) is not null)
                {
                    picks.Add((shortage, named, true, Why(shortage, StationChooser.DesignatedReason(named.Station))));
                    taken++;
                }
                else
                {
                    unreachable.Add(named.Consumable);
                }
            }

            // そのあと、ステーションの選び方の順に
            foreach (var station in StationChooser.SupplyOrder(rule, count - taken, pool.Counts, pool.Oldest, s => distance(s, shortage)))
            {
                var why = taken < count
                    ? Why(shortage, StationChooser.SupplyReason(rule, station, distance(station, shortage) ?? 0, count - taken, pool.Counts.GetValueOrDefault(station)))
                    : string.Empty;
                while (taken < count && pool.TryTake(station, out var stock))
                {
                    picks.Add((shortage, stock, false, why));
                    taken++;
                }
            }

            free[shortage.Device] = free.GetValueOrDefault(shortage.Device) - taken;
        }

        var trips = picks
            .GroupBy(p => (p.Shortage.Device, p.Stock.Station, p.Shortage.Load))
            .SelectMany(group => group
                .Chunk(group.Key.Load.Carriage.Capacity)
                .Select((chunk, index) => new Trip(
                    TripKind.Delivery,
                    group.Key.Device,
                    group.Key.Station,
                    group.Key.Load,
                    chunk.Select(p => p.Stock.Consumable).ToArray(),
                    chunk.Select(p => p.Shortage.Priority).Aggregate(TransportPriorityOrder.Earlier),
                    chunk.Min(p => p.Shortage.Since))
                {
                    Method = chunk.Any(p => p.Designated) ? TransportMethod.OneTimeKanban : TransportMethod.Kanban,
                    Reason = TripReason(chunk.Select(p => p.Why), group.Key.Load, index, group.Count(), chunk.Length),
                    PickCounts = [.. chunk.GroupBy(p => p.Shortage.Variety).Select(g => new PickCount(g.Key, g.Count()))],
                    Designated = [.. chunk.Where(p => p.Designated).Select(p => p.Stock.Consumable)],
                }))
            .ToArray();

        return new DeliveryPlan(trips, lacking) { UnreachableDesignated = unreachable };
    }

    /// <summary>
    /// 回収の往復を組み立てる。不整合、設定にない品種、設定より多い品種、廃棄の順（同じ理由なら品種の ID、消耗品の ID の順。品種がわからないものは先）に積み、
    /// 同じ装置・同じ返す先・同じ消耗品の種類ごとにキャリアに入る個数で分ける。
    /// </summary>
    public static IReadOnlyList<Trip> PlanRecoveries(IEnumerable<Recovery> recoveries)
    {
        ArgumentNullException.ThrowIfNull(recoveries);

        return recoveries
            .OrderBy(r => r.Item.Reason)
            .ThenBy(r => (r.Item.Variety as KnownVariety)?.Variety.Value ?? string.Empty, StringComparer.Ordinal)
            .ThenBy(r => r.Item.Consumable.Value, StringComparer.Ordinal)
            .GroupBy(r => (r.Device, r.Station.Station, r.Load))
            .SelectMany(group => group
                .Chunk(group.Key.Load.Carriage.Capacity)
                .Select((chunk, index) => new Trip(
                    TripKind.Recovery,
                    group.Key.Device,
                    group.Key.Station,
                    group.Key.Load,
                    chunk.Select(r => r.Item.Consumable).ToArray(),
                    chunk.Select(r => r.Priority).Aggregate(TransportPriorityOrder.Earlier),
                    chunk.Min(r => r.Since))
                {
                    Method = chunk.Any(r => r.Item.Reason == RecoveryReason.Mismatch) ? TransportMethod.AbnormalRecovery : TransportMethod.Kanban,
                    Reason = TripReason(chunk.Select(r => r.Station.Reason), group.Key.Load, index, group.Count(), chunk.Length),
                }))
            .ToArray();
    }

    /// <summary>品種ごとの、ステーションを選んだわけ。</summary>
    private static string Why(Shortage shortage, string reason) => $"{shortage.Variety}：{reason}";

    /// <summary>
    /// 往復の理由の文：ステーションを選んだわけ（重なりは1つに）と、往復のまとめ方（同じ装置・ステーション・消耗品の種類のものを、キャリアに入る数まで）。
    /// </summary>
    /// <param name="index">まとめた組の中で、何往復目か（0 から）。</param>
    /// <param name="total">まとめた組の、全部の数。</param>
    /// <param name="count">この往復で運ぶ数。</param>
    public static string TripReason(IEnumerable<string> whys, CarrierLoad load, int index, int total, int count)
    {
        ArgumentNullException.ThrowIfNull(whys);
        ArgumentNullException.ThrowIfNull(load);
        var capacity = load.Carriage.Capacity;
        var trips = (total + capacity - 1) / capacity;
        var part = trips == 1
            ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"1往復で {count}個")
            : string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{total}個を {trips}往復に分けたうちの {index + 1}往復目で {count}個");
        var chosen = string.Join("；", whys.Where(w => w.Length > 0).Distinct());
        return string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"{chosen}。まとめ方：同じ装置・ステーション・消耗品の種類のものを、キャリアに {capacity}個までまとめた（{part}）");
    }
}

/// <summary>
/// ある品種の、ステーションごとの届けられる在庫（入庫した順）。取ったものは減る。
/// </summary>
internal sealed class StockPool
{
    private readonly Dictionary<StationSerialNumber, Queue<StationStock>> _byStation = [];
    private readonly Dictionary<StationSerialNumber, int> _oldest = [];

    /// <param name="stock">届けられる在庫（入庫した順）。</param>
    public StockPool(IReadOnlyList<StationStock> stock)
    {
        ArgumentNullException.ThrowIfNull(stock);
        for (var i = 0; i < stock.Count; i++)
        {
            var item = stock[i];
            if (!_byStation.TryGetValue(item.Station, out var queue))
            {
                queue = new Queue<StationStock>();
                _byStation.Add(item.Station, queue);
                _oldest.Add(item.Station, i);
            }

            queue.Enqueue(item);
        }
    }

    /// <summary>残っている数の合計。</summary>
    public int Count => _byStation.Values.Sum(q => q.Count);

    /// <summary>ステーションごとの残っている数。</summary>
    public IReadOnlyDictionary<StationSerialNumber, int> Counts => _byStation.ToDictionary(pair => pair.Key, pair => pair.Value.Count);

    /// <summary>ステーションごとの、一番古いものの入庫した順（小さいほど古い）。</summary>
    public IReadOnlyDictionary<StationSerialNumber, int> Oldest => _oldest;

    /// <summary>そのステーションから、一番古いものを1つ取る。</summary>
    public bool TryTake(StationSerialNumber station, [NotNullWhen(true)] out StationStock? stock)
    {
        if (_byStation.TryGetValue(station, out var queue) && queue.TryDequeue(out var taken))
        {
            stock = taken;
            return true;
        }

        stock = null;
        return false;
    }
}
