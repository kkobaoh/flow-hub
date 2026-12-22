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
/// 報告の帳面（docs/domain/host-link.md「上位への報告」）。報告に連番と時刻を付けて残し、上位へ、順番どおりに、届くまで送る。届いたら帳面から消す。
/// 並べ方と上限の判断は Domain（<see cref="HostReportQueue"/>）。
/// </summary>
/// <remarks>
/// 足すのは、ロックの中で決めて残してから、メモリーを入れ替える（残せなければ、メモリーも変えない）。
/// 送るのは、ロックの外で、裏で1本だけ動かす。届かなかったら、そこで止めて、決めた間隔のあとに同じ報告から送り直す（順番を追い越さない）。
/// 届いたのに帳面から消せなかった報告は、同じ連番で送り直す（上位は、連番で重なりを捨てられる）。
/// 上位との通信が切れているかは、報告が届いたかで決める。送る報告がないあいだは、決めた間隔で、中身のない確かめを送る
/// （確かめは、連番を使わず、帳面にも残さない。届かなくても、同じ間隔で確かめ続ける）。
/// 起動したら、間隔を待たずに、残っている報告か、なければ確かめを1回送る。その結果が出るまでは「まだわからない」（<see cref="HostReach.Unconfirmed"/>）。
/// </remarks>
internal sealed class HostReportBook(IHostReportRepository repository, IHostReportSink sink, IEventPublisher publisher, TimeProvider timeProvider, HostReportSettings settings) : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>送っているか・送り直しを待っているかを守る（中で await しない）。</summary>
    private readonly Lock _delivery = new();

    private volatile HostReportQueue _queue = HostReportQueue.Empty;
    private bool _delivering;
    private ITimer? _retry;

    /// <summary>送る報告がないあいだの、確かめのタイマー（送っていなくて、送り直しも待っていないときだけ掛ける）。</summary>
    private ITimer? _check;
    private bool _disposed;
    private Task _running = Task.CompletedTask;
    private volatile HostReach _reach = HostReach.Unconfirmed;
    private Func<CancellationToken, Task> _afterBackgroundWork = _ => Task.CompletedTask;

    /// <summary>まだ上位へ届いていない報告（連番の順）。</summary>
    public IReadOnlyList<HostReport> Pending => _queue.Pending;

    /// <summary>
    /// 上位へ報告か確かめが届いているか（最後に送ったとき）。起動してから、最初の報告か確かめの結果が出るまでは、まだわからない。
    /// </summary>
    public HostReach Reach => _reach;

    /// <summary>裏で送り終えたあとの、組み立ての後始末（知らせたイベントを届ける）をつなぐ。</summary>
    public void AttachAfterBackgroundWork(Func<CancellationToken, Task> afterBackgroundWork)
    {
        ArgumentNullException.ThrowIfNull(afterBackgroundWork);
        _afterBackgroundWork = afterBackgroundWork;
    }

    /// <summary>
    /// 残してある帳面を読み（起動のとき）、間隔を待たずに、裏で送りはじめる：残っている報告があればそれを送り、なければ中身のない確かめを1回送る
    /// （上位が止まっていれば、すぐ「切れている」とわかるように。送り終えるのは待たない）。
    /// </summary>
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

        lock (_delivery)
        {
            if (_delivering || _retry is not null || _disposed)
            {
                return;
            }

            _check?.Dispose();
            _check = null;
            _delivering = true;
            _running = Task.Run(() => DeliverAsync(checkWhenEmpty: true), CancellationToken.None); // 起動の取りやめとは別に、裏で送り続ける
        }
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
                new HostReportsDropped(EventMetadata.CreateRoot("host-reports", timeProvider), dropped.Count, oldest.Sequence, dropped[^1].Sequence),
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
            _check?.Dispose();
            _check = null;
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

            // 報告を送るので、確かめは要らない（送り終えて、送る報告がなくなったら、そこから間隔を数え直す）
            _check?.Dispose();
            _check = null;
            _delivering = true;
            _running = Task.Run(() => DeliverAsync(checkWhenEmpty: false));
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

    /// <summary>確かめの間隔が来た。送っている途中か、送り直しを待っているなら、何もしない（届いたかは、報告でわかる）。</summary>
    private void OnCheckDue()
    {
        lock (_delivery)
        {
            _check?.Dispose();
            _check = null;
            if (_delivering || _retry is not null || _disposed)
            {
                return;
            }

            _delivering = true;
            _running = Task.Run(() => DeliverAsync(checkWhenEmpty: true));
        }
    }

    /// <summary>送る報告がないあいだの、確かめのタイマーを掛ける（<see cref="_delivery"/> のロックの中で呼ぶ）。</summary>
    private void ScheduleCheck()
    {
        _check?.Dispose();
        _check = _disposed ? null : timeProvider.CreateTimer(_ => OnCheckDue(), null, settings.CheckInterval, Timeout.InfiniteTimeSpan);
    }

    /// <summary>
    /// 古い報告から順に送る。届かなかったら、そこで止めて、送り直しのタイマーを掛ける（例外は外へ出さない）。
    /// 送る報告がなくなったら、確かめのタイマーを掛けて終える。
    /// </summary>
    /// <param name="checkWhenEmpty">送る報告がなければ、中身のない確かめを1回送るか（確かめの間隔が来たとき）。</param>
    private async Task DeliverAsync(bool checkWhenEmpty)
    {
        while (true)
        {
            HostReport? report;
            lock (_delivery)
            {
                // 足した側は、帳面を入れ替えてから送りはじめを頼むので、ここで空なら、次に足したときに送りはじめる
                report = _disposed ? null : _queue.Oldest;
                if (report is null && (!checkWhenEmpty || _disposed))
                {
                    _delivering = false;
                    ScheduleCheck();
                    break;
                }
            }

            if (report is null)
            {
                // 送る報告がない：中身のない確かめを送り、届いたかで、切れているかを決める。確かめているあいだに足された報告があれば、続けて送る
                checkWhenEmpty = false;
                var unreachable = await TryCheckAsync().ConfigureAwait(false);
                await NoticeConnectionAsync(unreachable is null, unreachable ?? string.Empty).ConfigureAwait(false);
                continue;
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

            // 報告が届いたので、届いたかはわかった（確かめは要らない）
            checkWhenEmpty = false;
            await NoticeConnectionAsync(connected: true, string.Empty).ConfigureAwait(false);
        }

        await _afterBackgroundWork(CancellationToken.None).ConfigureAwait(false);
    }

    /// <summary>中身のない確かめを送る（返事は、決めた時間だけ待つ）。届いたら null、だめならそのわけ。</summary>
    private async Task<string?> TryCheckAsync()
    {
        try
        {
            using var timeout = new CancellationTokenSource(settings.SendTimeout, timeProvider);
            await sink.CheckAsync(timeout.Token).ConfigureAwait(false);
            return null;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return exception.Message;
        }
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

    /// <summary>
    /// 送った結果で、届いているかを決め、送れなくなったとき・送れるようになったときに、1回だけ知らせる（判断は Domain。送っているのは1本だけなので、ここは重ならない）。
    /// </summary>
    private async Task NoticeConnectionAsync(bool connected, string detail)
    {
        var change = HostReachRules.After(_reach, connected);
        _reach = change.Next;
        switch (change.Notice)
        {
            case HostReachNotice.None:
                return;
            case HostReachNotice.Lost or HostReachNotice.Restored:
                await publisher.PublishAsync(
                    new HostConnectionChanged(EventMetadata.CreateRoot("host-reports", timeProvider), change.Notice == HostReachNotice.Restored, detail),
                    CancellationToken.None).ConfigureAwait(false);
                return;
            default:
                throw new InvalidOperationException($"知らない、上位との通信の知らせです（{change.Notice}）。");
        }
    }
}
