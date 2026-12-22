using FlowHub.Consumables.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.ToolPlanning.Contracts;
using FlowHub.Equipment.Contracts;

namespace FlowHub.ToolPlanning.Domain;

/// <summary>
/// 不足と回収が始まった時刻の覚え（docs/domain/consumables.md「必要時刻」）。最初に見つけた時刻を必要時刻にし、続いているあいだは変えない。
/// 続かなくなったもの（判断に出てこなかったもの）は忘れる。
/// </summary>
internal sealed class NeedClock
{
    private readonly Dictionary<(DeviceSerialNumber Device, VarietyId Variety), DateTimeOffset> _shortageSince = [];
    private readonly Dictionary<ConsumableId, DateTimeOffset> _recoverySince = [];

    /// <summary>その装置で、今不足している品種。出てこなかった品種の時刻は忘れる（ほかの装置のものは変えない）。</summary>
    public void KeepShortages(DeviceSerialNumber device, IEnumerable<VarietyId> varieties)
    {
        var keep = varieties.ToHashSet();
        foreach (var key in _shortageSince.Keys.Where(key => key.Device == device && !keep.Contains(key.Variety)).ToArray())
        {
            _shortageSince.Remove(key);
        }
    }

    /// <summary>その不足を最初に見つけた時刻（初めてなら、今の時刻を覚える）。</summary>
    public DateTimeOffset ShortageSince(DeviceSerialNumber device, VarietyId variety, DateTimeOffset now)
    {
        _shortageSince.TryAdd((device, variety), now);
        return _shortageSince[(device, variety)];
    }

    /// <summary>今、回収が要る消耗品。出てこなかったものの時刻は忘れる。</summary>
    public void KeepRecoveries(IEnumerable<ConsumableId> consumables)
    {
        var keep = consumables.ToHashSet();
        foreach (var key in _recoverySince.Keys.Where(key => !keep.Contains(key)).ToArray())
        {
            _recoverySince.Remove(key);
        }
    }

    /// <summary>その回収が必要だと最初に判断した時刻（初めてなら、今の時刻を覚える）。</summary>
    public DateTimeOffset RecoverySince(ConsumableId consumable, DateTimeOffset now)
    {
        _recoverySince.TryAdd(consumable, now);
        return _recoverySince[consumable];
    }
}

/// <summary>搬送の優先度の決め方（docs/domain/dispatching.md「搬送の優先度」）。</summary>
internal static class TransportPriorities
{
    /// <summary>装置ごとの優先度を、配車に渡す搬送の優先度にする。</summary>
    public static TransportPriority Of(DevicePriority priority) => priority switch
    {
        RankedDevicePriority ranked => TransportPriority.Rank(ranked.Rank),
        UnrankedDevicePriority => TransportPriority.Unranked,
        _ => throw new ArgumentOutOfRangeException(nameof(priority), priority, "知らない優先度です。"),
    };

    /// <summary>
    /// 回収の搬送の優先度。不整合（異常の復旧）は一番先、設定にある品種はその装置ごとの優先度、設定にない品種や品種のわからないものは順位なし。
    /// </summary>
    /// <param name="devicePriority">その装置の、品種の装置ごとの優先度。</param>
    public static TransportPriority OfRecovery(DeviceRecovery item, Func<VarietyId, DevicePriority> devicePriority)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(devicePriority);
        return (item.Reason, item.Variety) switch
        {
            (RecoveryReason.Mismatch, _) => TransportPriority.First,
            (_, KnownVariety known) => Of(devicePriority(known.Variety)),
            _ => TransportPriority.Unranked,
        };
    }
}

/// <summary>消耗品の種類の、運ぶものの設定の読み方。</summary>
internal static class Carriages
{
    /// <summary>
    /// 専用 AGV 搬送の消耗品の種類か。プレート搬送（ダイシングブレード、プリカットボード）は、プレートごと届ける。
    /// </summary>
    public static bool IsCarriedByAgv(ConsumableKindSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings.Carriage switch
        {
            CarrierCarriage => true,
            PlateCarriage => false,
            var other => throw new InvalidOperationException($"知らない運ぶものの設定です（{other}）。"),
        };
    }

