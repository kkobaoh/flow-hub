using FlowHub.Consumables.Contracts;
using FlowHub.Equipment.Contracts;

namespace FlowHub.Simulator;

/// <summary>ステーションが選んだ消耗品。</summary>
/// <param name="Consumables">選んだ消耗品（指名したものが先、残りは入庫した順）。</param>
/// <param name="Complete">頼まれた数がそろったか（在庫が足りなければ、そろわない）。</param>
internal sealed record StationPicked(IReadOnlyList<ConsumableId> Consumables, bool Complete);

/// <summary>
/// 仮のステーションが、出す（プレートに載せる）消耗品を選ぶ決まり：指名したものを先に、残りはそのステーションの在庫の入庫した順（先入れ先出し）。
/// </summary>
internal static class StationPicking
{
    /// <param name="wanted">品種ごとの数（指名したものは、その品種の数に入っている）。</param>
    /// <param name="excluded">選ばない消耗品。</param>
    public static StationPicked Pick(
        IStationStockTarget target,
        StationSerialNumber station,
        IEnumerable<(VarietyId Variety, int Count)> wanted,
        IReadOnlyList<ConsumableId> designated,
        IReadOnlyList<ConsumableId> excluded)
    {
        var picked = new List<ConsumableId>(designated);
        var complete = true;
        foreach (var (variety, count) in wanted)
        {
            var remaining = Math.Max(0, count - designated.Count(id => target.TryGetVariety(id, out var known) && known == variety));
            var more = target.GetStationStock(variety)
                .Where(s => s.Station == station && !picked.Contains(s.Consumable) && !excluded.Contains(s.Consumable))
                .Select(s => s.Consumable)
                .Take(remaining)
                .ToArray();
            complete &= more.Length == remaining;
            picked.AddRange(more);
        }

        return new StationPicked(picked, complete);
    }
}
