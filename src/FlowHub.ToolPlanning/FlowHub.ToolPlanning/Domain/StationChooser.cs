using FlowHub.Consumables.Contracts;
using FlowHub.Equipment.Contracts;
using static System.FormattableString;

namespace FlowHub.ToolPlanning.Domain;

/// <summary>選んだステーションと、選んだわけ（ログに出す文。docs/design-checklist.md「判断の理由と用語」）。</summary>
internal sealed record StationChoice(StationSerialNumber Station, string Reason);

/// <summary>まとめて返すもの（わけの文に出す言葉）。</summary>
/// <param name="Held">AGV やプレートに、どうあるか。</param>
/// <param name="From">距離を測るもと。</param>
internal sealed record ReturnedLoad(string Held, string From)
{
    /// <summary>積んだまま止まった AGV のもの。</summary>
    public static ReturnedLoad OnAgv { get; } = new("積んでいる", " AGV ");

    /// <summary>装置から回収するプレートに載っているもの。</summary>
    public static ReturnedLoad OnPlate { get; } = new("載っている", "装置");
}

/// <summary>
/// 届ける元と返す先のステーションを選ぶ（docs/domain/consumables.md「ステーション」「返すステーションの選び方」）。行けないステーション（距離が null）は選ばない。
/// 同じなら、ステーションの ID の順。選んだわけも返す。
/// </summary>
internal static class StationChooser
{
    /// <summary>
    /// 不足を満たすために、在庫を取るステーションの順。
    /// 装置から近い順なら、必要な数がそろうステーションを先に、そのなかで装置に近い順。古いものからなら、その品種の一番古いものが古い順。
    /// </summary>
    /// <param name="available">ステーションごとの、その品種の届けられる数。</param>
    /// <param name="oldest">ステーションごとの、その品種の一番古いものの入庫した順（小さいほど古い）。</param>
    /// <param name="distanceToDevice">ステーションから装置までの経路の距離（行けなければ null）。</param>
    public static IReadOnlyList<StationSerialNumber> SupplyOrder(
        StationSelectionRule rule,
        int needed,
        IReadOnlyDictionary<StationSerialNumber, int> available,
        IReadOnlyDictionary<StationSerialNumber, int> oldest,
        Func<StationSerialNumber, int?> distanceToDevice)
    {
        ArgumentNullException.ThrowIfNull(available);
        ArgumentNullException.ThrowIfNull(oldest);
        ArgumentNullException.ThrowIfNull(distanceToDevice);

        var candidates = available
            .Where(pair => pair.Value > 0 && distanceToDevice(pair.Key) is not null)
            .Select(pair => (Station: pair.Key, Count: pair.Value, Distance: distanceToDevice(pair.Key)!.Value))
            .ToArray();
        var ordered = rule switch
        {
            StationSelectionRule.Nearest => candidates.OrderBy(c => c.Count >= needed ? 0 : 1).ThenBy(c => c.Distance),
            StationSelectionRule.Oldest => candidates.OrderBy(c => oldest.GetValueOrDefault(c.Station, int.MaxValue)),
            _ => throw new ArgumentOutOfRangeException(nameof(rule), rule, "知らない選び方です。"),
        };
        return [.. ordered.ThenBy(c => c.Station.Value, StringComparer.Ordinal).Select(c => c.Station)];
    }

    /// <summary>在庫を取るステーションを選んだわけ（選び方、装置までの距離、要る数がそろうか）。</summary>
    /// <param name="needed">そのステーションを選んだときに、まだ要った数。</param>
    /// <param name="available">そのステーションの、その品種の届けられる数。</param>
    public static string SupplyReason(StationSelectionRule rule, StationSerialNumber station, int distance, int needed, int available)
    {
        ArgumentNullException.ThrowIfNull(station);
        var enough = available >= needed ? Invariant($"要る {needed}個がそろう") : Invariant($"要る {needed}個のうち {available}個がある");
        return rule switch
        {
            StationSelectionRule.Nearest => Invariant($"{station} から（選び方は近い順。装置まで {distance}mm、{enough}）"),
            StationSelectionRule.Oldest => Invariant($"{station} から（選び方は古いものから。古いものがある順に取る。装置まで {distance}mm、{enough}）"),
            _ => throw new ArgumentOutOfRangeException(nameof(rule), rule, "知らない選び方です。"),
        };
    }

    /// <summary>指名したものを取るわけ。</summary>
    public static string DesignatedReason(StationSerialNumber station) => Invariant($"{station} から（指名したもの）");

