using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Consumables.Contracts;
using FlowHub.Consumables.Domain;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;

namespace FlowHub.Consumables.Application;

/// <summary>入れ物の記録を残す先。</summary>
internal interface IContainerStore
{
    Task<IReadOnlyList<ContainerRecord>> LoadAsync(CancellationToken cancellationToken);

    /// <summary>加えるか、同じ ID の記録を書き換える。</summary>
    Task SaveAsync(ContainerRecord record, CancellationToken cancellationToken);

    Task DeleteAsync(ContainerId container, CancellationToken cancellationToken);
}

/// <summary>
/// 入れ物の記録の窓口（消耗品のスタンダード。docs/domain/host-link.md「消耗品のスタンダード」）。入れ物の ID と種類と所在を持ち、
/// 上位の頼みの搬送の受け渡し（配車の「許可がほしい」を受けて、入れ物の ID を添えた許可を出し、完了で所在を変えて照合する）を受け持つ。
/// ワークのスタンダードで、ワークの管理がワークの記録と受け渡しを持つのと同じ形。
/// </summary>
/// <remarks>
/// <para>状態の変わり方は Domain（<see cref="ContainerBook"/>）。ここは、ロックを取って、残し、知らせ、通信する。</para>
/// <para>
/// ロックの順は、この窓口 → 消耗品の管理（構成の写しを読む） → 受け渡しの窓口・配車。受け渡しの相手への許可と、配車への知らせは、ロックの外で行う。
/// 残してから、イベントを公開する。許可を出して完了を待つ受け渡しは、メモリーにだけ持つ（積んだ搬送は再起動で残らないので、AGV の中だった入れ物は、
/// 起動のときに所在不明にする）。
/// </para>
/// </remarks>
public sealed class ContainerLedger : IContainerLedger, IDisposable
{
    private readonly IContainerStore _store;
    private readonly Func<ContainerSetup> _setup;
    private readonly IDispatchingService _dispatching;
    private readonly ITransferDesk _desk;
    private readonly IEventPublisher _publisher;
    private readonly TimeProvider _timeProvider;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly ContainerBook _book = new();

    /// <summary>入れ物の記録の写し（読むだけなら、ロックを取らずに、これを読む）。ID の順。</summary>
    private volatile IReadOnlyList<ContainerRecord> _snapshot = [];

    /// <param name="setup">入れ物を運ぶために要る、消耗品の構成の写しを読む（消耗品の管理のロックを取って読む）。</param>
    /// <param name="requester">上位の頼みの搬送の要求元（この要求元の搬送の受け渡しだけを扱う。許可も、この要求元で出す）。</param>
    internal ContainerLedger(
        IContainerStore store, Func<ContainerSetup> setup, IDispatchingService dispatching, ITransferDesk desk, IEventPublisher publisher, TimeProvider timeProvider, string requester)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(setup);
        ArgumentNullException.ThrowIfNull(dispatching);
        ArgumentNullException.ThrowIfNull(desk);
        ArgumentNullException.ThrowIfNull(publisher);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentException.ThrowIfNullOrWhiteSpace(requester);
        if (requester == ConsumablesTransports.Requester)
        {
            throw new ArgumentException("上位の頼みの搬送の要求元は、消耗品の管理の要求元と別にしてください。", nameof(requester));
        }

