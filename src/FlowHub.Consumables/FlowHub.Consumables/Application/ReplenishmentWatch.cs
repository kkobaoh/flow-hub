using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Consumables.Contracts;

namespace FlowHub.Consumables.Application;

/// <summary>
/// 補充の待ちの見張り。品種ごとに、まだ入庫されていない数が 0 から増えたとき（待ちはじめ）にタイマーをかけ、
/// 決めた時間がたってもまだ入庫されていない数が残っていれば、1回だけ知らせる（<see cref="ReplenishmentOverdue"/>。docs/domain/consumables.md「届けるときの選び方」）。
/// まだ入庫されていない数が 0 になったら（全部入庫した、0 に戻した、品種を消した）、待ちを終える。
/// </summary>
/// <remarks>
/// 待ちはじめた時刻は DB に残す（保存する側が、0 から増えたときに残す）。起動したときに戻した、まだ入庫されていない数は、その時刻から数える（<see cref="Restored"/>）。
/// 待ちの覚えは、消耗品の管理のロックの中でだけ触る（<see cref="Changed"/> はロックを外す前の後始末から、タイマーの処理はロックを取ってから）。
/// </remarks>
internal sealed class ReplenishmentWatch(ConsumablesState state, ConsumablesOutbound outbound)
{
    /// <summary>品種ごとの待ち。番号で、数え直す前の古いタイマーを見分ける。知らせたら、タイマーは null。</summary>
    private readonly Dictionary<VarietyId, Waiting> _waiting = [];
    private long _number;

    private sealed record Waiting(long Number, DateTimeOffset Since, ITimer? Timer);

    /// <summary>補充を頼んでから、入庫されないと知らせるまでの時間（既定60分）。</summary>
    public TimeSpan After { get; set; } = TimeSpan.FromMinutes(60);

    /// <summary>
    /// まだ入庫されていない数が変わった品種（ロックの中で、保存したあとに呼ぶ）。0 から増えたら待ちはじめ、0 になったら待ちを終える。
    /// </summary>
    public void Changed(IReadOnlyList<OutstandingReplenishment> changed)
    {
        foreach (var (variety, count, since) in changed)
        {
            if (count > 0)
            {
                if (!_waiting.ContainsKey(variety))
                {
                    Start(variety, since);
                }
            }
            else if (_waiting.Remove(variety, out var ended))
            {
                ended.Timer?.Dispose();
            }
        }
    }

    /// <summary>
    /// 起動したときに DB から戻した、まだ入庫されていない数（ロックの中で呼ぶ）。数が残っている品種は、DB に残した待ちはじめの時刻（頼んだ時刻）から数える
    /// （期限をもう過ぎていれば、すぐ知らせる。docs/domain/system.md「期限の共通の決まり」。2026-12-16 に決定）。
    /// </summary>
    public void Restored(IReadOnlyList<OutstandingReplenishment> restored) => Changed(restored);

    private void Start(VarietyId variety, DateTimeOffset since)
    {
        var number = ++_number;
        var due = since + After - state.Time.GetUtcNow(); // 待ちはじめから数える（ちょうどで過ぎた扱い。過ぎていれば、すぐ）
        var timer = state.Timers.Start($"補充の待ちの確かめ（replenishment:{variety}）", due, () => OnOverdueAsync(variety, number));
        _waiting[variety] = new Waiting(number, since, timer);
    }

    /// <summary>待ちはじめから決めた時間がたった。まだ同じ待ちで、まだ入庫されていない数が残っていれば、1回だけ知らせる。</summary>
    /// <returns>知らせたか（後始末が要るか）。</returns>
    private async Task<bool> OnOverdueAsync(VarietyId variety, long number)
    {
        var overdue = await state.LockedAsync(() =>
        {
            if (!_waiting.TryGetValue(variety, out var waiting) || waiting.Number != number || waiting.Timer is null)
            {
                return null; // もう待ちを終えたか、数え直した
            }

            waiting.Timer.Dispose();
            _waiting[variety] = waiting with { Timer = null }; // 知らせた。待ちを終えるまで、もう知らせない
            var outstanding = state.Replenishment.Outstanding(variety);
            return outstanding > 0 ? new ReplenishmentOverdue(EventMetadata.CreateRoot(CorrelationIds.Of("replenishment", variety), state.Time), variety, outstanding, waiting.Since) : null;
        }, CancellationToken.None).ConfigureAwait(false);

        if (overdue is null)
        {
            return false;
        }

        await outbound.PublishAsync(overdue, CancellationToken.None).ConfigureAwait(false);
        return true;
    }
}
