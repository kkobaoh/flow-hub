using FlowHub.Api.Composition;

namespace FlowHub.LayoutSimulator;

/// <summary>
/// 早送りの時刻の進め方。仮の時刻を進めたら、必ず次の順に落ち着かせてから戻る：
/// (1) 期限の来たタイマーを呼ぶ（<see cref="VirtualClock.AdvanceTo"/>）、
/// (2) 仮の相手（装置、ステーション、上位システム）の、待ち時間が明けた知らせを終える（知らせは別のスレッドで続くので、待たないと、次の時刻に食い込む）、
/// (3) AGV の動きを、その時刻まで進める。
/// </summary>
/// <remarks>流す側は、時計を直に進めず、ここを通す（どれかを忘れると、同じシナリオが同じ結果にならない）。</remarks>
internal sealed class SimulatedTime(FlowHubSystem system, VirtualClock clock, IReadOnlyList<AgvBridge> agvs)
{
    public DateTimeOffset Now => clock.GetUtcNow();

    /// <summary>次に何かが起きる時刻（AGV が動作を終える、タイマーの期限、<paramref name="others"/>）まで飛ばす。<paramref name="end"/> より先へは進まない（何もなければ、そこまで）。</summary>
    /// <param name="others">ほかに見る時刻（ないものは null）。</param>
    public Task AdvanceToNextAsync(DateTimeOffset end, IEnumerable<DateTimeOffset?> others, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(others);
        var next = agvs.Select(a => a.NextDue).Append(clock.NextDue).Concat(others).Min() ?? end;
        return AdvanceToAsync(next < end ? next : end, cancellationToken);
    }

    /// <summary>決めた時刻まで飛ばす（もう過ぎていれば、時刻は進めず、落ち着かせるだけ）。</summary>
    public async Task AdvanceToAsync(DateTimeOffset target, CancellationToken cancellationToken)
    {
        clock.AdvanceTo(target > Now ? target : Now);
        await system.WhenSimulatorIdleAsync().ConfigureAwait(false);
        foreach (var agv in agvs)
        {
            await agv.AdvanceAsync(Now, cancellationToken).ConfigureAwait(false);
        }
    }
}
