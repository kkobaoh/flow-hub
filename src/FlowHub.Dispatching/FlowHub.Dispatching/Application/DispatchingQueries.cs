using FlowHub.Map;
using FlowHub.Map.Contracts;
using FlowHub.Routing.Contracts;
using FlowHub.Traffic.Contracts;

namespace FlowHub.Dispatching.Application;

/// <summary>配車の協力者で共通に使う、マップと移動コストの読み方。</summary>
internal static class DispatchingQueries
{
    /// <summary>公開中のマップ。</summary>
    /// <exception cref="InvalidOperationException">マップがまだ公開されていないとき。</exception>
    public static MapSnapshot CurrentMap(IMapStore mapStore)
    {
        ArgumentNullException.ThrowIfNull(mapStore);
        return mapStore.Current is PublishedMap { Snapshot: var map } ? map : throw new InvalidOperationException("マップがまだ公開されていません。");
    }

    /// <summary>配車の判断に渡す移動コスト（行けなければ、ない）。</summary>
    public static TimeSpan? CostOf(MoveEstimate estimate) => estimate switch
    {
        ReachableEstimate reachable => reachable.Duration,
        UnreachableEstimate => null,
        _ => throw new ArgumentOutOfRangeException(nameof(estimate), estimate, "知らない移動コストの見積もりです。"),
    };
}
