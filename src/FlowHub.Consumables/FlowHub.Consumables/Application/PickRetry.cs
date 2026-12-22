using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Consumables.Contracts;
using FlowHub.Equipment.Contracts;

namespace FlowHub.Consumables.Application;

/// <summary>
/// ステーションが出す ID を返さなかった（この回は届けないとした）品種の、判断し直し。ステーションと品種ごとに、
/// 決めた時間（既定 1分）のあとに1回だけ判断し直す（<see cref="StockChanged"/> を公開し、搬送計画が判断をやり直す）。
/// それでもだめなら、ほかの変化を待つ（docs/domain/system.md「外部とのやり取りと、再起動の決まり」。2026-12-10 に決定）。
/// </summary>
/// <remarks>
/// <para>
/// 判断し直したあと、そのステーションと品種でうまくいくまでは、もう判断し直さない（画面の知らせ <see cref="ConsumablesState.PickNoticed"/> と同じ区切り）。
/// うまくいったら、また1回判断し直せるようにする。判断し直す前にうまくいったら、判断し直さない。
/// </para>
/// <para>覚えはメモリーにだけ持ち、消耗品の管理のロックの中でだけ触る（タイマーの処理は、ロックを取ってから）。</para>
/// </remarks>
internal sealed class PickRetry(ConsumablesState state, ConsumablesOutbound outbound)
{
    /// <summary>ステーションと品種ごとの判断し直し。番号で古いタイマーを見分ける。判断し直したら、タイマーは null（うまくいくまで、もう判断し直さない）。</summary>
    private readonly Dictionary<(StationSerialNumber Station, VarietyId Variety), Retry> _retries = [];
    private long _number;

    private sealed record Retry(long Number, ITimer? Timer);

    /// <summary>ステーションが出す ID を返さなかったときに、判断し直すまでの時間（既定 1分）。</summary>
    public TimeSpan After { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>この回は届けないとした品種（ロックの中で呼ぶ）。まだ判断し直していなければ、タイマーをかける。</summary>
    public void Refused(StationSerialNumber station, IEnumerable<VarietyId> varieties)
    {
        foreach (var variety in varieties)
        {
            var key = (station, variety);
            if (_retries.ContainsKey(key))
            {
                continue; // もう待っているか、判断し直した（うまくいくまで待つ）
            }

            var number = ++_number;
            var timer = state.Timers.Start($"出す ID の判断し直し（station:{station}、品種 {variety}）", After, () => OnElapsedAsync(key, number));
            _retries[key] = new Retry(number, timer);
        }
    }

    /// <summary>うまくいった品種（ロックの中で呼ぶ）。待っていれば止め、また判断し直せるようにする。</summary>
    public void Succeeded(StationSerialNumber station, VarietyId variety)
    {
        if (_retries.Remove((station, variety), out var retry))
        {
            retry.Timer?.Dispose();
        }
    }

    /// <summary>決めた時間がたった。まだ同じ待ちなら、1回だけ判断し直す（ロックを外してから公開する）。</summary>
    /// <returns>判断し直したか（後始末が要るか）。</returns>
    private async Task<bool> OnElapsedAsync((StationSerialNumber Station, VarietyId Variety) key, long number)
    {
        var due = await state.LockedAsync(() =>
        {
            if (!_retries.TryGetValue(key, out var retry) || retry.Number != number || retry.Timer is null)
            {
                return false; // うまくいったか、もう判断し直した
            }

            retry.Timer.Dispose();
            _retries[key] = retry with { Timer = null }; // うまくいくまで、もう判断し直さない
            return true;
        }, CancellationToken.None).ConfigureAwait(false);

        if (!due)
        {
            return false;
        }

        await outbound.PublishStockChangedAsync(CorrelationIds.Of("station", key.Station), CancellationToken.None).ConfigureAwait(false);
        return true;
    }
}
