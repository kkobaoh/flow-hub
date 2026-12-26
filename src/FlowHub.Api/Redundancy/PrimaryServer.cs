namespace FlowHub.Api.Redundancy;

/// <summary>主の確かめの時間（推奨で決定（2026-12-26。覆せます））。</summary>
/// <param name="BeatEvery">主が、動いている印を進める間隔。控えが、印を見る間隔も同じ。</param>
/// <param name="ConfirmWithin">主が、これより長く印を進められなければ、確かめられるまで何も受け付けない。</param>
/// <param name="TakeAfter">控えが、印がこれより長く進まなければ、主になる。<paramref name="ConfirmWithin"/> より長くする（前の主が受け付けをやめてから替わるため）。</param>
internal sealed record PrimaryTimings(TimeSpan BeatEvery, TimeSpan ConfirmWithin, TimeSpan TakeAfter)
{
    public static PrimaryTimings Default { get; } = new(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10));
}

/// <summary>
/// このサーバーが主であること。主になるまで待ち、主であるあいだは、動いている印を進め続ける。
/// ほかのサーバーが主になったと知ったら <see cref="Lost"/> を出し、二度と主に戻らない（起動し直す）。
/// </summary>
internal sealed partial class PrimaryServer : IAsyncDisposable
{
    private readonly IPrimaryServerStore _store;
    private readonly PrimaryTimings _timings;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly CancellationTokenSource _lost = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _beating;
    private long _confirmedAt;
    private int _disposed;

    private PrimaryServer(IPrimaryServerStore store, long generation, string previous, long takenAt, PrimaryTimings timings, TimeProvider time, ILogger logger)
    {
        (_store, Generation, PreviousHolder, _confirmedAt, _timings, _time, _logger) = (store, generation, previous, takenAt, timings, time, logger);
        _beating = BeatAsync();
    }

    /// <summary>自分の世代。</summary>
    public long Generation { get; }

    /// <summary>主をやめずに止まった、前の主。前の主がきちんと終わっていたか、いなければ空。</summary>
    public string PreviousHolder { get; }

    /// <summary>ほかのサーバーが主になったと知ったら、取り消される。</summary>
    public CancellationToken Lost => _lost.Token;

    /// <summary>主であることを、決めた時間のうちに確かめてあるか。確かめられていないあいだは、何も受け付けない。</summary>
    public bool IsConfirmed => !_lost.IsCancellationRequested && _time.GetElapsedTime(Volatile.Read(ref _confirmedAt)) <= _timings.ConfirmWithin;

    /// <summary>
    /// 主になるまで待つ。前の主がきちんと終わっていれば、すぐに主になる。そうでなければ、印が進まなくなって決めた時間がたつのを待つ。
    /// </summary>
    /// <param name="holder">このサーバーの名前。</param>
    /// <param name="onStandby">控えとして待ち始めるときに、1回だけ呼ぶ。</param>
    public static async Task<PrimaryServer> AcquireAsync(
        IPrimaryServerStore store, string holder, Func<Task> onStandby, PrimaryTimings timings, TimeProvider time, ILogger logger, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentException.ThrowIfNullOrWhiteSpace(holder);
        ArgumentNullException.ThrowIfNull(onStandby);
        ArgumentNullException.ThrowIfNull(timings);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);

