using FlowHub.Traffic.Contracts;

namespace FlowHub.Dispatching.Domain;

/// <summary>場所（充電ポート、止める先）を取り合う AGV の順。</summary>
internal static class LowestBatteryFirst
{
    /// <summary>充電残量が少ない AGV（わからなければ最後）から、同じなら移動コストが小さい AGV から、同じなら ID の順。</summary>
    /// <param name="costOf">その AGV の、取り合う場所までの移動コスト（行けなければ最大）。</param>
    public static IReadOnlyList<AgvSerialNumber> Order(IEnumerable<AgvDispatch> agvs, Func<AgvSerialNumber, TimeSpan> costOf) =>
        [.. agvs
            .OrderBy(agv => agv.Charging.BatteryPercent is null)
            .ThenBy(agv => agv.Charging.BatteryPercent)
            .ThenBy(agv => costOf(agv.Id))
            .ThenBy(agv => agv.Id.Value, StringComparer.Ordinal)
            .Select(agv => agv.Id)];
}