        _store = store;
        _setup = setup;
        _dispatching = dispatching;
        _desk = desk;
        _publisher = publisher;
        _timeProvider = timeProvider;
        Requester = requester;
    }

    /// <summary>上位の頼みの搬送の要求元。</summary>
    public string Requester { get; }

    /// <summary>受け渡しの相手へ許可を送るときに待つ時間（過ぎたら、送れなかったものとして知らせる。送り直さない）。</summary>
    public TimeSpan ExternalCallTimeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>起動のときに、AGV の中にあったので所在不明にした入れ物（組み立てが、ログと画面で知らせる）。</summary>
    public IReadOnlyList<ContainerRecord> LostOnRestart { get; private set; } = [];

    /// <summary>保存先を渡して、入れ物の記録の窓口を開く（残してある記録を読む。AGV の中だった入れ物は、所在不明にする）。</summary>
    internal static async Task<ContainerLedger> OpenAsync(
        IContainerStore store,
        ConsumablesService consumables,
        IDispatchingService dispatching,
        ITransferDesk desk,
        IEventPublisher publisher,
        TimeProvider timeProvider,
        string requester,
        TimeSpan externalCallTimeout,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(consumables);
        var ledger = new ContainerLedger(store, consumables.ContainerSetup, dispatching, desk, publisher, timeProvider, requester) { ExternalCallTimeout = externalCallTimeout };
        ledger.LostOnRestart = await ledger.LoadAsync(cancellationToken).ConfigureAwait(false);
        return ledger;
    }

    public void Dispose() => _gate.Dispose();

    /// <summary>
    /// 残してある記録を読む（起動のとき）。AGV の中にあった入れ物は、積んだ搬送が残らないので所在不明にして残し直す（基本の原則2）。
    /// </summary>
    /// <returns>所在不明にした入れ物（組み立てが、ログと画面で知らせる）。</returns>
    internal async Task<IReadOnlyList<ContainerRecord>> LoadAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var lost = _book.Restore(await _store.LoadAsync(cancellationToken).ConfigureAwait(false));
            foreach (var (_, after) in lost)
            {
                await _store.SaveAsync(after, cancellationToken).ConfigureAwait(false);
            }

            _snapshot = _book.Records;
            return [.. lost.Select(l => l.After)];
        }
        finally
        {
            _gate.Release();
        }
    }

    public IReadOnlyList<ContainerRecord> Containers() => _snapshot;

    public ContainerSetup Setup() => _setup();

    public async Task<ContainerRegisterResult> RegisterFoundAsync(ContainerId container, PlateTypeId kind, ContainerPlace place, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(container);
        ArgumentNullException.ThrowIfNull(kind);
        ArgumentNullException.ThrowIfNull(place);
        return await LockedAsync(
            async () =>
            {
                if (_book.Find(container) is not null)
                {
                    return ContainerRegisterResult.AlreadyRecorded;
                }

                var record = new ContainerRecord(container, kind, new ContainerAt(place), _timeProvider.GetUtcNow());
                await _store.SaveAsync(record, cancellationToken).ConfigureAwait(false); // 残してから、メモリーに書く
                _book.Register(container, kind, place, record.RegisteredAt);
                return ContainerRegisterResult.Registered;
            },
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<ContainerChangeResult> RemoveAsync(ContainerId container, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(container);
        ContainerRecord? removed = null;
        var result = await LockedAsync(
            async () =>
            {
                if (_book.Find(container) is null)
                {
                    return ContainerChangeResult.NotFound;
                }

                await _store.DeleteAsync(container, cancellationToken).ConfigureAwait(false);
                removed = _book.Remove(container);
                return ContainerChangeResult.Saved;
            },
            cancellationToken).ConfigureAwait(false);
        if (removed is not null)
        {
            await PublishAsync(new ContainerRemoved(Metadata(container), container, removed.Location)).ConfigureAwait(false);
        }

        return result;
    }

    public async Task<ContainerCorrectionResult> CorrectPlaceAsync(ContainerId container, ContainerPlace place, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(container);
        ArgumentNullException.ThrowIfNull(place);
        ContainerRecord? before = null;
        var result = await LockedAsync(
            async () =>
            {
                switch (_book.Find(container)?.Location)
                {
                    case null:
                        return ContainerCorrectionResult.NotFound;
                    case ContainerAt:
                        return ContainerCorrectionResult.NotCorrectable;
                    case ContainerLost or ContainerInAgv:
                        break;
                    case var unknown:
                        throw new InvalidOperationException($"知らない、入れ物の所在です（{unknown}）。");
                }

                if (!_setup().TryFindSite(place, out _))
                {
                    return ContainerCorrectionResult.PlaceNotRegistered;
                }

                before = await MoveAsync(container, new ContainerAt(place), cancellationToken).ConfigureAwait(false);
                return ContainerCorrectionResult.Corrected;
            },
            cancellationToken).ConfigureAwait(false);
        if (before is not null)
        {
            await PublishAsync(new ContainerLocationChanged(Metadata(container), container, before.Location, new ContainerAt(place))).ConfigureAwait(false);
        }

        return result;
    }

    /// <summary>
    /// 配車から、受け渡しの許可を出してほしいと頼まれた。上位の頼みの搬送なら、記録と合うかを確かめて、相手に入れ物の ID を添えた許可を出す。
    /// 合わなければ許可を出さず、わけを知らせる（搬送は受け渡し待ちのまま止まる。人が確かめる）。同じ搬送の同じ向きに、許可を2回は出さない（基本の原則3）。
    /// </summary>
    internal async Task OnTransferPermissionRequestedAsync(TransferPermissionRequested requested, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(requested);
        if (requested.Requester != Requester)
        {
            return; // ほかのコンテキストが頼んだ搬送
        }

        var cargo = string.Join(",", requested.CargoRefs);
        if (requested.CargoRefs is not [var only] || !ContainerId.TryParseCargoRef(only, out var container) || !ContainerPlace.TryFromEndpoint(requested.Endpoint, out var partner))
        {
            await PublishAsync(new ContainerTransferNotGranted(Metadata(requested.Transport), requested.Transport, cargo, requested.Endpoint, ContainerTransferRefusal.RequestUnreadable)).ConfigureAwait(false);
            return;
        }

        var (refusal, grant) = await LockedAsync(
            () =>
            {
                if (_book.CheckTransfer(container, requested.Transport, requested.Side, partner) is { } refused)
                {
                    return Task.FromResult<(ContainerTransferRefusal?, bool)>((refused, false));
                }

                if (_book.IsGranted(requested.Transport, requested.Side))
                {
                    return Task.FromResult<(ContainerTransferRefusal?, bool)>((null, false));
                }

                _book.Grant(new PendingContainerTransfer(requested.Transport, requested.Side, container, partner));
                return Task.FromResult<(ContainerTransferRefusal?, bool)>((null, true));
            },
            cancellationToken).ConfigureAwait(false);
        if (refusal is { } reason)
        {
            await PublishAsync(new ContainerTransferNotGranted(Metadata(requested.Transport), requested.Transport, container.Value, requested.Endpoint, reason)).ConfigureAwait(false);
            return;
        }

        if (grant)
        {
            await GrantAsync(requested.Transport, requested.Side, container, partner).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 受け渡しの窓口（Equipment）から、受け渡しの完了が届いた（同じ完了は、届け直されることがある）。上位の頼みの搬送なら、知らせた入れ物の ID を約束と照合し、
    /// 合えば所在を変え（積んだら AGV の中、降ろしたら相手の場所）、違えば約束した入れ物を所在不明にする。残してから、配車に伝え、イベントを公開する。
    /// 残せなければ（例外）、許可の覚えはそのままにし、配車にも伝えない（同じ完了がもう一度届いたら、はじめから扱う）。
    /// </summary>
    internal async Task OnTransferReportedAsync(TransferReported reported, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reported);
        if (reported.Requester != Requester)
        {
            return; // ほかのコンテキストが許可を出した受け渡し
        }

        if (reported.Transferred is not ContainerTransferred { Container: var container })
        {
            throw new InvalidOperationException($"入れ物の受け渡しの完了に、入れ物でない中身が届きました（{reported.Transferred}）。");
        }

        var outcome = await LockedAsync<(ContainerTransferOutcome Outcome, ContainerRecord Before)?>(
            async () =>
            {
                if (_book.PendingOf(reported.Transport, reported.Side) is not { } pending)
                {
                    return null; // 許可を出していない、または、重なって届いた完了
                }

                var decided = ContainerBook.Decide(pending, container);
                var before = decided switch
                {
                    ContainerTransferOutcome.Moved { Container: var moved, After: var after } => await MoveAsync(moved, after, cancellationToken).ConfigureAwait(false),
                    ContainerTransferOutcome.Mismatched { Expected: var expected } =>
                        await MoveAsync(expected, new ContainerLost(ContainerLostReason.IdMismatch), cancellationToken).ConfigureAwait(false),
                    _ => throw new InvalidOperationException($"知らない、受け渡しの完了の判断です（{decided}）。"),
                };
                _book.Complete(pending);
                return (decided, before);
            },
            cancellationToken).ConfigureAwait(false);
        if (outcome is not var (decision, before))
        {
            return;
        }

        // 所在を残してから、配車に伝える
        await _dispatching.ReportTransferCompletedAsync(reported.Transport, cancellationToken).ConfigureAwait(false);
        switch (decision)
        {
            case ContainerTransferOutcome.Moved { Container: var moved, After: var after }:
                await PublishAsync(new ContainerLocationChanged(Metadata(moved), moved, before.Location, after)).ConfigureAwait(false);
                break;
            case ContainerTransferOutcome.Mismatched { Expected: var expected, Reported: var other }:
                await PublishAsync(new ContainerLocationChanged(Metadata(expected), expected, before.Location, new ContainerLost(ContainerLostReason.IdMismatch))).ConfigureAwait(false);
                await PublishAsync(new ContainerTransferMismatched(Metadata(reported.Transport), reported.Transport, expected, other)).ConfigureAwait(false);
                break;
            default:
                throw new InvalidOperationException($"知らない、受け渡しの完了の判断です（{decision}）。");
        }
    }

    /// <summary>
    /// 配車から、搬送を取りやめたと知らされた。受け渡しの途中（許可を出して、完了を待っていた）で取りやめ、どこまで受け渡したかわからないなら、
    /// その入れ物を所在不明にする（基本の原則2）。積んだあとの取りやめ（AGV の中）は、そのままにする（人が直す）。
    /// </summary>
    internal async Task OnTransportCanceledAsync(TransportCanceled canceled, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(canceled);
        if (canceled.Requester != Requester)
        {
            return;
        }

        var lost = await LockedAsync(
            async () =>
            {
                List<ContainerRecord> changed = [];
                foreach (var pending in _book.Abandon(canceled.Transport))
                {
                    if (canceled.CargoLost && _book.Find(pending.Container) is not null)
                    {
                        changed.Add(await MoveAsync(pending.Container, new ContainerLost(ContainerLostReason.TransferInterrupted), cancellationToken).ConfigureAwait(false));
                    }
                }

                return changed;
            },
            cancellationToken).ConfigureAwait(false);
        foreach (var before in lost)
        {
            await PublishAsync(new ContainerLocationChanged(Metadata(before.Id), before.Id, before.Location, new ContainerLost(ContainerLostReason.TransferInterrupted))).ConfigureAwait(false);
        }
    }

    /// <summary>所在を変える（ロックの中で）。残してから、メモリーを変える。変える前の記録を返す。</summary>
    private async Task<ContainerRecord> MoveAsync(ContainerId container, ContainerLocation location, CancellationToken cancellationToken)
    {
        var current = _book.Find(container) ?? throw new InvalidOperationException($"入れ物 {container} は、記録にありません。");
        await _store.SaveAsync(current with { Location = location }, cancellationToken).ConfigureAwait(false);
        return _book.Move(container, location);
    }

    /// <summary>許可を送る（ロックの外で。送れなかったら知らせ、送り直さない。完了を待つ受け渡しは、そのまま残す）。</summary>
    private async Task GrantAsync(TransportId transport, TransferSide side, ContainerId container, ContainerPlace partner)
    {
        using var timeout = new CancellationTokenSource(ExternalCallTimeout, _timeProvider);
        try
        {
            await _desk.GrantAsync(Requester, partner.Partner, transport, side, new ContainerTransferContents(container), timeout.Token).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // 届いたかわからないので、送り直さない（基本の原則3）。完了が届けば、そのまま扱う
            await PublishAsync(new ContainerTransferGrantFailed(Metadata(transport), transport, container, partner.Name, exception.Message)).ConfigureAwait(false);
        }
    }

    /// <summary>ロックを取る、ただ1つの包み。抜けるときに、読むための写しを入れ替える。</summary>
    private async Task<T> LockedAsync<T>(Func<Task<T>> action, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await action().ConfigureAwait(false);
        }
        finally
        {
            _snapshot = _book.Records;
            _gate.Release();
        }
    }

    private EventMetadata Metadata(TransportId transport) => EventMetadata.CreateRoot(CorrelationIds.Of("transport", transport), _timeProvider);

    private EventMetadata Metadata(ContainerId container) => EventMetadata.CreateRoot(CorrelationIds.Of("container", container), _timeProvider);

    private Task PublishAsync<TEvent>(TEvent integrationEvent)
        where TEvent : IIntegrationEvent => _publisher.PublishAsync(integrationEvent, CancellationToken.None);
}