    /// <summary>
    /// 返す先の候補：渡した消耗品の種類を、すべて扱うステーション（並びは <paramref name="stations"/> の順）。
    /// 種類が1つもわからなければ、どのステーションも候補にする（種類のわからないものは、候補を狭めない）。
    /// </summary>
    /// <param name="kinds">返すものの、わかっている消耗品の種類（重なっていてもよい）。</param>
    /// <param name="stations">すべてのステーション。</param>
    /// <param name="handling">その消耗品の種類を扱うステーション。</param>
    public static IReadOnlyList<StationSerialNumber> HandlingAll(
        IReadOnlyCollection<ConsumableKind> kinds, IReadOnlyList<StationSerialNumber> stations, Func<ConsumableKind, IReadOnlyCollection<StationSerialNumber>> handling)
    {
        ArgumentNullException.ThrowIfNull(kinds);
        ArgumentNullException.ThrowIfNull(stations);
        ArgumentNullException.ThrowIfNull(handling);

        var each = kinds.Distinct().Select(handling).ToArray();
        return [.. stations.Where(station => each.All(handlers => handlers.Contains(station)))];
    }

    /// <summary>
    /// 装置から1個ずつ回収したものを返すステーション。出したステーションがわかり、その種類を扱い、行けるならそこ。
    /// そうでなければ、その種類を扱うステーションのうち一番近いところ。どこへも行けなければ、返さない（null）。
    /// 出したステーションが混んでいれば、混んでいないもののうち一番近いところ（どこも混んでいれば、出したステーションのまま）。
    /// </summary>
    /// <param name="handling">その消耗品の種類を扱うステーション。</param>
    /// <param name="distanceFromHere">今いるところ（装置）からステーションまでの経路の距離（行けなければ null）。</param>
    /// <param name="isCrowded">そのステーションが混んでいるか（<see cref="StationTraffic"/>）。</param>
    public static StationChoice? ReturnTo(
        ConsumableOrigin origin, IReadOnlyCollection<StationSerialNumber> handling, Func<StationSerialNumber, int?> distanceFromHere, Func<StationSerialNumber, bool> isCrowded)
    {
        ArgumentNullException.ThrowIfNull(origin);
        ArgumentNullException.ThrowIfNull(handling);
        ArgumentNullException.ThrowIfNull(distanceFromHere);
        ArgumentNullException.ThrowIfNull(isCrowded);

        if (origin is KnownOrigin known && handling.Contains(known.Station) && distanceFromHere(known.Station) is { } toOrigin)
        {
            if (!isCrowded(known.Station))
            {
                return new StationChoice(known.Station, Invariant($"{known.Station} へ（出したステーション。{toOrigin}mm）"));
            }

            return Nearest(handling.Where(station => !isCrowded(station)), distanceFromHere) is { } free
                ? new StationChoice(free, Invariant($"{free} へ（混んでいないステーションで一番近い。{distanceFromHere(free)}mm。出したステーション {known.Station} は混んでいる）"))
                : new StationChoice(known.Station, Invariant($"{known.Station} へ（出したステーション。{toOrigin}mm。混んでいるが、ほかも混んでいるか行けない）"));
        }

        var nearest = Nearest(handling, distanceFromHere);
        if (nearest is null)
        {
            return null;
        }

        var why = origin switch
        {
            KnownOrigin k when !handling.Contains(k.Station) => Invariant($"出したステーション {k.Station} は、この種類を扱わない"),
            KnownOrigin k => Invariant($"出したステーション {k.Station} へは行けない"),
            _ => "出したステーションはわからない",
        };
        return new StationChoice(nearest, Invariant($"{nearest} へ（その種類を扱うステーションで一番近い。{distanceFromHere(nearest)}mm。{why}）"));
    }

    /// <summary>行けるステーションのうち、一番近いところ（同じなら ID の順）。どこへも行けなければ null。</summary>
    private static StationSerialNumber? Nearest(IEnumerable<StationSerialNumber> stations, Func<StationSerialNumber, int?> distanceFromHere) =>
        stations
            .Where(station => distanceFromHere(station) is not null)
            .OrderBy(station => distanceFromHere(station))
            .ThenBy(station => station.Value, StringComparer.Ordinal)
            .FirstOrDefault();

