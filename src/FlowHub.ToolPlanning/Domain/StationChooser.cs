using FlowHub.Consumables.Contracts;

namespace FlowHub.ToolPlanning.Domain;

/// <summary>
/// 届ける元と返す先のステーションを選ぶ（docs/domain.md「ステーション」）。行けないステーション（距離が null）は選ばない。
/// 同じなら、ステーションの ID の順。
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
    public static IReadOnlyList<StationId> SupplyOrder(
        StationSelectionRule rule,
        int needed,
        IReadOnlyDictionary<StationId, int> available,
        IReadOnlyDictionary<StationId, int> oldest,
        Func<StationId, int?> distanceToDevice)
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

    /// <summary>
    /// 回収したものを返すステーション。出したステーションがわかり、その種類を扱い、行けるならそこ。
    /// そうでなければ、その種類を扱うステーションのうち一番近いところ。どこへも行けなければ、返さない（null）。
    /// </summary>
    /// <param name="handling">その消耗品の種類を扱うステーション。</param>
    /// <param name="distanceFromHere">今いるところ（装置や、積んだまま止まっている AGV）からステーションまでの経路の距離（行けなければ null）。</param>
    public static StationId? ReturnTo(ConsumableOrigin origin, IReadOnlyCollection<StationId> handling, Func<StationId, int?> distanceFromHere)
    {
        ArgumentNullException.ThrowIfNull(origin);
        ArgumentNullException.ThrowIfNull(handling);
        ArgumentNullException.ThrowIfNull(distanceFromHere);

        if (origin is KnownOrigin known && handling.Contains(known.Station) && distanceFromHere(known.Station) is not null)
        {
            return known.Station;
        }

        return handling
            .Where(station => distanceFromHere(station) is not null)
            .OrderBy(station => distanceFromHere(station))
            .ThenBy(station => station.Value, StringComparer.Ordinal)
            .FirstOrDefault();
    }

    /// <summary>
    /// プレートを頼むステーション（作れて、行けるステーションの中から）。近い順なら装置に一番近いところ、古いものからなら載せる品種の一番古いものがあるところ。同じなら ID の順。
    /// </summary>
    /// <param name="candidates">作れて行けるステーションと、装置までの経路の距離、載せる品種の一番古いものの入庫した順。</param>
    public static StationId? PlateStation(StationSelectionRule rule, IReadOnlyList<(StationId Station, int Distance, long OldestArrival)> candidates)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        var ordered = rule switch
        {
            StationSelectionRule.Nearest => candidates.OrderBy(c => c.Distance),
            StationSelectionRule.Oldest => candidates.OrderBy(c => c.OldestArrival),
            _ => throw new ArgumentOutOfRangeException(nameof(rule), rule, "知らない選び方です。"),
        };
        return ordered.ThenBy(c => c.Station.Value, StringComparer.Ordinal).Select(c => c.Station).FirstOrDefault();
    }
}
