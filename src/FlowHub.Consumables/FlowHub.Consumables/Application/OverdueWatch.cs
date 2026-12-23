namespace FlowHub.Consumables.Application;

/// <summary>
/// 外へ頼んだものの待ちの見張り（docs/domain/system.md「期限の共通の決まり」）。待ちごとに、頼んだ時刻からタイマーをかけ、
/// 決めた時間がたっても（ちょうどで過ぎた扱い）待ちが続いていれば、1回だけ知らせる。
/// </summary>
/// <remarks>
/// 待ちの覚えは、消耗品の管理のロックの中でだけ触る（<see cref="Start"/> と <see cref="End"/> はロックを外す前の後始末から、タイマーの処理はロックを取ってから）。
/// 頼んだ時刻は DB に残すので、起動したときも同じ <see cref="Start"/> で戻す（もう過ぎていれば、すぐ知らせる）。
/// </remarks>
/// <param name="timerName">タイマーの名前（失敗したときのログに出す）。</param>
/// <param name="notice">知らせを出す処理を、今の様子から作る（ロックの中で呼ぶ）。もう知らせることがなければ null。</param>
internal sealed class OverdueWatch<TKey>(ConsumablesState state, Func<TKey, string> timerName, Func<TKey, DateTimeOffset, Func<Task>?> notice)
    where TKey : notnull
{
    private readonly Dictionary<TKey, Waiting> _waiting = [];
    private long _number;

    /// <param name="Number">数え直す前の古いタイマーを見分ける番号。</param>
    /// <param name="Timer">知らせたら null。</param>
    private sealed record Waiting(long Number, DateTimeOffset Since, ITimer? Timer);

    /// <summary>頼んでから知らせるまでの時間。</summary>
    public TimeSpan After { get; set; } = TimeSpan.FromMinutes(60);

    /// <summary>待っているもの。</summary>
    public IReadOnlyCollection<TKey> Keys => _waiting.Keys;

    /// <summary>待ちはじめた。もう同じ時刻から待っていれば、何もしない。違う時刻なら、数え直す。</summary>
    public void Start(TKey key, DateTimeOffset since)
    {
        if (_waiting.TryGetValue(key, out var current))
        {
            if (current.Since == since)
            {
                return;
            }

            End(key);
        }

        var number = ++_number;
        var due = since + After - state.Time.GetUtcNow();
        _waiting[key] = new Waiting(number, since, state.Timers.Start(timerName(key), due, () => OnOverdueAsync(key, number)));
    }

    public bool IsWaiting(TKey key) => _waiting.ContainsKey(key);

    /// <summary>待ちを終えた（来た、取り消した、など）。</summary>
    public void End(TKey key)
    {
        if (_waiting.Remove(key, out var ended))
        {
            ended.Timer?.Dispose();
        }
    }

    /// <returns>知らせたか（後始末が要るか）。</returns>
    private async Task<bool> OnOverdueAsync(TKey key, long number)
    {
        var publish = await state.LockedAsync(() =>
        {
            if (!_waiting.TryGetValue(key, out var waiting) || waiting.Number != number || waiting.Timer is null)
            {
                return null; // もう待ちを終えたか、数え直した
            }

            waiting.Timer.Dispose();
            _waiting[key] = waiting with { Timer = null }; // 知らせた。待ちを終えるまで、もう知らせない
            return notice(key, waiting.Since);
        }, CancellationToken.None).ConfigureAwait(false);

        if (publish is null)
        {
            return false;
        }

        await publish().ConfigureAwait(false);
        return true;
    }
}
