using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Consumables.Contracts;

namespace FlowHub.Consumables.Application;

/// <summary>
/// 補充の待ちの見張り。品種ごとに、まだ入庫されていない数が 0 から増えたときを待ちはじめとし、
/// 決めた時間がたってもまだ入庫されていない数が残っていれば、1回だけ知らせる（<see cref="ReplenishmentOverdue"/>。docs/domain/consumables.md「届けるときの選び方」）。
/// まだ入庫されていない数が 0 になったら（全部入庫した、0 に戻した、品種を消した）、待ちを終える。
/// </summary>
/// <remarks>待ちはじめた時刻は DB に残す（保存する側が、0 から増えたときに残す）。起動したときに戻した数は、その時刻から数える（<see cref="Restored"/>）。</remarks>
internal sealed class ReplenishmentWatch
{
    private readonly OverdueWatch<VarietyId> _watch;

    public ReplenishmentWatch(ConsumablesState state, ConsumablesOutbound outbound) =>
        _watch = new OverdueWatch<VarietyId>(
            state,
            variety => $"補充の待ちの確かめ（replenishment:{variety}）",
            (variety, since) => state.Replenishment.Outstanding(variety) is > 0 and var outstanding
                ? () => outbound.PublishAsync(new ReplenishmentOverdue(EventMetadata.CreateRoot(CorrelationIds.Of("replenishment", variety), state.Time), variety, outstanding, since), CancellationToken.None)
                : null);

    /// <summary>補充を頼んでから、入庫されないと知らせるまでの時間（既定60分）。</summary>
    public TimeSpan After
    {
        get => _watch.After;
        set => _watch.After = value;
    }

    /// <summary>
    /// まだ入庫されていない数が変わった品種（ロックの中で、保存したあとに呼ぶ）。0 から増えたら待ちはじめ、0 になったら待ちを終える。
    /// </summary>
    public void Changed(IReadOnlyList<OutstandingReplenishment> changed)
    {
        foreach (var (variety, count, since) in changed)
        {
            if (count <= 0)
            {
                _watch.End(variety);
            }
            else if (!_watch.IsWaiting(variety))
            {
                _watch.Start(variety, since); // 待っているあいだに増えても、数え直さない
            }
        }
    }

    /// <summary>起動したときに DB から戻した、まだ入庫されていない数（ロックの中で呼ぶ）。DB に残した待ちはじめの時刻から数える。</summary>
    public void Restored(IReadOnlyList<OutstandingReplenishment> restored) => Changed(restored);
}
