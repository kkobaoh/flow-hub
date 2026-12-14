using FlowHub.BuildingBlocks.Contracts;
using FlowHub.HostLink.Contracts;
using FlowHub.HostLink.Domain;

namespace FlowHub.HostLink.Application;

/// <summary>報告の帳面を残す先。</summary>
internal interface IHostReportRepository
{
    /// <summary>残してある帳面（最後に付けた連番と、まだ届いていない報告）。</summary>
    Task<HostReportQueue> LoadAsync(CancellationToken cancellationToken);

    /// <summary>足した報告を残し、捨てた報告を消し、最後に付けた連番を残す（1つのまとまりで。途中で失敗したら、どれも残さない）。</summary>
    Task SaveAsync(long lastSequence, IReadOnlyList<HostReport> added, IReadOnlyList<long> dropped, CancellationToken cancellationToken);

    /// <summary>届いた報告を消す。</summary>
    Task DeleteAsync(long sequence, CancellationToken cancellationToken);
}

/// <summary>
/// 報告の帳面（docs/domain.md「上位への報告」）。報告に連番と時刻を付けて残し、上位へ、順番どおりに、届くまで送る。届いたら帳面から消す。
/// 並べ方と上限の判断は Domain（<see cref="HostReportQueue"/>）。
/// </summary>
/// <remarks>
/// 足すのは、ロックの中で決めて残してから、メモリーを入れ替える（残せなければ、メモリーも変えない）。
/// 送るのは、ロックの外で、裏で1本だけ動かす。届かなかったら、そこで止めて、決めた間隔のあとに同じ報告から送り直す（順番を追い越さない）。
/// 届いたのに帳面から消せなかった報告は、同じ連番で送り直す（上位は、連番で重なりを捨てられる）。
/// </remarks>
internal sealed class HostReportBook(IHostReportRepository repository, IHostReportSink sink, IEventPublisher publisher, TimeProvider timeProvider, HostReportSettings settings) : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>送っているか・送り直しを待っているかを守る（中で await しない）。</summary>
    private readonly Lock _delivery = new();

    private volatile HostReportQueue _queue = HostReportQueue.Empty;
    private bool _delivering;
    private ITimer? _retry;
    private bool _disposed;
    private Task _running = Task.CompletedTask;
    private volatile bool _connected = true;
    private Func<CancellationToken, Task> _afterBackgroundWork = _ => Task.CompletedTask;

    /// <summary>まだ上位へ届いていない報告（連番の順）。</summary>
    public IReadOnlyList<HostReport> Pending => _queue.Pending;

    /// <summary>上位へ報告を送れているか（最後に送ろうとしたとき。まだ送っていなければ、送れているものとする）。</summary>
    public bool Connected => _connected;

    /// <summary>裏で送り終えたあとの、組み立ての後始末（知らせたイベントを届ける）をつなぐ。</summary>
    public void AttachAfterBackgroundWork(Func<CancellationToken, Task> afterBackgroundWork)
    {
        ArgumentNullException.ThrowIfNull(afterBackgroundWork);
        _afterBackgroundWork = afterBackgroundWork;
    }

    /// <summary>残してある帳面を読み（起動のとき）、残っている報告を送りはじめる。</summary>
    public async Task LoadAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _queue = await repository.LoadAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        StartDelivery();
    }

    /// <summary>
    /// 報告を足す（渡した順に、続きの連番と今の時刻を付ける）。残してから、裏で送りはじめる（送り終えるのは待たない）。
    /// 上限を超えたら、古いものから捨てて、捨てたことを知らせる。
    /// </summary>
    public async Task AppendAsync(IReadOnlyList<HostReportContent> contents, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(contents);
        if (contents.Count == 0)
        {
            return;
        }

        HostReportAppend appended;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            appended = _queue.Append(contents, timeProvider.GetUtcNow(), settings.Capacity);
            await repository.SaveAsync(appended.Next.LastSequence, appended.Added, [.. appended.Dropped.Select(r => r.Sequence)], cancellationToken).ConfigureAwait(false);
            _queue = appended.Next;
        }
        finally
        {
            _gate.Release();
        }

        // 残してから知らせる
        if (appended.Dropped is [var oldest, ..] dropped)
        {
            await publisher.PublishAsync(
                new HostReportsDropped(EventMetadata.Start("host-reports", timeProvider), dropped.Count, oldest.Sequence, dropped[^1].Sequence),
                CancellationToken.None).ConfigureAwait(false);
        }

        StartDelivery();
    }

    /// <summary>裏で送っている報告を、送り終える（届くか、届かずに送り直しを待つ）まで待つ（テストと、時刻を手で進めるとき）。</summary>
    public Task WhenIdleAsync()
    {
        lock (_delivery)
        {
            return _running;
        }
    }

    public void Dispose()
    {
        lock (_delivery)
        {
            _disposed = true;
            _retry?.Dispose();
            _retry = null;
        }

        _gate.Dispose();
    }

    /// <summary>裏で送りはじめる。もう送っているか、送り直しを待っているなら、何もしない（順番どおりに、1本で送る）。</summary>
    private void StartDelivery()
    {
        lock (_delivery)
        {
            if (_delivering || _retry is not null || _disposed || _queue.Oldest is null)
            {
                return;
            }

            _delivering = true;
            _running = Task.Run(DeliverAsync);
        }
    }

    /// <summary>送り直す間隔が来た。</summary>
    private void OnRetryDue()
    {
        lock (_delivery)
        {
            _retry?.Dispose();
            _retry = null;
        }

        StartDelivery();
    }

    /// <summary>古い報告から順に送る。届かなかったら、そこで止めて、送り直しのタイマーを掛ける（例外は外へ出さない）。</summary>
    private async Task DeliverAsync()
    {
        while (true)
        {
            HostReport? report;
            lock (_delivery)
            {
                // 足した側は、帳面を入れ替えてから送りはじめを頼むので、ここで空なら、次に足したときに送りはじめる
                report = _disposed ? null : _queue.Oldest;
                if (report is null)
                {
                    _delivering = false;
                    break;
                }
            }

            var failure = await TrySendAsync(report).ConfigureAwait(false);
            if (failure is not null)
            {
                // 届かなかった：帳面はそのままにして止め、決めた間隔のあとに、同じ報告から送り直す
                await NoticeConnectionAsync(connected: false, failure).ConfigureAwait(false);
                lock (_delivery)
                {
                    _delivering = false;
                    if (!_disposed)
                    {
                        _retry = timeProvider.CreateTimer(_ => OnRetryDue(), null, settings.RetryInterval, Timeout.InfiniteTimeSpan);
                    }
                }

                break;
            }

            await NoticeConnectionAsync(connected: true, string.Empty).ConfigureAwait(false);
        }

        await _afterBackgroundWork(CancellationToken.None).ConfigureAwait(false);
    }

    /// <summary>
    /// 1件送り、届いたら帳面から消す（ロックの外で送る。返事は、決めた時間だけ待つ）。届いて消せたら null、だめならそのわけ
    /// （届かなかった、返事がなかった、届いたが帳面から消せなかった。どれも、帳面に残したまま送り直す）。
    /// </summary>
    private async Task<string?> TrySendAsync(HostReport report)
    {
        try
        {
            using (var timeout = new CancellationTokenSource(settings.SendTimeout, timeProvider))
            {
                await sink.SendAsync(report, timeout.Token).ConfigureAwait(false);
            }

            await _gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
            try
            {
                await repository.DeleteAsync(report.Sequence, CancellationToken.None).ConfigureAwait(false);
                _queue = _queue.Without(report.Sequence);
            }
            finally
            {
                _gate.Release();
            }

            return null;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return exception.Message;
        }
    }

    /// <summary>送れなくなったとき・送れるようになったときに、1回だけ知らせる（送っているのは1本だけなので、ここは重ならない）。</summary>
    private async Task NoticeConnectionAsync(bool connected, string detail)
    {
        if (_connected == connected)
        {
            return;
        }

        _connected = connected;
        await publisher.PublishAsync(new HostConnectionChanged(EventMetadata.Start("host-reports", timeProvider), connected, detail), CancellationToken.None).ConfigureAwait(false);
    }
}