    /// <summary>
    /// まとめて返すもの（積んだまま止まった AGV のものと、装置から回収するプレート）を返すステーション（docs/domain/consumables.md「返すステーションの選び方」）。候補は、返すものの種類をすべて扱い、行けるステーション。
    /// 候補のうち、返すものをいちばん多く出したステーションを選ぶ。同じ数なら近いほう（同じなら ID の順）。
    /// 出したステーションがどれも候補にないか、わからなければ、一番近い候補。どこへも行けなければ、返さない（null）。
    /// </summary>
    /// <param name="origins">返すもの1つずつの、出したステーション。</param>
    /// <param name="handling">返すものの種類をすべて扱うステーション（<see cref="HandlingAll"/>）。</param>
    /// <param name="distance">今いるところ（積んだまま止まっている AGV、プレートのある装置）からステーションまでの経路の距離（行けなければ null）。</param>
    public static StationChoice? ReturnToMostIssued(
        ReturnedLoad load, IReadOnlyCollection<ConsumableOrigin> origins, IReadOnlyCollection<StationSerialNumber> handling, Func<StationSerialNumber, int?> distance)
    {
        ArgumentNullException.ThrowIfNull(load);
        ArgumentNullException.ThrowIfNull(origins);
        ArgumentNullException.ThrowIfNull(handling);
        ArgumentNullException.ThrowIfNull(distance);

        var candidates = handling
            .Distinct()
            .Select(station => (Station: station, Distance: distance(station)))
            .Where(c => c.Distance is not null)
            .Select(c => (c.Station, Distance: c.Distance!.Value))
            .ToArray();
        if (candidates.Length == 0)
        {
            return null;
        }

        var issued = origins
            .OfType<KnownOrigin>()
            .GroupBy(origin => origin.Station)
            .ToDictionary(group => group.Key, group => group.Count());
        var ranked = candidates
            .Select(c => (c.Station, c.Distance, Issued: issued.GetValueOrDefault(c.Station)))
            .OrderByDescending(c => c.Issued)
            .ThenBy(c => c.Distance)
            .ThenBy(c => c.Station.Value, StringComparer.Ordinal)
            .ToArray();
        var chosen = ranked[0];
        if (chosen.Issued > 0)
        {
            var tied = ranked.Count(c => c.Issued == chosen.Issued) > 1 ? $"同じ数のステーションのうち{load.From}から一番近い。" : string.Empty;
            return new StationChoice(
                chosen.Station,
                Invariant($"{chosen.Station} へ（{load.Held} {origins.Count}個のうち {chosen.Issued}個を出したステーションで、候補のうち出した数がいちばん多い。{tied}{chosen.Distance}mm）"));
        }

        var why = issued.Count == 0
            ? "出したステーションはわからない"
            : Invariant($"出したステーション {string.Join("、", issued.Keys.Select(s => s.Value).Order(StringComparer.Ordinal))} は、{load.Held}種類をすべて扱わないか、行けない");
        return new StationChoice(chosen.Station, Invariant($"{chosen.Station} へ（{load.Held}種類をすべて扱うステーションで一番近い。{chosen.Distance}mm。{why}）"));
    }

    /// <summary>
    /// プレートを頼むステーション（作れて、行けるステーションの中から）。近い順なら装置に一番近いところ、古いものからなら載せる品種の一番古いものがあるところ。同じなら ID の順。
    /// </summary>
    /// <param name="candidates">作れて行けるステーションと、装置までの経路の距離、載せる品種の一番古いものの入庫した順。</param>
    public static StationChoice? PlateStation(StationSelectionRule rule, IReadOnlyList<(StationSerialNumber Station, int Distance, long OldestArrival)> candidates)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        var ordered = rule switch
        {
            StationSelectionRule.Nearest => candidates.OrderBy(c => c.Distance),
            StationSelectionRule.Oldest => candidates.OrderBy(c => c.OldestArrival),
            _ => throw new ArgumentOutOfRangeException(nameof(rule), rule, "知らない選び方です。"),
        };
        var chosen = ordered.ThenBy(c => c.Station.Value, StringComparer.Ordinal).FirstOrDefault();
        if (chosen.Station is null)
        {
            return null;
        }

        var how = rule == StationSelectionRule.Nearest ? "選び方は近い順" : "選び方は古いものから。載せる品種の一番古いものがある";
        return new StationChoice(
            chosen.Station,
            Invariant($"{chosen.Station} に頼む（{how}。装置まで {chosen.Distance}mm。作れるステーションは {candidates.Count}か所）"));
    }
}
