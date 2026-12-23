using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.Works.Contracts;
using FlowHub.Works.Domain;

namespace FlowHub.Works.Application;

/// <summary>
/// 受け渡しの窓口（<see cref="WorkTransferService"/>）が使う、ワークの記録の口（具体の <see cref="WorkLedger"/> に頼らないため。テストで「記録が断った」場面を作れる。R12。2026-12-21）。
/// </summary>
internal interface IWorkTransferLedger
{
    IReadOnlyList<WorkRecord> Works();

    WorkTransferRefusal? CheckTransfer(WorkNumber work, TransportId transport, TransferSide side, WorkAcceptor partner, bool directedByHost, out WorkId? current);

    DeviceDataName? DeviceDataFor(WorkNumber work, DeviceSerialNumber device, out WorkId? current);

    WorkId? RemovedIdOf(WorkNumber work);

    Task LoadedAsync(WorkNumber work, TransportId transport, CancellationToken cancellationToken);

    Task LoadedAsDirectedByHostAsync(WorkNumber work, TransportId transport, WorkAcceptor from, CancellationToken cancellationToken);

    Task UnloadedAsync(WorkNumber work, WorkAcceptor partner, CancellationToken cancellationToken);

    Task InterruptTransferAsync(WorkNumber work, TransportId transport, CancellationToken cancellationToken);

    Task MarkLostAsync(WorkNumber work, WorkLostReason reason, CancellationToken cancellationToken);

    Task MarkProcessingAsync(WorkNumber work, DeviceSerialNumber device, CancellationToken cancellationToken);

    Task MarkProcessingNeedsCheckAsync(WorkNumber work, DeviceSerialNumber device, CancellationToken cancellationToken);
}

/// <summary>
/// ワークの受け渡しの窓口（docs/domain/works.md「装置とのやり取り（ワーク）」）。配車の「許可がほしい」を受けて、装置かローダーにワークの ID つきの許可を出し、
/// 完了を受けてワークの所在を変え（積んだら AGV の中、装置で降ろしたら装置の上で加工中、ローダーで降ろしたら出庫した）、配車に伝える。
/// </summary>
/// <remarks>
/// 出した許可はメモリーにだけ持つ（積んだ搬送は再起動で残らないので、AGV の中だったワークは、ワークの記録が起動のときに所在不明にする）。
/// ロックの順は、この窓口 → ワークの記録（ワークの記録は、この窓口を呼ばない）。装置やローダーとの通信と、配車への知らせは、ロックの外で行う。
/// </remarks>
public sealed class WorkTransferService : IWorkTransfers, IDisposable
{
    private readonly IWorkTransferLedger _ledger;
    private readonly ITransferDesk _desk;
    private readonly IWorkProcessingGateway _processing;
    private readonly IDispatchingService _dispatching;
    private readonly IEventPublisher _publisher;
    private readonly TimeProvider _timeProvider;
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>許可を出して、完了を待っている受け渡し（搬送ごと）。</summary>
    private readonly Dictionary<TransportId, PendingWorkTransfer> _pending = [];

    /// <summary>完了を扱った搬送（同じ完了が重なって届いたら、何もしない）。</summary>
    private readonly CompletedWorkTransfers _completed = new(capacity: 1000);

    /// <summary>出し直している途中の加工のリクエスト（ワークごと。重なった出し直しは、これの終わりを待つ）。中で await しないので、lock で守る。</summary>
    private readonly Dictionary<WorkNumber, Task<ProcessingRetryResult>> _retrying = [];

    internal WorkTransferService(IWorkTransferLedger ledger, ITransferDesk desk, IWorkProcessingGateway processing, IDispatchingService dispatching, IEventPublisher publisher, TimeProvider timeProvider)
    {
        _ledger = ledger;
        _desk = desk;
        _processing = processing;
        _dispatching = dispatching;
        _publisher = publisher;
        _timeProvider = timeProvider;
    }

