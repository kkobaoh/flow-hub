using FlowHub.HostLink.Contracts;

namespace FlowHub.HostLink.Application;

/// <summary>前の起動のモードの印と、上位との連携が持つ知らせの覚えを残す先。</summary>
internal interface IWorkModeMemoryRepository
{
    /// <summary>前の起動のモードの印。残していないか、読めない形なら false。</summary>
    Task<(bool Found, WorkModeMark Mark)> LoadMarkAsync(CancellationToken cancellationToken);

    /// <summary>
    /// 知らせの覚え（知らせを受けた装置とローダー、加工が終わったワーク）と、まだ当てていない入庫の前の指定を捨てる。当てた指定は、受けた頼みの記録として残す。
    /// </summary>
    /// <returns>捨てた知らせの覚えの数と、捨てた指定の数。</returns>
    Task<(int Signals, int Designations)> ForgetAsync(CancellationToken cancellationToken);

    Task SaveMarkAsync(WorkModeMark mark, CancellationToken cancellationToken);
}

/// <summary>
/// 起動のときに、前の起動のモードと比べ、変えていたら前のモードの知らせの覚えを捨てる（docs/domain/host-link.md「モードを変えたとき」）。
/// </summary>
internal static class WorkModeSettlement
{
    /// <param name="current">今の起動のモードの印。</param>
    /// <param name="forgetOtherSignals">ほかのコンテキストが持つ知らせの覚え（ワークの管理の「受け入れできる」）を捨て、捨てた数を返す。</param>
    /// <remarks>
    /// 捨ててから印を書き換える（途中で落ちても、次の起動で捨て直す。捨てるのは何度やっても同じ）。
    /// </remarks>
    public static async Task<WorkModeChange> SettleAsync(
        IWorkModeMemoryRepository repository, WorkModeMark current, Func<CancellationToken, Task<int>> forgetOtherSignals, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(forgetOtherSignals);

        var (found, previous) = await repository.LoadMarkAsync(cancellationToken).ConfigureAwait(false);
        if (found && previous == current)
        {
            return new WorkModeChange.Same();
        }

        var (signals, designations) = await repository.ForgetAsync(cancellationToken).ConfigureAwait(false);
        var otherSignals = await forgetOtherSignals(cancellationToken).ConfigureAwait(false);
        await repository.SaveMarkAsync(current, cancellationToken).ConfigureAwait(false);
        return found
            ? new WorkModeChange.Changed(previous, signals + otherSignals, designations)
            : new WorkModeChange.Unrecorded(signals + otherSignals, designations);
    }
}
