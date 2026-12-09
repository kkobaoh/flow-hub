using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.Works.Contracts;
using FlowHub.Works.Domain;

namespace FlowHub.Works.Application;

/// <summary>
/// ワークの受け渡しの窓口（docs/domain.md「装置とのやり取り（ワーク）」）。配車の「許可がほしい」を受けて、装置かローダーにワークの ID つきの許可を出し、
/// 完了を受けてワークの所在を変え（積んだら AGV の中、装置で降ろしたら装置の上で加工中、ローダーで降ろしたら出庫した）、配車に伝える。
/// </summary>
/// <remarks>
/// 出した許可はメモリーにだけ持つ（積んだ搬送は再起動で残らないので、AGV の中だったワークは、ワークの記録が起動のときに所在不明にする）。
/// ロックの順は、この窓口 → ワークの記録（ワークの記録は、この窓口を呼ばない）。装置やローダーとの通信と、配車への知らせは、ロックの外で行う。
/// </remarks>
public sealed class WorkTransferService : IWorkTransfers, IDisposable
{
    private readonly WorkLedger _ledger;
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

    internal WorkTransferService(WorkLedger ledger, ITransferDesk desk, IWorkProcessingGateway processing, IDispatchingService dispatching, IEventPublisher publisher, TimeProvider timeProvider)
    {
        _ledger = ledger;
        _desk = desk;
        _processing = processing;
        _dispatching = dispatching;
        _publisher = publisher;
        _timeProvider = timeProvider;
    }

    /// <summary>装置やローダーへ許可や加工のリクエストを送るときに待つ時間（過ぎたら、送れなかった・返事がなかったものとして知らせる。送り直さない）。</summary>
    public TimeSpan ExternalCallTimeout { get; init; } = TimeSpan.FromSeconds(10);

    private sealed record PendingWorkTransfer(WorkId Work, TransferSide Side, WorkAcceptor Partner);

    public void Dispose() => _gate.Dispose();

    /// <summary>
    /// 配車から、受け渡しの許可を出してほしいと頼まれた。ワークの搬送なら、記録と合うかを確かめて、装置かローダーに許可を出す。
    /// 合わなければ許可を出さず、わけを知らせる（搬送は受け渡し待ちのまま止まる。人が確かめる）。
    /// </summary>
    internal async Task OnTransferPermissionRequestedAsync(TransferPermissionRequested requested, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(requested);
        if (requested.Requester != WorkTransportRequests.Requester)
        {
            return; // ほかのコンテキストが頼んだ搬送
        }

        var cargo = string.Join(",", requested.CargoRefs);
        if (requested.CargoRefs is not [var only] || string.IsNullOrWhiteSpace(only) || PartnerOf(requested.Endpoint) is not { } partner)
        {
            await PublishAsync(new WorkTransferNotGranted(Metadata(requested.Transport), requested.Transport, cargo, requested.Endpoint, WorkTransferRefusal.RequestUnreadable)).ConfigureAwait(false);
            return;
        }

        var work = new WorkId(only);
        WorkTransferRefusal? refusal;
        var grant = false;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            refusal = _ledger.CheckTransfer(work, requested.Transport, requested.Side, partner);
            if (refusal is null && !_pending.ContainsKey(requested.Transport))
            {
                // 同じ搬送に、許可を2回は出さない（基本の原則3）
                _pending[requested.Transport] = new PendingWorkTransfer(work, requested.Side, partner);
                grant = true;
            }
        }
        finally
        {
            _gate.Release();
        }

        if (refusal is { } reason)
        {
            await PublishAsync(new WorkTransferNotGranted(Metadata(requested.Transport), requested.Transport, cargo, requested.Endpoint, reason)).ConfigureAwait(false);
            return;
        }