    /// <summary>専用 AGV 搬送の消耗品の種類の、キャリアの設定。</summary>
    /// <exception cref="InvalidOperationException">専用 AGV 搬送でないとき。</exception>
    public static CarrierLoad LoadOf(ConsumableKindSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings.Carriage switch
        {
            CarrierCarriage carriage => new CarrierLoad(settings.Kind, carriage),
            var other => throw new InvalidOperationException($"{settings.Kind.Name} は専用 AGV 搬送ではありません（{other}）。"),
        };
    }
}

/// <summary>搬送の中身の数え方（画面の搬送の一覧に出す）。</summary>
internal static class CargoCounts
{
    /// <summary>品種ごとの数（品種の ID の順。わからないものは最後）。</summary>
    public static IReadOnlyList<CargoCount> ByVariety(IEnumerable<ConsumableVariety> varieties) =>
        [.. varieties
            .Select(variety => (variety as KnownVariety)?.Variety)
            .GroupBy(variety => variety)
            .OrderBy(g => g.Key is null)
            .ThenBy(g => g.Key?.Value, StringComparer.Ordinal)
            .Select(g => new CargoCount(g.Key is { } variety ? ConsumableVariety.Of(variety) : ConsumableVariety.Unknown, g.Count()))];

    /// <summary>
    /// プレートを届ける搬送の中身。できる前は、頼んだ中身で数える。指名したものを載せるなら1回きりのカンバン、ほかはカンバン。
    /// </summary>
    /// <param name="varietyOf">できたプレートに載っている消耗品の品種。</param>
    public static TransportDescription OfPlate(PlateRequestRecord plate, Func<ConsumableId, ConsumableVariety> varietyOf)
    {
        ArgumentNullException.ThrowIfNull(plate);
        ArgumentNullException.ThrowIfNull(varietyOf);
        var cargo = plate.Stage == PlateRequestStage.Made
            ? ByVariety(plate.Made.Select(varietyOf))
            : [.. plate.Contents.Select(c => new CargoCount(ConsumableVariety.Of(c.Variety), c.Count))];
        var method = plate.Designated.Count > 0 ? TransportMethod.OneTimeKanban : TransportMethod.Kanban;
        return new TransportDescription(TransportPurpose.Delivery, method, cargo, [.. plate.Made]) { Plate = new PlateAtPlace(plate.PlateType, plate.Device, plate.Place) };
    }
}

/// <summary>
/// プレートの順：優先度、同じなら必要時刻（要るようになった時刻）、装置の ID、置き場所の番号。プレートを頼む順（docs/domain/dispatching.md「搬送の優先度」）と、
/// 積んだまま止まったプレートの届け先を選ぶ順（docs/domain/dispatching.md「搬送の流れ」）で同じ。
/// </summary>
internal static class PlateSequence
{
    /// <summary>プレートの要る置き場所を、頼む順に並べる。</summary>
    public static IReadOnlyList<PlateNeed> Sort(IEnumerable<PlateNeed> needs) => Sort(needs, n => (n.Priority, n.NeededBy, n.Device, n.Place));

    /// <summary>届け先にできる置き場所を、選ぶ順に並べる。</summary>
    public static IReadOnlyList<PlateDestination> Sort(IEnumerable<PlateDestination> destinations) => Sort(destinations, d => (d.Priority, d.NeededBy, d.Device, d.Place));

    private static IReadOnlyList<T> Sort<T>(IEnumerable<T> places, Func<T, (DevicePriority Priority, DateTimeOffset NeededBy, DeviceSerialNumber Device, int Place)> keyOf) =>
        [.. places
            .Select(place => (Place: place, Key: keyOf(place)))
            .OrderBy(p => TransportPriorities.Of(p.Key.Priority), TransportPriorityOrder.Comparer)
            .ThenBy(p => p.Key.NeededBy)
            .ThenBy(p => p.Key.Device.Value, StringComparer.Ordinal)
            .ThenBy(p => p.Key.Place)
            .Select(p => p.Place)];
}

/// <summary>積んだまま止まっている AGV のものの行き先。</summary>
internal abstract record CarriedDecision
{
    private CarriedDecision()
    {
    }

    /// <summary>必要な装置がないので、全部をステーションへ返す。</summary>
    public sealed record ReturnAll : CarriedDecision;

