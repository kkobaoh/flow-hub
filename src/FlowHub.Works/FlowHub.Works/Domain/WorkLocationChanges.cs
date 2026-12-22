using FlowHub.Works.Contracts;

namespace FlowHub.Works.Domain;

/// <summary>所在の変わったワーク（今の記録と、前の所在）。</summary>
internal sealed record WorkLocationChange(WorkRecord Work, WorkLocation Before);

/// <summary>ワークの記録を変える前と後を比べて、所在の変わったワークを拾う（副作用のない計算）。</summary>
internal static class WorkLocationChanges
{
    /// <summary>
    /// 前と今の両方にあるワーク（変わらない内部の番号で見分ける）のうち、所在の変わったもの。内部の番号の順。
    /// 新しく加えたワークと、外したワークは拾わない。
    /// </summary>
    public static IReadOnlyList<WorkLocationChange> Between(WorkLedgerSnapshot before, WorkLedgerSnapshot after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        var previous = before.Works.ToDictionary(w => w.Number);
        return [.. after.Works
            .Where(w => previous.TryGetValue(w.Number, out var was) && was.Location != w.Location)
            .OrderBy(w => w.Number.Value)
            .Select(w => new WorkLocationChange(w, previous[w.Number].Location))];
    }
}