    /// <summary>
    /// 上位の頼みで運ぶ搬送の要求元（決めていなければ null。インテグレーテッドの現場）。この要求元の搬送の受け渡しも扱い、
    /// 装置で降ろしたあとの加工のリクエストを出さず、装置の上のワークは加工中でも積ませる。
    /// </summary>
    internal string? HostRequester { get; init; }

    /// <summary>装置やローダーへ許可や加工のリクエストを送るときに待つ時間（過ぎたら、送れなかった・返事がなかったものとして知らせる。送り直さない）。</summary>
    public TimeSpan ExternalCallTimeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>許可を出して、完了を待っている受け渡し。</summary>
    /// <param name="Work">ワークの変わらない内部の番号（許可のあとに ID を直しても、同じワークを指す）。</param>
    /// <param name="Granted">許可で相手に伝えたワークの ID（出した許可は変えないので、相手はこの ID で完了を知らせる）。</param>
    /// <param name="DirectedByHost">上位の頼みの搬送か（装置で降ろしても、加工のリクエストを出さない。積んだら、形を搬送元の設定に合わせる）。</param>
    private sealed record PendingWorkTransfer(WorkNumber Work, WorkId Granted, TransferSide Side, WorkAcceptor Partner, bool DirectedByHost);

    /// <summary>ワークの受け渡しが扱う搬送の要求元か（ワークの管理の要求元か、上位の頼みの搬送の要求元）。</summary>
    private bool Handles(string requester) => requester == WorkTransportRequests.Requester || IsDirectedByHost(requester);

    private bool IsDirectedByHost(string requester) => HostRequester is { } host && requester == host;

    public void Dispose() => _gate.Dispose();

    /// <summary>
    /// 配車から、受け渡しの許可を出してほしいと頼まれた。ワークの搬送なら、記録と合うかを確かめて、装置かローダーに許可を出す。
    /// 合わなければ許可を出さず、わけを知らせる（搬送は受け渡し待ちのまま止まる。人が確かめる）。
    /// </summary>
    internal async Task OnTransferPermissionRequestedAsync(TransferPermissionRequested requested, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(requested);
        if (!Handles(requested.Requester))
        {
            return; // ほかのコンテキストが頼んだ搬送
        }

        var directedByHost = IsDirectedByHost(requested.Requester);

        // 運ぶものの参照は、ワークの変わらない内部の番号（ID を直しても、頼んだ搬送は同じワークを指す）
        var cargo = string.Join(",", requested.CargoRefs);
        if (requested.CargoRefs is not [var only] || !WorkNumber.TryParseCargoRef(only, out var work) || AcceptorKind.FromEndpoint(requested.Endpoint) is not { } partner)
        {
            await PublishAsync(new WorkTransferNotGranted(Metadata(requested.Transport), requested.Transport, cargo, requested.Endpoint, WorkTransferRefusal.RequestUnreadable)).ConfigureAwait(false);
            return;
        }

        WorkTransferRefusal? refusal;
        WorkId? current;
        var grant = false;
        WorkId? repeated = null;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            refusal = _ledger.CheckTransfer(work, requested.Transport, requested.Side, partner, directedByHost, out current);
            if (_pending.TryGetValue(requested.Transport, out var granted))
            {
                // 許可を出して、完了を待っている：2回は出さない（基本の原則3）。画面とログに知らせる（2026-12-21）
                repeated = granted.Granted;
                refusal = null;
            }
            else if (refusal is null && current is not null)
            {
                // 同じ搬送に、許可を2回は出さない（基本の原則3）。許可で伝える ID は、今の ID（これからの受け渡しから、新しい ID を伝える）
                _pending[requested.Transport] = new PendingWorkTransfer(work, current, requested.Side, partner, directedByHost);
                grant = true;
            }
        }
        finally
        {
            _gate.Release();
        }

        if (repeated is { } repeatedWork)
        {
            await PublishAsync(new WorkTransferPermissionRepeated(Metadata(requested.Transport), requested.Transport, repeatedWork, requested.Endpoint)).ConfigureAwait(false);
            return;
        }