    /// <summary>装置へ届ける。</summary>
    /// <param name="Picks">届けるもの。</param>
    /// <param name="NeededBy">必要時刻（届ける品種の不足のうち、一番早い時刻）。</param>
    /// <param name="CargoRemains">届けたあとも、まだ積んだままのものがあるか。</param>
    public sealed record DeliverTo(DeviceSerialNumber Device, IReadOnlyList<ConsumableId> Picks, DateTimeOffset NeededBy, bool CargoRemains) : CarriedDecision;
}

/// <summary>
/// 積んだまま止まっている AGV のものの行き先の決め方（docs/domain/dispatching.md「搬送の流れ」）。副作用のない計算。
/// </summary>
internal static class CarriedPlanner
{
    /// <summary>
    /// 届けられるものが装置で必要なら、優先度が一番先（同じなら不足の必要時刻が一番早い）の装置にだけ、不足している品種を、空きの数まで届ける
    /// （残りがあれば、届けたあとに返す）。必要な装置がなければ、全部を返す。
    /// </summary>
    /// <param name="carried">積んでいるもののうち、届ける予約をしていないもの。</param>
    public static CarriedDecision Decide(IReadOnlyList<CarriedConsumable> carried, IReadOnlyList<Shortage> shortages, IReadOnlyDictionary<DeviceSerialNumber, int> freeSlots)
    {
        ArgumentNullException.ThrowIfNull(carried);
        ArgumentNullException.ThrowIfNull(shortages);
        ArgumentNullException.ThrowIfNull(freeSlots);
        var deliverable = carried.Where(c => c.Deliverable).ToArray();
        var target = shortages
            .Where(s => freeSlots[s.Device] > 0 && deliverable.Any(c => c.Variety == ConsumableVariety.Of(s.Variety)))
            .OrderBy(s => s.Priority, TransportPriorityOrder.Comparer)
            .ThenBy(s => s.Since)
            .ThenBy(s => s.Variety.Value, StringComparer.Ordinal)
            .ThenBy(s => s.Device.Value, StringComparer.Ordinal)
            .FirstOrDefault();
        if (target is null)
        {
            return new CarriedDecision.ReturnAll();
        }

        // その装置で不足している品種を、空きの数まで選ぶ
        var picks = new List<ConsumableId>();
        var since = target.Since;
        foreach (var shortage in shortages.Where(s => s.Device == target.Device).OrderBy(s => s.Priority, TransportPriorityOrder.Comparer).ThenBy(s => s.Since).ThenBy(s => s.Variety.Value, StringComparer.Ordinal))
        {
            var take = deliverable
                .Where(c => c.Variety == ConsumableVariety.Of(shortage.Variety) && !picks.Contains(c.Id))
                .Take(Math.Min(shortage.Count, freeSlots[target.Device] - picks.Count))
                .Select(c => c.Id)
                .ToArray();
            if (take.Length > 0)
            {
                picks.AddRange(take);
                since = since < shortage.Since ? since : shortage.Since;
            }
        }

        return new CarriedDecision.DeliverTo(target.Device, picks, since, CargoRemains: picks.Count < carried.Count);
    }
}

/// <summary>ステーションに出す ID を頼んでいる途中の往復の数え方（同じ不足に、二重に頼まないため）。</summary>
internal static class PendingPicks
{
    /// <summary>
    /// その装置の不足（品種ごとの数）から、頼んでいる途中の往復でその装置へ届けるぶんを引いた残り。残りが 0 以下の品種は外す。並びは不足の並びのまま。
    /// </summary>
    public static IReadOnlyList<KeyValuePair<VarietyId, int>> Remaining(
        DeviceSerialNumber device, IReadOnlyDictionary<VarietyId, int> shortages, IEnumerable<Trip> picking)
    {
        ArgumentNullException.ThrowIfNull(shortages);
        ArgumentNullException.ThrowIfNull(picking);
        var inFlight = picking
            .Where(trip => trip.Device == device)
            .SelectMany(trip => trip.PickCounts)
            .GroupBy(count => count.Variety)
            .ToDictionary(group => group.Key, group => group.Sum(count => count.Count));
        return [.. shortages
            .Select(pair => KeyValuePair.Create(pair.Key, pair.Value - inFlight.GetValueOrDefault(pair.Key)))
            .Where(pair => pair.Value > 0)];
    }
}