        if (grant)
        {
            await GrantAsync(requested.Transport, requested.Side, work, partner, requested.Endpoint).ConfigureAwait(false);
        }
    }

    public async Task<WorkTransferReportResult> ReportTransferCompletedAsync(TransportId transport, WorkId transferred, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(transport);
        ArgumentNullException.ThrowIfNull(transferred);
        WorkTransferReportResult result;
        PendingWorkTransfer pending;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!_pending.Remove(transport, out var found))
            {
                return _completed.Contains(transport) ? WorkTransferReportResult.AlreadyReported : WorkTransferReportResult.NotGranted;
            }

            pending = found;
            _completed.Add(transport);
            if (transferred != pending.Work)
            {
                // 約束と違うワークが届いた。推測で直さず、約束したワークを所在不明にする（基本の原則2）
                await _ledger.MarkLostAsync(pending.Work, WorkLostReason.IdMismatch, cancellationToken).ConfigureAwait(false);
                result = WorkTransferReportResult.IdMismatched;
            }
            else
            {
                await (pending.Side switch
                {
                    TransferSide.Load => _ledger.LoadedAsync(pending.Work, transport, cancellationToken),
                    TransferSide.Unload => _ledger.UnloadedAsync(pending.Work, pending.Partner, cancellationToken),
                    _ => throw new InvalidOperationException($"知らない受け渡しの向きです（{pending.Side}）。"),
                }).ConfigureAwait(false);
                result = WorkTransferReportResult.Recorded;
            }
        }
        finally
        {
            _gate.Release();
        }

        // 所在を保存してから、配車に伝える
        await _dispatching.ReportTransferCompletedAsync(transport, cancellationToken).ConfigureAwait(false);
        if (result == WorkTransferReportResult.IdMismatched)
        {
            await PublishAsync(new WorkTransferMismatched(Metadata(transport), transport, pending.Work, transferred)).ConfigureAwait(false);
        }

        // 装置で降ろし終えたら、加工をリクエストする（ロックの外で）
        if (result == WorkTransferReportResult.Recorded && pending is { Side: TransferSide.Unload, Partner: DeviceAcceptor { SerialNumber: var device } })
        {
            await RequestProcessingAsync(device, pending.Work).ConfigureAwait(false);
        }

        return result;
    }

    /// <summary>
    /// 装置に加工をリクエストする（ワークの ID と、レシピのその工程のデバイスデータの名前）。断られた・返事がなかったら、ワークを装置の上で要確認にし、
    /// わけを知らせる。自動で出し直さない（基本の原則3）。
    /// </summary>
    private async Task RequestProcessingAsync(DeviceSerialNumber device, WorkId work)
    {
        if (await AskProcessingAsync(device, work).ConfigureAwait(false) is { } f)
        {
            await _ledger.MarkProcessingNeedsCheckAsync(work, device, CancellationToken.None).ConfigureAwait(false);
            await PublishAsync(new ProcessingRequestFailed(EventMetadata.Start($"work:{work}", _timeProvider), device, work, f.Failure, f.Detail)).ConfigureAwait(false);
        }
    }

    public async Task<ProcessingRetryResult> RetryProcessingAsync(WorkId work, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(work);
        if (_ledger.Works().FirstOrDefault(w => w.Id == work) is not { } record)
        {
            return ProcessingRetryResult.WorkNotFound;
        }

        if (record.Location is not OnDevice { Device: var device, Phase: DeviceWorkPhase.NeedsCheck })
        {
            return ProcessingRetryResult.NotNeedsCheck;
        }

        // 結果は画面に返す（出し直した人が見る）。また断られた・返事がないときは、要確認のまま
        switch (await AskProcessingAsync(device, work).ConfigureAwait(false))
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

    /// <summary>加工をリクエストする（ロックの外で）。受けたら null、断られた・返事がないときは、そのわけ。</summary>
    private async Task<(ProcessingFailure Failure, string Detail)?> AskProcessingAsync(DeviceSerialNumber device, WorkId work)
    {
        if (_ledger.DeviceDataFor(work, device) is not { } data)
        {
            throw new InvalidOperationException($"ワーク {work} の今の工程に、装置 {device} がありません（デバイスデータの名前がわかりません）。");
        }

        (ProcessingFailure Failure, string Detail)? failure;
        using (var timeout = new CancellationTokenSource(ExternalCallTimeout, _timeProvider))
        {
            try
            {
                failure = await _processing.RequestProcessingAsync(device, work, data, timeout.Token).ConfigureAwait(false) switch
                {
                    ProcessingAccepted => null,
                    ProcessingRefused { Reason: var reason } => (ProcessingFailure.Refused, reason),
                    var answer => throw new InvalidOperationException($"知らない、加工のリクエストの返事です（{answer}）。"),
                };
            }
            catch (Exception exception) when (exception is not OutOfMemoryException and not InvalidOperationException)
            {
                // 届いたかわからないので、出し直さず要確認にする
                failure = (ProcessingFailure.NoReply, exception.Message);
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
        if (canceled.Requester != WorkTransportRequests.Requester)
        {
            return;
        }

        WorkId? lost = null;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_pending.Remove(canceled.Transport, out var pending) && canceled.CargoLost)
            {
                await _ledger.MarkLostAsync(pending.Work, WorkLostReason.TransferInterrupted, cancellationToken).ConfigureAwait(false);
                lost = pending.Work;
            }
        }
        finally
        {
            _gate.Release();
        }

        if (lost is not null)
        {
            await PublishAsync(new WorkLost(Metadata(canceled.Transport), lost, WorkLostReason.TransferInterrupted)).ConfigureAwait(false);
        }
    }

    /// <summary>許可を送る（ロックの外で。送れなかったら知らせ、送り直さない。完了を待つ受け渡しは、そのまま残す）。</summary>
    private async Task GrantAsync(TransportId transport, TransferSide side, WorkId work, WorkAcceptor partner, string endpoint)
    {
        using var timeout = new CancellationTokenSource(ExternalCallTimeout, _timeProvider);
        try
        {
            var to = partner switch
            {
                DeviceAcceptor { SerialNumber: var device } => TransferPartner.Device(device),
                LoaderAcceptor { SerialNumber: var loader } => TransferPartner.Loader(loader),
                _ => throw new InvalidOperationException($"知らない受け渡しの相手です（{partner}）。"),
            };
            await _desk.GrantAsync(WorkTransportRequests.Requester, to, transport, side, new WorkTransferContents(work), timeout.Token).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // 届いたかわからないので、送り直さない（基本の原則3）。完了が届けば、そのまま扱う
            await PublishAsync(new WorkTransferGrantFailed(Metadata(transport), transport, work, TransferPartnerReference.DisplayName(endpoint), exception.Message)).ConfigureAwait(false);
        }
    }

    private static WorkAcceptor? PartnerOf(string endpoint) =>
        TransferPartnerReference.TryParseDevice(endpoint, out var device) ? WorkAcceptor.Device(device)
        : TransferPartnerReference.TryParseLoader(endpoint, out var loader) ? WorkAcceptor.Loader(loader)
        : null;

    private EventMetadata Metadata(TransportId transport) => EventMetadata.Start($"transport:{transport}", _timeProvider);

    private Task PublishAsync<TEvent>(TEvent integrationEvent)
        where TEvent : IIntegrationEvent => _publisher.PublishAsync(integrationEvent, CancellationToken.None);
}