        if (refusal is { } reason)
        {
            // 運ぶもの：記録にあれば今の ID、記録から外したワークなら外したときの ID に「（記録から外した）」を添える。どちらでもなければ参照の文字のまま
            var cargoName = current?.Value ?? (_ledger.RemovedIdOf(work) is { } removed ? WorkDisplayNames.Removed(removed) : cargo);
            await PublishAsync(new WorkTransferNotGranted(Metadata(requested.Transport), requested.Transport, cargoName, requested.Endpoint, reason)).ConfigureAwait(false);
            return;
        }

        if (grant && current is not null)
        {
            await GrantAsync(requested.Transport, requested.Side, current, partner, requested.Endpoint).ConfigureAwait(false);
        }
    }

    public Task<WorkTransferReportResult> ReportTransferCompletedAsync(TransportId transport, WorkId transferred, CancellationToken cancellationToken) =>
        ReportTransferCompletedAsync(transport, side: null, transferred, cancellationToken);

    /// <summary>
    /// 受け渡しの窓口（Equipment）から、受け渡しの完了が届いた（同じ完了は、届け直されることがある）。向きも見て、重なった知らせを捨てる
    /// （積み込みの完了が、降ろしの許可を出したあとに届け直されても、降ろしの完了としない）。
    /// </summary>
    /// <param name="side">完了した受け渡しの向き。null なら向きを確かめない。</param>
    internal async Task<WorkTransferReportResult> ReportTransferCompletedAsync(TransportId transport, TransferSide? side, WorkId transferred, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(transport);
        ArgumentNullException.ThrowIfNull(transferred);
        WorkTransferReportResult result;
        PendingWorkTransfer pending;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!_pending.TryGetValue(transport, out var found) || (side is { } reportedSide && found.Side != reportedSide))
            {
                return _completed.Contains(transport) ? WorkTransferReportResult.AlreadyReported : WorkTransferReportResult.NotGranted;
            }

            // 所在を書けてから、許可の覚えを消して完了を覚える。書けなければ（例外）、覚えはそのままにし、配車にも伝えない。
            // 許可は出したままなので、同じ完了がもう一度届いたら、はじめから扱う（消耗品の管理と同じ。docs/domain/system.md「受け渡しの完了を DB に残せなかったとき」）
            pending = found;
            if (transferred != pending.Granted)
            {
                // 約束（許可で伝えた ID）と違うワークが届いた。推測で直さず、約束したワークを所在不明にする（基本の原則2）
                await _ledger.MarkLostAsync(pending.Work, WorkLostReason.IdMismatch, cancellationToken).ConfigureAwait(false);
                result = WorkTransferReportResult.IdMismatched;
            }
            else
            {
                await (pending.Side switch
                {
                    TransferSide.Load when pending.DirectedByHost => _ledger.LoadedAsDirectedByHostAsync(pending.Work, transport, pending.Partner, cancellationToken),
                    TransferSide.Load => _ledger.LoadedAsync(pending.Work, transport, cancellationToken),
                    TransferSide.Unload => _ledger.UnloadedAsync(pending.Work, pending.Partner, cancellationToken),
                    _ => throw new InvalidOperationException($"知らない受け渡しの向きです（{pending.Side}）。"),
                }).ConfigureAwait(false);
                result = WorkTransferReportResult.Recorded;
            }

            _pending.Remove(transport);
            _completed.Add(transport);
        }
        finally
        {
            _gate.Release();
        }

        // 所在を保存してから、配車に伝える
        await _dispatching.ReportTransferCompletedAsync(transport, cancellationToken).ConfigureAwait(false);
        if (result == WorkTransferReportResult.IdMismatched)
        {
            await PublishAsync(new WorkTransferMismatched(Metadata(transport), transport, pending.Granted, transferred)).ConfigureAwait(false);
        }

        // 装置で降ろし終えたら、加工をリクエストする（ロックの外で）。上位の頼みの搬送では出さない（加工のリクエストは上位が出す）
        if (result == WorkTransferReportResult.Recorded && pending is { Side: TransferSide.Unload, DirectedByHost: false, Partner: DeviceAcceptor { SerialNumber: var device } })
        {
            await RequestProcessingAsync(device, pending.Work, pending.Granted).ConfigureAwait(false);
        }

        return result;
    }

    /// <summary>
    /// 装置に加工をリクエストする（ワークの今の ID と、レシピのその工程のデバイスデータの名前）。断られた・返事がなかったら、ワークを装置の上で要確認にし、
    /// わけを知らせる。自動で出し直さない（基本の原則3）。
    /// </summary>
    /// <param name="granted">許可で伝えたワークの ID（リクエストの前にワークの記録がなくなったときに、知らせに使う）。</param>
    private async Task RequestProcessingAsync(DeviceSerialNumber device, WorkNumber work, WorkId granted)
    {
        if (await AskProcessingAsync(device, work, granted).ConfigureAwait(false) is { } f)
        {
            await _ledger.MarkProcessingNeedsCheckAsync(work, device, CancellationToken.None).ConfigureAwait(false);
            await PublishAsync(new ProcessingRequestFailed(EventMetadata.CreateRoot(CorrelationIds.Of("work", f.Work), _timeProvider), device, f.Work, f.Failure, f.Detail)).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 加工のリクエストを出し直す。同じワークの出し直しが重なったら、2回目は1回目の終わりを待って同じ結果を返す（リクエストは1回だけ。基本の原則3）。
    /// </summary>
    public async Task<ProcessingRetryResult> RetryProcessingAsync(WorkId work, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(work);
        if (_ledger.Works().FirstOrDefault(w => w.Id == work) is not { Number: var number })
        {
            return ProcessingRetryResult.WorkNotFound;
        }

        // 重なりは、変わらない内部の番号で見分ける（あいだで ID を直されても、同じワークの出し直し）
        TaskCompletionSource<ProcessingRetryResult> mine = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<ProcessingRetryResult>? running;
        lock (_retrying)
        {
            if (!_retrying.TryGetValue(number, out running))
            {
                _retrying.Add(number, mine.Task);
            }
        }

        if (running is not null)
        {
            // 1回目が出し直している途中：リクエストは出さず、1回目の結果を待って返す
            return await running.WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        try
        {
            mine.SetResult(await RetryProcessingOnceAsync(number, cancellationToken).ConfigureAwait(false));
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // 握りつぶさない：この呼び出しにも、待っている2回目にも、同じ失敗を返す（下の await で投げ直す）
            mine.SetException(exception);
        }
        finally
        {
            lock (_retrying)
            {
                _retrying.Remove(number);
            }
        }

        return await mine.Task.ConfigureAwait(false);
    }

    private async Task<ProcessingRetryResult> RetryProcessingOnceAsync(WorkNumber work, CancellationToken cancellationToken)
    {
        if (_ledger.Works().FirstOrDefault(w => w.Number == work) is not { } record)
        {
            return ProcessingRetryResult.WorkNotFound;
        }

        if (record.Location is not OnDevice { Device: var device, Phase: DeviceWorkPhase.NeedsCheck })
        {
            return ProcessingRetryResult.NotNeedsCheck;
        }

        // 結果は画面に返す（出し直した人が見る）。また断られた・返事がないときは、要確認のまま
        switch (await AskProcessingAsync(device, work, record.Id).ConfigureAwait(false))
        {
            case null:
                await _ledger.MarkProcessingAsync(work, device, cancellationToken).ConfigureAwait(false);
                return ProcessingRetryResult.Accepted;
            case { Failure: ProcessingFailure.Refused }:
                return ProcessingRetryResult.Refused;
            case { Failure: ProcessingFailure.NoReply }:
                return ProcessingRetryResult.NoReply;
            default:
                throw new InvalidOperationException("知らない、加工のリクエストの失敗です。");
        }
    }

    /// <summary>
    /// 加工をリクエストする（ロックの外で。ワークは今の ID で伝える）。受けたら null、断られた・返事がないときは、そのわけと、伝えたワークの ID。
    /// </summary>
    /// <param name="known">ワークの記録がなくなっていたときに、知らせに使う ID。</param>
    private async Task<(ProcessingFailure Failure, string Detail, WorkId Work)?> AskProcessingAsync(DeviceSerialNumber device, WorkNumber work, WorkId known)
    {
        if (_ledger.DeviceDataFor(work, device, out var current) is not { } data || current is not { } id)
        {
            // 降ろしたあと、リクエストを出す前に記録が消えたか、今の工程にその装置がない。推測で出さず、知らせる（基本の原則2。2026-12-21）。
            // 記録があれば要確認にし、なければ（要確認にできないので）知らせるだけ
            return (ProcessingFailure.WorkMissing,
                current is null ? "ワークの記録がありません" : "ワークの今の工程に、この装置がありません（デバイスデータの名前がわかりません）",
                current ?? known);
        }

        (ProcessingFailure Failure, string Detail, WorkId Work)? failure;
        using (var timeout = new CancellationTokenSource(ExternalCallTimeout, _timeProvider))
        {
            try
            {
                failure = await _processing.RequestProcessingAsync(device, id, data, timeout.Token).ConfigureAwait(false) switch
                {
                    ProcessingAccepted => null,
                    ProcessingRefused { Reason: var reason } => (ProcessingFailure.Refused, reason, id),
                    var answer => throw new InvalidOperationException($"知らない、加工のリクエストの返事です（{answer}）。"),
                };
            }
            catch (Exception exception) when (exception is not OutOfMemoryException and not InvalidOperationException)
            {
                // 届いたかわからないので、出し直さず要確認にする
                failure = (ProcessingFailure.NoReply, exception.Message, id);
            }
        }

        return failure;
    }

    /// <summary>
    /// 配車から、搬送を取りやめたと知らされた。受け渡しの途中（許可を出して、完了を待っていた）で取りやめたなら、どこまで受け渡したかわからないので、
    /// そのワークを所在不明にする。積んだあとの取りやめ（AGV の中）は、そのままにする（人が直す）。
    /// </summary>
    internal async Task OnTransportCanceledAsync(TransportCanceled canceled, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(canceled);
        if (!Handles(canceled.Requester))
        {
            return;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_pending.Remove(canceled.Transport, out var pending) && canceled.CargoLost)
            {
                // 所在不明にしたことの知らせ（WorkLost）は、ワークの記録が出す
                await _ledger.InterruptTransferAsync(pending.Work, canceled.Transport, cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>許可を送る（ロックの外で。送れなかったら知らせ、送り直さない。完了を待つ受け渡しは、そのまま残す）。</summary>
    private async Task GrantAsync(TransportId transport, TransferSide side, WorkId work, WorkAcceptor partner, string endpoint)
    {
        using var timeout = new CancellationTokenSource(ExternalCallTimeout, _timeProvider);
        try
        {
            await _desk.GrantAsync(WorkTransportRequests.Requester, AcceptorKind.Of(partner).Partner(), transport, side, new WorkTransferContents(work), timeout.Token).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // 届いたかわからないので、送り直さない（基本の原則3）。完了が届けば、そのまま扱う
            await PublishAsync(new WorkTransferGrantFailed(Metadata(transport), transport, work, TransferPartnerReference.DisplayName(endpoint), exception.Message)).ConfigureAwait(false);
        }
    }


    private EventMetadata Metadata(TransportId transport) => EventMetadata.CreateRoot(CorrelationIds.Of("transport", transport), _timeProvider);

    private Task PublishAsync<TEvent>(TEvent integrationEvent)
        where TEvent : IIntegrationEvent => _publisher.PublishAsync(integrationEvent, CancellationToken.None);
}
