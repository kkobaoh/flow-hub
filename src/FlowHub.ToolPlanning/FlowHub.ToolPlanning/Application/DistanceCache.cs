using FlowHub.Dispatching.Contracts;
using FlowHub.Map.Contracts;

namespace FlowHub.ToolPlanning.Application;

/// <summary>1回の判断のあいだ、同じ組の経路の距離を何度も配車に聞かない。まとめて聞けるものは、先に1回で聞く（R17。もと #94）。</summary>
internal sealed class DistanceCache(IDispatchingService dispatching)
{
    private readonly Dictionary<(DistanceStart From, PanelId To), int?> _known = [];

    /// <summary>まだ聞いていない組を、まとめて1回で配車に聞いて覚える。</summary>
    public async Task PrefetchAsync(IEnumerable<DistanceRequest> queries, CancellationToken cancellationToken)
    {
        var missing = queries.DistinctBy(q => (q.From, q.To)).Where(q => !_known.ContainsKey((q.From, q.To))).ToArray();
        if (missing.Length == 0)
        {
            return;
        }

        var answers = await dispatching.EstimateDistancesAsync(missing, cancellationToken).ConfigureAwait(false);
        if (answers.Count != missing.Length)
        {
            throw new InvalidOperationException($"距離を {missing.Length}件頼んだのに、{answers.Count}件の答えが返りました。");
        }

        foreach (var (query, answer) in missing.Zip(answers))
        {
            _known[(query.From, query.To)] = MillimetersOf(answer);
        }
    }

    /// <summary>1つの始まりから、いくつものパネルへの距離を、まとめて聞いて覚える。</summary>
    public Task PrefetchAsync(DistanceStart from, IEnumerable<PanelId> destinations, CancellationToken cancellationToken) =>
        PrefetchAsync(destinations.Select(to => new DistanceRequest(from, to)), cancellationToken);

    private static int? MillimetersOf(TravelDistance distance) => distance switch
    {
        ReachableDistance reachable => reachable.Millimeters,
        UnreachableDistance => null,
        var other => throw new InvalidOperationException($"知らない距離の見積もりです（{other}）。"),
    };

    /// <summary>聞いてある組の、経路の距離（mm）。行けなければ null。先に <see cref="PrefetchAsync(IEnumerable{DistanceRequest}, CancellationToken)"/> で聞いておく。</summary>
    /// <exception cref="InvalidOperationException">まだ聞いていない組のとき（呼ぶ側の誤り）。</exception>
    public int? Of(DistanceRequest request) =>
        _known.TryGetValue((request.From, request.To), out var distance)
            ? distance
            : throw new InvalidOperationException($"まだ聞いていない距離です（{request.From} から {request.To}）。");

    /// <inheritdoc cref="Of(DistanceRequest)"/>
    public int? Of(DistanceStart from, PanelId to) => Of(new DistanceRequest(from, to));
}
