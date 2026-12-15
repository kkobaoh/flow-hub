using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Consumables.Contracts;

namespace FlowHub.Consumables.Application;

/// <summary>
/// 補充の待ちの見張り。品種ごとに、まだ入庫されていない数が 0 から増えたとき（待ちはじめ）にタイマーをかけ、
/// 決めた時間がたってもまだ入庫されていない数が残っていれば、1回だけ知らせる（<see cref="ReplenishmentOverdue"/>。docs/domain/consumables.md「届けるときの選び方」）。
/// まだ入庫されていない数が 0 になったら（全部入庫した、0 に戻した、品種を消した）、待ちを終える。
/// </summary>
/// <remarks>
/// 待ちの覚えはメモリーにだけ持つ。起動したときに戻した、まだ入庫されていない数は、起動した時刻から待ちはじめる（<see cref="Restored"/>）。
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
        foreach (var (variety, count) in changed)
        {
            if (count > 0)
            {
                if (!_waiting.ContainsKey(variety))
                {
                    Start(variety);
                }
            }
            else if (_waiting.Remove(variety, out var ended))
            {
                ended.Timer?.Dispose();
            }
        }
    }

    /// <summary>
    /// 起動したときに DB から戻した、まだ入庫されていない数（ロックの中で呼ぶ）。数が残っている品種は、起動した時刻から待ちはじめる
    /// （待ちはじめた時刻は DB に残していないので、起動した時刻から数え直す。docs/domain/system.md「外部とのやり取りと、再起動の決まり」。2026-12-11 に決定）。
    /// </summary>
    public void Restored(IReadOnlyList<OutstandingReplenishment> restored) => Changed(restored);

    private void Start(VarietyId variety)
    {
        var number = ++_number;
        var timer = state.Timers.Start($"補充の待ちの確かめ（replenishment:{variety}）", After, () => OnOverdueAsync(variety, number));
        _waiting[variety] = new Waiting(number, state.Time.GetUtcNow(), timer);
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
            return outstanding > 0 ? new ReplenishmentOverdue(EventMetadata.Start($"replenishment:{variety}", state.Time), variety, outstanding, waiting.Since) : null;
        }, CancellationToken.None).ConfigureAwait(false);

        if (overdue is null)
        {
            return false;
        }

        await outbound.PublishAsync(overdue, CancellationToken.None).ConfigureAwait(false);
        return true;
    }
}