        // はじめの1回が読めなければ、起動の失敗にする（DB がまだ動いていない、など。サービスが起動し直す）
        var seen = await store.ReadAsync(cancellationToken).ConfigureAwait(false);
        var seenAt = time.GetTimestamp();
        var standby = false;
        var failing = false; // 同じ失敗を1秒ごとに残さず、はじめと、戻ったときだけ残す
        while (true)
        {
            if (seen.Released || time.GetElapsedTime(seenAt) >= timings.TakeAfter)
            {
                var takenAt = time.GetTimestamp();
                if (await store.TryTakeAsync(seen, holder, cancellationToken).ConfigureAwait(false))
                {
                    var previous = seen.Released ? string.Empty : seen.Holder;
                    LogTaken(logger, seen.Generation + 1, previous.Length > 0 ? previous : "（なし）");
                    var primary = new PrimaryServer(store, seen.Generation + 1, previous, takenAt, timings, time, logger);
                    try
                    {
                        await store.CutOffOthersAsync(cancellationToken).ConfigureAwait(false);
                        return primary;
                    }
                    catch
                    {
                        await primary.StopBeatingAsync().ConfigureAwait(false);
                        throw;
                    }
                }
            }
            else if (!standby)
            {
                standby = true;
                LogStandby(logger, seen.Holder, seen.Generation);
                await onStandby().ConfigureAwait(false);
            }

            await Task.Delay(timings.BeatEvery, time, cancellationToken).ConfigureAwait(false);
            try
            {
                var now = await store.ReadAsync(cancellationToken).ConfigureAwait(false);
                if (failing)
                {
                    failing = false;
                    LogReadAgain(logger);
                }

                if (now != seen)
                {
                    (seen, seenAt) = (now, time.GetTimestamp());
                }
            }
            catch (Exception failure) when (IsDatabaseFailure(failure, cancellationToken))
            {
                // 読めないあいだは、主が動いているかわからないので、読めてから数え直す
                if (!failing)
                {
                    failing = true;
                    LogReadFailed(logger, failure);
                }

                seenAt = time.GetTimestamp();
            }
        }
    }

    /// <summary>主をやめる（控えが、待たずに主になれるように）。主の処理をすべて終えてから呼ぶ。</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await StopBeatingAsync().ConfigureAwait(false);
        if (!_lost.IsCancellationRequested)
        {
            try
            {
                await _store.ReleaseAsync(Generation, CancellationToken.None).ConfigureAwait(false);
                LogReleased(_logger, Generation);
            }
            catch (Exception failure) when (IsDatabaseFailure(failure, CancellationToken.None))
            {
                LogReleaseFailed(_logger, failure); // 控えは、印が進まなくなって決めた時間がたてば、主になる
            }
        }

        _lost.Dispose();
        _stop.Dispose();
    }

    private async Task StopBeatingAsync()
    {
        await _stop.CancelAsync().ConfigureAwait(false);
        await _beating.ConfigureAwait(false);
    }

    private async Task BeatAsync()
    {
        var failing = false;
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(_timings.BeatEvery, _time, _stop.Token).ConfigureAwait(false);
                var sentAt = _time.GetTimestamp(); // 控えが数え始めるより前の時刻から数える
                if (!await _store.BeatAsync(Generation, _stop.Token).ConfigureAwait(false))
                {
                    LogLost(_logger, Generation);
                    await _lost.CancelAsync().ConfigureAwait(false);
                    return;
                }

                Volatile.Write(ref _confirmedAt, sentAt);
                if (failing)
                {
                    failing = false;
                    LogBeatAgain(_logger, Generation);
                }
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested)
            {
                return;
            }
            catch (Exception failure) when (IsDatabaseFailure(failure, _stop.Token))
            {
                // 次の回に、また確かめる。決めた時間を過ぎたら IsConfirmed が false になる
                if (!failing)
                {
                    failing = true;
                    LogBeatFailed(_logger, failure);
                }
            }
        }
    }

    /// <summary>DB とのやり取りの失敗か（止めるように頼まれたときと、メモリー不足のほかは、どれもそう扱う）。</summary>
    private static bool IsDatabaseFailure(Exception failure, CancellationToken stopping) =>
        failure is not OutOfMemoryException && !(failure is OperationCanceledException && stopping.IsCancellationRequested);

    [LoggerMessage(Level = LogLevel.Information, Message = "主になりました（世代 {Generation}。主をやめずに止まった前の主：{Previous}）。")]
    private static partial void LogTaken(ILogger logger, long generation, string previous);

    [LoggerMessage(Level = LogLevel.Information, Message = "控えとして待ちます。主は {Holder}（世代 {Generation}）です。主が動いている印が進まなくなったら、替わって主になります。")]
    private static partial void LogStandby(ILogger logger, string holder, long generation);

    [LoggerMessage(Level = LogLevel.Warning, Message = "主が動いているかを、DB から読めません。読めるまで、控えのまま待ちます。")]
    private static partial void LogReadFailed(ILogger logger, Exception failure);

    [LoggerMessage(Level = LogLevel.Warning, Message = "主であることを、DB で確かめられません。続けば、確かめられるまで何も受け付けません。")]
    private static partial void LogBeatFailed(ILogger logger, Exception failure);

    [LoggerMessage(Level = LogLevel.Information, Message = "主が動いているかを、また DB から読めるようになりました。")]
    private static partial void LogReadAgain(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "主であることを、また DB で確かめられました（世代 {Generation}）。主を続けます。")]
    private static partial void LogBeatAgain(ILogger logger, long generation);

    [LoggerMessage(Level = LogLevel.Critical, Message = "ほかのサーバーが主になったので、止まります（自分の世代 {Generation}）。")]
    private static partial void LogLost(ILogger logger, long generation);

    [LoggerMessage(Level = LogLevel.Information, Message = "主をやめました（世代 {Generation}）。")]
    private static partial void LogReleased(ILogger logger, long generation);

    [LoggerMessage(Level = LogLevel.Warning, Message = "主をやめたことを、DB に残せませんでした。次に主になるサーバーは、少し待ってから主になります。")]
    private static partial void LogReleaseFailed(ILogger logger, Exception failure);
}
