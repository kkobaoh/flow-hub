using FlowHub.BuildingBlocks;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Dispatching.Domain;
using FlowHub.Map;
using FlowHub.Map.Contracts;
using FlowHub.Traffic;
using FlowHub.Traffic.Contracts;
using FlowHub.Dispatching.Contracts;

namespace FlowHub.Dispatching.Application;

/// <summary>
/// 配車の窓口。搬送の頼みを受けて待ち行列に入れ、AGV を割り当て、交通整理からのイベントで搬送と充電を進める。
/// </summary>
/// <remarks>
/// 交通整理のイベントを受ける窓口は、同じプロジェクトの購読者から呼ぶので internal にする。
/// 処理は1つずつ順に行う（同時に呼ばれても状態が崩れないようにする）。
/// </remarks>
public sealed class DispatchingService : IDispatchingService, IInterruptedTransports, IAgvApproaches, ITransportPartnerUsage, IDisposable
{
    private readonly ITrafficService _traffic;
    private readonly IMapReader _mapReader;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private int _mapPublications;
    private readonly TransportQueue _queue;

    /// <summary>次に付ける搬送の番号の保存場所（番号を付けるたびに、次の番号を残す）。</summary>
    private readonly ITransportNumberStore _transportNumbers;
    private readonly AgvLedger _agvs = new();

    /// <summary>運べる AGV がいないと知らせた、割り当て待ちの搬送と、そのわけ（わけが変わるか、割り当てるまで、もう知らせない）。</summary>
    private readonly UnassignableNotices _unassignableNoticed = new();

    /// <summary>システムの運転状態がスタートか。組み立ては、起動したらまず停止にする。</summary>
    private volatile bool _running = true;

    /// <inheritdoc />
    public bool IsRunning => _running;

    /// <summary>
    /// 終わった（完了した、取りやめた）搬送を覚えておく件数（既定 1000 件）。遅れて届いた知らせや操作に「もう終わっている」と
    /// 答えるために覚え、これより古いものは忘れる（忘れた搬送は、再起動のあとと同じく、知らない搬送として扱う）。
    /// </summary>
    public int FinishedTransportsKept { get; init; } = 1000;

    /// <summary>終わった搬送（終わった順）。</summary>
    private readonly Queue<TransportId> _finished = new();

    /// <summary>受け渡しが終わらないと知らせるタイマー（搬送ごと。受け渡しを始めるたびに数え直す。番号で古いタイマーを見分ける）。</summary>
    private readonly TransferOverdueTimers _transferTimers;

    private readonly DispatchingNotices _notices;

    /// <summary>タイマーのあとに、ロックの外で呼ぶ後始末（組み立てがつなぐ。イベントを届ける）。</summary>
    private Func<CancellationToken, Task>? _afterBackgroundWork;

    /// <summary>充電の調整（充電ポートを探して向かわせる、空いた充電ポートを回す）。</summary>
    private readonly ChargingCoordinator _charging;

    /// <summary>寄せておく頼みの調整（空の AGV を、受け渡しパネルの手前のパネルへ寄せる）。</summary>
    private readonly ApproachCoordinator _approaches;

    private readonly TimeProvider _timeProvider;

    /// <param name="transportNumbers">次に付ける搬送の番号の保存場所。省略したら、メモリーの中にだけ持つ（再起動すると 1 に戻る）。</param>
    public DispatchingService(ITrafficService traffic, IMapReader mapReader, IEventPublisher publisher, TimeProvider timeProvider, ITransportNumberStore? transportNumbers = null)
    {
        ArgumentNullException.ThrowIfNull(traffic);
        ArgumentNullException.ThrowIfNull(mapReader);
        ArgumentNullException.ThrowIfNull(publisher);
        ArgumentNullException.ThrowIfNull(timeProvider);
        _traffic = traffic;
        _mapReader = mapReader;
        _timeProvider = timeProvider;
        _transportNumbers = transportNumbers ?? new InMemoryTransportNumberStore();
        _queue = new TransportQueue(_transportNumbers.NextTransportNumber());
        _transferTimers = new TransferOverdueTimers(timeProvider);
        _notices = new DispatchingNotices(publisher, timeProvider);
        _charging = new ChargingCoordinator(_agvs, traffic, mapReader, _notices, IsSystemControlled);
        _approaches = new ApproachCoordinator(_agvs, traffic, mapReader, _notices, () => _running);
    }

    /// <summary>受け渡しを始めてから、終わらないと知らせるまでの時間（既定5分）。</summary>
    public TimeSpan TransferOverdueAfter
    {
        get => _transferTimers.After;
        init => _transferTimers.After = value;
    }

    /// <summary>
    /// タイマーの処理（受け渡しが終わらないかの確かめ）で起きた例外を渡す口をつなぐ（組み立てが、ログと画面で知らせる処理を渡す。自動ではやり直さない）。
    /// </summary>
    /// <param name="onFailure">どの処理か（人が読む名前。搬送の一連の流れの ID を含む）と、起きた例外を受け取る。</param>
    public void AttachTimerFailures(Func<string, Exception, Task> onFailure) => _transferTimers.AttachFailures(onFailure);

    /// <summary>
    /// 搬送を受け付けた（待ち行列に入れた）あとの、割り当ての失敗を渡す口をつなぐ（組み立てが、ログと画面（管理者）で知らせる処理を渡す）。
    /// つないでいれば、受け付けた搬送の番号を返し、失敗はこの口へ渡す（呼んだ側が、同じものを2回頼まないように。基本の原則3）。
    /// つないでいなければ、今までどおり例外を返す（握りつぶさない）。
    /// </summary>
    /// <param name="onFailure">どの処理か（人が読む名前。搬送の一連の流れの ID を含む）と、起きた例外を受け取る。</param>
    public void AttachAssignmentFailures(Func<string, Exception, Task> onFailure)
    {
        ArgumentNullException.ThrowIfNull(onFailure);
        _assignmentFailures = onFailure;
    }

    /// <summary>受け付けたあとの割り当ての失敗を渡す口（組み立てがつなぐ）。</summary>
    private Func<string, Exception, Task>? _assignmentFailures;

    /// <summary>
    /// タイマーなど、リクエストの外で状態を変えたあとに呼ぶ後始末をつなぐ（組み立てが、イベントを届ける処理を渡す）。
    /// 受け渡しが終わらないと知らせたら、ロックを外してから呼ぶ。知らせなかったときは呼ばない。
    /// </summary>
    public void AttachAfterBackgroundWork(Func<CancellationToken, Task> afterBackgroundWork)
    {
        ArgumentNullException.ThrowIfNull(afterBackgroundWork);
        _afterBackgroundWork = afterBackgroundWork;
    }

    /// <summary>今走っているタイマーの処理が、すべて終わるまで待つ（テストや、時刻を手で進めるシミュレーションのため）。</summary>
    public Task WhenTimersIdleAsync() => _transferTimers.WhenIdleAsync();

    public void Dispose()
    {
        _transferTimers.Dispose();
        _gate.Dispose();
    }

    // ---- 登録と頼み ----

    /// <summary>
    /// AGV を登録する。キャリアの種類と充電の設定値は、AGV の種類ごとの設定から渡す。
    /// </summary>
    public void RegisterAgv(AgvSerialNumber id, CarrierTypeId carrier, int goChargeBelowPercent, int resumeAtPercent)
    {
        var policy = new ChargingPolicy(goChargeBelowPercent, resumeAtPercent);
        Run(() => _agvs.Register(new AgvDispatch(id, carrier, policy, new AgvCharging(id, policy))));
    }

    /// <summary>
    /// AGV を、配車が動かす AGV から外す（AGV の登録を消すとき）。搬送を割り当てているか、取りやめでものを積んだまま止まっていれば、外さない。
    /// </summary>
    public AgvRemovalResult UnregisterAgv(AgvSerialNumber id) => Run(() => _agvs.Unregister(id));

    /// <summary>取りやめで、ものを積んだまま止まっているか（登録されていなければ false）。</summary>
    public bool IsLoaded(AgvSerialNumber id) => Run(() => _agvs.TryGet(id, out var agv) && agv.Loaded);

    /// <summary>AGV のキャリアの種類を置き換える（AGV の登録を変えたとき）。次の割り当てから効く。</summary>
    public void UpdateCarrier(AgvSerialNumber id, CarrierTypeId carrier) => Run(() => _agvs.Get(id).ChangeCarrier(carrier));

    /// <summary>
    /// AGV の種類の充電の値が変わったので、その AGV の充電の値を置き換える。次の充電残量の知らせから効く。
    /// </summary>
    public void UpdateChargingPolicy(AgvSerialNumber id, int goChargeBelowPercent, int resumeAtPercent)
    {
        var policy = new ChargingPolicy(goChargeBelowPercent, resumeAtPercent);
        Run(() => _agvs.Get(id).ChangePolicy(policy));
    }

    /// <summary>
    /// AGV に割り当てている搬送（中断したものも含む）を、AGV の ID の順に返す（画面に出すため）。
    /// </summary>
    public IReadOnlyList<AgvAssignment> ListAssignments() => Run(() => DispatchingListings.Assignments(_agvs));

    /// <inheritdoc />
    public TransferReadiness TransferReadinessOf(TransportId id) => Run(() => DispatchingListings.ReadinessOf(_agvs, id, _running));

    /// <summary>
    /// 搬送の一覧（待ち行列にあるものと、AGV に割り当てているもの。中断したものも含む）を、搬送の番号の順に返す（画面に出すため）。
    /// 終わった搬送と、取りやめた搬送は出さない。
    /// </summary>
    public IReadOnlyList<TransportListing> ListTransports() => Run(() => DispatchingListings.Transports(_agvs, _queue.Waiting, transport => _queue.IsCrowded(transport)));

    /// <inheritdoc />
    public bool HasTransportWith(string endpoint)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        return Run(() => DispatchingListings.AnyWith(DispatchingListings.Transports(_agvs, _queue.Waiting, transport => _queue.IsCrowded(transport)), endpoint));
    }

    /// <summary>
    /// 搬送を頼む。待ち行列に入れ、割り当てられる AGV がいれば割り当てる。
    /// 待ち行列に入れたあとの割り当てが失敗しても、受け付けたことは成功として返し、失敗は割り当ての失敗の口
    /// （<see cref="AttachAssignmentFailures"/>）へ渡す（ロックを外してから）。待ち行列に残った搬送は、次の機会（AGV が空いた、など）に割り当てる。
    /// </summary>
    /// <exception cref="InvalidOperationException">番号を残せず、受け付けなかったとき（など）。</exception>
    public async Task<TransportId> RequestTransportAsync(TransportOrder order, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(order);
        return (await RequestTransportsAsync([order], cancellationToken).ConfigureAwait(false))[0];
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<TransportId>> RequestTransportsAsync(IReadOnlyList<TransportOrder> orders, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(orders);
        if (orders.Count == 0)
        {
            return [];
        }

        var (ids, failure) = await RunAsync(async () =>
        {
            var transports = Enqueue([.. orders.Select(order => new TransportRequest(
                order.Requester,
                order.CargoRefs,
                new TransferPoint(order.SourcePanel, order.SourceEndpoint),
                new TransferPoint(order.DestinationPanel, order.DestinationEndpoint),
                order.Carrier,
                order.Priority,
                order.NeededBy))]);
            IReadOnlyList<TransportId> accepted = [.. transports.Select(t => t.Id)];

            try
            {
                await AssignWaitingAsync(cancellationToken).ConfigureAwait(false);
                return (accepted, (Exception?)null);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException && _assignmentFailures is not null)
            {
                // 受け付けた搬送は残す（失敗したところまでの状態は戻さない。タイマーの処理の失敗と同じ扱い）
                return (accepted, exception);
            }
        }, cancellationToken).ConfigureAwait(false);

        if (failure is not null && _assignmentFailures is { } onFailure)
        {
            var names = string.Join("、", ids.Select(id => $"transport:{id}"));
            await onFailure($"搬送 {names} を受け付けたあとの AGV の割り当て", failure).ConfigureAwait(false);
        }

        return ids;
    }

    /// <summary>
    /// 頼まれた搬送に番号を付けて、待ち行列に入れる。番号を付ける前に、全部のぶんの次の番号を1回で残す
    /// （残せなければ、例外のまま、どれも受けない。再起動のあとに同じ番号を2度付けないため）。
    /// </summary>
    private IReadOnlyList<Transport> Enqueue(IReadOnlyList<TransportRequest> requests)
    {
        _transportNumbers.SaveNextTransportNumber(_queue.NextId + requests.Count);
        var requestedAt = _timeProvider.GetUtcNow();
        return [.. requests.Select(request => _queue.Add(request, requestedAt))];
    }

    /// <summary>
    /// AGV 自身を搬送元にした搬送を頼む（ものを積んだまま止まっている AGV に、届けるか返すかさせる）。
    /// 待ち行列に入れ、その AGV が割り当てられる状態なら割り当てる。積み込みを飛ばして、搬送先へ向かう。
    /// </summary>
    /// <returns>受け付けたか。その AGV がどこで止まるかわからなければ、搬送元を推測で決めずに断る（何も変えない。基本の原則2）。</returns>
    /// <exception cref="InvalidOperationException">そのものを積んだまま止まっている AGV がいないとき。その AGV を搬送元にした搬送が、すでにあるとき。</exception>
    public Task<AgvTransportRequestResult> RequestTransportFromAgvAsync(AgvTransportOrder order, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(order);
        return RunAsync(async () =>
        {
            if (!_agvs.TryGetCargoHolder(order.LoadedBy, out var holder) || !Agv(holder).Loaded)
            {
                throw new InvalidOperationException($"搬送 {order.LoadedBy} で積んだものを、積んだまま止まっている AGV はいません。");
            }

            // 中断している搬送も、まだその AGV の搬送なので重なりに数える
            if (_queue.All.Any(t => t.Request.FromAgv == holder && t.Stage is not (TransportStage.Completed or TransportStage.Canceled)))
            {
                throw new InvalidOperationException($"{holder} を搬送元にした搬送が、すでにあります。");
            }

            if (_traffic.GetAgv(holder).StopsAt is not KnownAgvPosition { Panel: var here })
            {
                // どこで止まるかわからないので、搬送元（今いるところ）を推測で決めずに断る
                return (AgvTransportRequestResult)new AgvTransportRequestResult.Refused(AgvTransportRefusal.StopPositionUnknown);
            }

            var transport = Enqueue([new TransportRequest(
                order.Requester,
                order.CargoRefs,
                new TransferPoint(here, $"agv:{holder}"),
                new TransferPoint(order.DestinationPanel, order.DestinationEndpoint),
                Agv(holder).Carrier,
                order.Priority,
                order.NeededBy,
                FromAgv: holder,
                CargoRemains: order.CargoRemains,
                LoadedBy: order.LoadedBy)])[0];

            await AssignWaitingAsync(cancellationToken).ConfigureAwait(false);
            return new AgvTransportRequestResult.Requested(transport.Id);
        }, cancellationToken);
    }

    /// <summary>
    /// 割り当て前の搬送を、待ち行列から外して取りやめ、要求元を添えて知らせる（割り当て前の取りやめは、どの入り口からでも、ここを通す）。
    /// </summary>
    private async Task CancelWaitingAsync(Transport transport, CancellationToken cancellationToken)
    {
        var id = transport.Id;
        var requester = transport.Request.Requester;
        _queue.Cancel(id);
        RememberFinished(id);
        await PublishAsync(CorrelationIds.Of("transport", id), m => new TransportCanceledBeforeAssignment(m, id, requester), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 搬送を取りやめる。割り当て前なら待ち行列から外して <see cref="TransportCanceledBeforeAssignment"/> で知らせる。割り当てたあとなら、
    /// 範囲がどの段階でもなら AGV へのコマンドの単位で取りやめ（docs/domain/dispatching.md「搬送の流れ」）、割り当て前だけなら取りやめない。
    /// 運転状態が停止でも受け付ける。
    /// </summary>
    /// <remarks>知らない搬送（忘れた搬送など）なら、遅れて届いた取りやめとして捨てる（<see cref="TransportCancelResult.UnknownTransport"/>）。</remarks>
    public Task<TransportCancelResult> CancelAsync(TransportId id, TransportCancelScope scope, CancellationToken cancellationToken) =>
        RunAsync(async () =>
        {
            if (!_queue.TryGet(id, out var transport))
            {
                await NoticeUnknownTransportAsync(id, UnknownTransportReport.Cancel, cancellationToken).ConfigureAwait(false);
                return TransportCancelResult.UnknownTransport;
            }

            if (transport.Stage == TransportStage.Waiting)
            {
                await CancelWaitingAsync(transport, cancellationToken).ConfigureAwait(false);
                return TransportCancelResult.Canceled;
            }

            switch (scope)
            {
                case TransportCancelScope.BeforeAssignment:
                    return TransportCancelResult.AlreadyAssigned;
                case TransportCancelScope.AnyStage:
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(scope), scope, "知らない、取りやめる範囲です。");
            }

            var outcome = transport.RequestCancel();
            await ExecuteAsync(transport, outcome.Actions, cancellationToken).ConfigureAwait(false);
            return outcome.Result;
        }, cancellationToken);

    /// <summary>
    /// 中断した搬送をやり直す（docs/domain/dispatching.md「中断した搬送のやり直しと取りやめ」）。AGV が動かせる（待機中で、コントロールステータスがオート）ときだけ受け付ける。
    /// </summary>
    /// <exception cref="InvalidOperationException">知らない搬送のとき。</exception>
    public Task<InterruptedTransportResult> RetryInterruptedAsync(TransportId id, CancellationToken cancellationToken) =>
        OnInterruptedAsync(id, (transport, view) => transport.Retry(view.CarrierRaised), cancellationToken);

    /// <summary>
    /// 中断した搬送を取りやめる（docs/domain/dispatching.md「中断した搬送のやり直しと取りやめ」）。AGV が動かせる（待機中で、コントロールステータスがオート）ときだけ受け付ける。
    /// </summary>
    /// <exception cref="InvalidOperationException">知らない搬送のとき。</exception>
    public Task<InterruptedTransportResult> CancelInterruptedAsync(TransportId id, CancellationToken cancellationToken) =>
        OnInterruptedAsync(id, (transport, _) => transport.CancelInterrupted(), cancellationToken);

    private Task<InterruptedTransportResult> OnInterruptedAsync(
        TransportId id, Func<Transport, AgvView, InterruptedTransportOutcome> decide, CancellationToken cancellationToken) =>
        RunAsync(async () =>
        {
            var transport = _queue.TryGet(id, out var found)
                ? found
                : throw new InvalidOperationException($"搬送 {id} はありません。");
            if (transport.Stage != TransportStage.Interrupted)
            {
                return InterruptedTransportResult.NotInterrupted;
            }

            var view = _traffic.GetAgv(transport.AssignedAgv!);
            if (InterruptedReadinessRule.Of(view) != InterruptedReadiness.Ready)
            {
                return InterruptedTransportResult.AgvNotReady;
            }

            var outcome = decide(transport, view);
            await ExecuteAsync(transport, outcome.Actions, cancellationToken).ConfigureAwait(false);
            return outcome.Result;
        }, cancellationToken);

    /// <summary>
    /// 受け渡しの相手が、受け渡しを終えた（消耗品の管理から）。
    /// </summary>
    public Task<TransferCompletionResult> ReportTransferCompletedAsync(TransportId id, CancellationToken cancellationToken) =>
        RunAsync(async () =>
        {
            if (!_queue.TryGet(id, out var transport))
            {
                await NoticeUnknownTransportAsync(id, UnknownTransportReport.TransferCompleted, cancellationToken).ConfigureAwait(false);
                return TransferCompletionResult.UnknownTransport;
            }

            var result = transport.OnTransferCompleted();
            await ApplyAsync(transport, TransportReportKind.TransferCompleted, result, cancellationToken).ConfigureAwait(false);
            return result.Accepted ? TransferCompletionResult.Accepted : TransferCompletionResult.Mismatched;
        }, cancellationToken);

    /// <summary>
    /// 知らない搬送（忘れた搬送など）に、遅れた取りやめや受け渡しの完了が届いたので、捨てる。ログに残すために知らせる（組み立てがログに残し、画面には出さない）。
    /// </summary>
    private Task NoticeUnknownTransportAsync(TransportId id, UnknownTransportReport report, CancellationToken cancellationToken) =>
        PublishAsync(CorrelationIds.Of("transport", id), m => new UnknownTransportReported(m, id, report), cancellationToken);

    /// <summary>
    /// AGV のコントロールステータスを切り替える（交通整理に頼む）。
    /// 搬送を割り当てている AGV は、マニュアル、ロック、切り離しには切り替えない。
    /// オートか割り当て停止に切り替えたら、待っていた充電に向かわせ、割り当てをやり直す。
    /// </summary>
    /// <param name="position">切り離しから切り替えるときに必須の位置。</param>
    /// <returns>切り替えを受け付けたか。位置のパネルをほかの AGV が予約していたら false。</returns>
    /// <exception cref="InvalidOperationException">搬送を割り当てている AGV を、マニュアル、ロック、切り離しに切り替えようとしたとき。交通整理が切り替えを受け付けないとき。</exception>
    public Task<bool> ChangeControlStatusAsync(AgvSerialNumber id, ControlStatus target, PositionReset position, CancellationToken cancellationToken) =>
        ChangeControlStatusAsync(id, target, position, _ => { }, cancellationToken);

    /// <param name="checkPermission">今のコントロールステータスを見て、切り替えてよいか確かめる（だめなら例外にする）。</param>
    public Task<bool> ChangeControlStatusAsync(AgvSerialNumber id, ControlStatus target, PositionReset position, Action<ControlStatus> checkPermission, CancellationToken cancellationToken) =>
        RunAsync(async () =>
        {
            ArgumentNullException.ThrowIfNull(checkPermission);
            var agv = Agv(id);
            if (target is (ControlStatus.Manual or ControlStatus.Locked or ControlStatus.Detached) && agv.Active is not null)
            {
                checkPermission(_traffic.GetAgv(id).Control);
                throw new InvalidOperationException($"{id} は搬送を割り当てているため、{target} に切り替えられません。");
            }

            if (!await _traffic.ChangeControlStatusAsync(id, target, position, checkPermission, cancellationToken).ConfigureAwait(false))
            {
                return false;
            }

            if (target is ControlStatus.Manual or ControlStatus.Locked)
            {
                agv.Charging.OnRouteDiscarded(); // 交通整理が行き先を捨てたので、充電ポートへ向かっていても着かない
            }

            if (target != ControlStatus.Auto)
            {
                // 搬送を割り当てられなくなったので、寄せていたなら、やめる（割り当て停止なら、寄せる先へ走り続けないように止める）
                await _approaches.EndForAgvAsync(id, ApproachEndReason.AgvUnavailable, stop: true, cancellationToken).ConfigureAwait(false);
            }

            await AfterControlChangedAsync(id, cancellationToken).ConfigureAwait(false);
            return true;
        }, cancellationToken);

    /// <summary>コントロールステータスが変わった。システムで動かせるようになったなら、待っていた充電に向かわせ、割り当てをやり直す。</summary>
    private async Task AfterControlChangedAsync(AgvSerialNumber id, CancellationToken cancellationToken)
    {
        RecheckCharging(id);
        if (!IsSystemControlled(id))
        {
            return;
        }

        await _charging.SeekPortIfLookingAsync(id, cancellationToken).ConfigureAwait(false);
        await AssignWaitingAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 充電しているあいだに充電ピンを離れていないかを確かめる（離れていたら「充電ポートを探す」に戻す。向かわせるのは、呼び出す側）。
    /// マニュアル、ロック、切り離しのあいだは確かめず、オートか割り当て停止に戻したときに確かめる（人が動かしている途中のため）。
    /// </summary>
    private void RecheckCharging(AgvSerialNumber id)
    {
        if (_traffic.GetAgv(id).Control.IsSystemControlled())
        {
            Agv(id).Charging.OnRelocated(SituationOf(id));
        }
    }

    /// <summary>システムの判断で動かせる（運転状態がスタートで、AGV がオートか割り当て停止）か。</summary>
    private bool IsSystemControlled(AgvSerialNumber id) => _running && _traffic.GetAgv(id).Control.IsSystemControlled();

    // ---- 運転状態 ----

    /// <summary>
    /// 運転状態をスタートにする。一時停止していた搬送を続きから進め、待ち行列の搬送を割り当て、充電を待っていた AGV を充電ポートへ向かわせる。
    /// <see cref="OperationStarted"/> で知らせる（搬送計画が、不足と回収の判断を1回行う）。すでにスタートなら何もしない。
    /// マップを公開する前、公開している途中、今の版が今の決まりに合わないあいだは、状態を変えずに断る。
    /// </summary>
    public Task<OperationStartResult> StartAsync(CancellationToken cancellationToken)
    {
        // 公開中に届いた要求を待ち行列に残さない。入場待ちの間に公開が始まった場合も中で確かめる。
        if (Volatile.Read(ref _mapPublications) != 0)
        {
            return Task.FromResult(OperationStartResult.MapPublishing);
        }

        return RunAsync(async () =>
        {
            if (Volatile.Read(ref _mapPublications) != 0)
            {
                return OperationStartResult.MapPublishing;
            }

            if (_running)
            {
                return OperationStartResult.Accepted;
            }

            // マップを公開する前は、状態を変えずに断る（公開するのを待つ）
            if (_mapReader.Current is not PublishedMap)
            {
                return OperationStartResult.MapNotPublished;
            }

            // 今の版が、今の検証の決まりに合わないあいだは、動かさない（人が直して公開し直すのを待つ。基本の原則2）
            if (_mapReader.CurrentProblems.Count > 0)
            {
                return OperationStartResult.MapNeedsRepublish;
            }

            // 交通整理を呼んで済んでから、書き換える（呼べなければ、例外のまま停止のまま。docs/domain/system.md「状態を変える処理の順番」）
            await _traffic.SetEvacuationEnabledAsync(true, cancellationToken).ConfigureAwait(false);
            _running = true;
            foreach (var transport in _agvs.All.Select(agv => agv.Active).OfType<Transport>().ToArray())
            {
                await ExecuteAsync(transport, TransportResumption.Resume(transport, PauseReason.OperationStopped), cancellationToken).ConfigureAwait(false);
            }

            foreach (var agv in _agvs.All.ToArray())
            {
                RecheckCharging(agv.Id); // 停止のあいだに公開したマップで、充電ピンがなくなったかもしれない
            }

            await AssignWaitingAsync(cancellationToken).ConfigureAwait(false);
            await _charging.SeekPortsForAllLookingAsync(cancellationToken).ConfigureAwait(false);
            await PublishAsync("operation", m => new OperationStarted(m), cancellationToken).ConfigureAwait(false);
            return OperationStartResult.Accepted;
        }, cancellationToken);
    }

    /// <summary>停止中だけ公開処理を実行し、その間のスタートを断る。公開中の交通整理や通知の処理に配車のロックを持ち越さない。</summary>
    public async Task<T> PublishMapWhileStoppedAsync<T>(Func<Task<T>> publish, T runningResult, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(publish);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_running) return runningResult;
            Interlocked.Increment(ref _mapPublications);
        }
        finally
        {
            _gate.Release();
        }

        try
        {
            return await publish().ConfigureAwait(false);
        }
        finally
        {
            Interlocked.Decrement(ref _mapPublications);
        }
    }

    /// <summary>
    /// 運転状態を停止にする。新しい割り当て、充電に向かわせること、通り道を塞いでいる AGV をどかすことをやめ、
    /// 割り当てている搬送は一時停止する（次のコマンドを出さない）。通路にいる AGV は、待機パネルへ動かして止める。すでに停止なら何もしない。
    /// </summary>
    public Task StopAsync(CancellationToken cancellationToken) =>
        RunAsync(async () =>
        {
            if (!_running)
            {
                return false;
            }

            // 交通整理を呼んで済んでから、書き換える（呼べなければ、例外のままスタートのまま）
            await _traffic.SetEvacuationEnabledAsync(false, cancellationToken).ConfigureAwait(false);
            _running = false;
            await _approaches.EndAllAsync(ApproachEndReason.OperationStopped, cancellationToken).ConfigureAwait(false); // 停止のあいだは寄せない。AGV は、下の決まりで止める
            foreach (var transport in _agvs.All.Select(agv => agv.Active).OfType<Transport>())
            {
                transport.Pause(PauseReason.OperationStopped);
            }

            await ParkAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }, cancellationToken);

    /// <summary>
    /// 通路にいる、システムが動かす AGV を、待機パネルへ動かして止める（docs/domain/dispatching.md「スタートから停止にしたとき」）。
    /// 充電ピンのある待機パネル、一番近い待機パネル、一番近い受け渡しパネルの順に選び、どれも空いていなければその場で止めて知らせる。
    /// 取り合うときは、充電残量が少ない AGV（わからなければ最後）、同じなら空いている候補に近い AGV から決める。
    /// </summary>
    private async Task ParkAsync(CancellationToken cancellationToken)
    {
        if (_mapReader.Current is not PublishedMap { Snapshot: var map })
        {
            return; // マップがなければ、AGV もマップの上にいない
        }

        // 止める先の決め方は ParkingPlanner（Domain）。ここは、交通整理に聞くことと、動かすことを受け持つ
        var views = _agvs.All.ToDictionary(agv => agv.Id, agv => _traffic.GetAgv(agv.Id));
        var taken = ParkingPlanner.TakenBy(_agvs.All.Select(agv => (agv, views[agv.Id])));
        var corridor = ParkingPlanner.CorridorOf(map);

        // 通路で緊急停止中の AGV は、待機パネルへ向かわせず、アラームクリアのあとも続きを走らないように、その場を行き先にしておく
        foreach (var id in _agvs.All.Where(agv => ParkingPlanner.IsStoppedInCorridor(agv, views[agv.Id], corridor)).Select(agv => agv.Id).ToArray())
        {
            await ParkAtAsync(id, ((KnownAgvPosition)views[id].StopsAt).Panel, cancellationToken).ConfigureAwait(false);
        }

        var parking = _agvs.All.Where(agv => ParkingPlanner.ShouldPark(agv, views[agv.Id], corridor)).ToArray();
        var spots = ParkingPlanner.SpotsOf(map);

        bool IsFree(AgvSerialNumber id, PanelId panel) => !taken.Contains(panel) && !_traffic.IsReservedByOther(panel, id);
        TimeSpan? Cost(AgvSerialNumber id, PanelId panel) => CostOf(_traffic.EstimateMoveCost(id, panel));

        var ordered = ParkingPlanner.Order(parking, id => ParkingPlanner.Nearest(spots.All, panel => IsFree(id, panel), panel => Cost(id, panel))?.Cost);
        foreach (var id in ordered)
        {
            if (ParkingPlanner.Choose(spots, panel => IsFree(id, panel), panel => Cost(id, panel)) is { } spot)
            {
                taken.Add(spot);
                var parked = await ParkAtAsync(id, spot, cancellationToken).ConfigureAwait(false);
                if (parked == MoveResult.NotSystemControlled)
                {
                    // マニュアルなどに切り替わった（入れ違い）。システムの判断では動かせないので、その場で止めようともしない。わけを残す
                    taken.Remove(spot);
                    await PublishAsync(CorrelationIds.Of("park", id), m => new AgvMoveRefused(m, id, spot, _traffic.GetAgv(id).Control), cancellationToken).ConfigureAwait(false);
                    continue;
                }

                if (parked != MoveResult.NoRoute)
                {
                    continue;
                }

                taken.Remove(spot); // 経路がなくて向かわないので、ほかの AGV が使える
            }

            // どこも空いていないか、止める先への経路がない：止まれる最初の位置で止めて、知らせる
            var stopsAt = ((KnownAgvPosition)views[id].StopsAt).Panel;
            await ParkAtAsync(id, stopsAt, cancellationToken).ConfigureAwait(false);
            await PublishAsync(CorrelationIds.Of("park", id), m => new NoParkingSpace(m, id), cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 停止にしたので、AGV を止める先へ動かす。搬送があれば、そこに着いた知らせを段階と合わないとしないように、止める先を覚えさせる。
    /// </summary>
    /// <returns>交通整理の移動の結果。</returns>
    private async Task<MoveResult> ParkAtAsync(AgvSerialNumber id, PanelId spot, CancellationToken cancellationToken)
    {
        Agv(id).Active?.ParkAt(spot);
        return await _traffic.MoveAgvAsync(id, spot, MoveDeadline.None, CorrelationIds.Of("park", id), cancellationToken).ConfigureAwait(false);
    }

    // ---- 交通整理からのイベント（購読者から呼ぶ） ----

    internal Task OnAgvArrivedAsync(AgvArrived arrived, CancellationToken cancellationToken) =>
        RunAsync(async () =>
        {
            var agv = Agv(arrived.Agv);
            if (agv.Active is { } transport)
            {
                await ApplyAsync(transport, TransportReportKind.Arrived, transport.OnArrived(arrived.Panel), cancellationToken).ConfigureAwait(false);
            }
            else
            {
                _approaches.OnArrived(arrived.Agv, arrived.Panel); // 寄せる先に着いたなら、寄せ終えた
                if (agv.Charging.OnArrived(arrived.Panel) == ChargingDecision.Recovered)
                {
                    await AssignWaitingAsync(cancellationToken).ConfigureAwait(false);
                }
            }

            return true;
        }, cancellationToken);

    internal Task OnCarrierLoweredAsync(CarrierLowered lowered, CancellationToken cancellationToken) =>
        OnTransportEventAsync(lowered.Agv, TransportReportKind.CarrierLowered, transport => transport.OnCarrierLowered(), cancellationToken);

    internal Task OnCarrierRaisedAsync(CarrierRaised raised, CancellationToken cancellationToken) =>
        OnTransportEventAsync(raised.Agv, TransportReportKind.CarrierRaised, transport => transport.OnCarrierRaised(), cancellationToken);

    internal Task OnAgvStoppedAsync(AgvStopped stopped, CancellationToken cancellationToken) =>
        RunAsync(() =>
        {
            Agv(stopped.Agv).Active?.Pause(PauseReason.AgvStopped);
            return Task.FromResult(true);
        }, cancellationToken);

    internal Task OnAgvResumedAsync(AgvResumed resumed, CancellationToken cancellationToken) =>
        RunAsync(async () =>
        {
            if (Agv(resumed.Agv).Active is { } transport)
            {
                await ExecuteAsync(transport, TransportResumption.Resume(transport, PauseReason.AgvStopped), cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await AssignWaitingAsync(cancellationToken).ConfigureAwait(false); // AGV が空いた
            }

            return true;
        }, cancellationToken);

    internal Task OnAgvFaultedAsync(AgvFaulted faulted, CancellationToken cancellationToken) =>
        RunAsync(async () =>
        {
            var agv = Agv(faulted.Agv);
            agv.Charging.OnFaulted();
            await _approaches.EndForAgvAsync(faulted.Agv, ApproachEndReason.AgvUnavailable, stop: false, cancellationToken).ConfigureAwait(false); // 交通整理が行き先を捨てている
            if (agv.Active is { } transport)
            {
                await ExecuteAsync(transport, transport.Interrupt(), cancellationToken).ConfigureAwait(false);
            }

            return true;
        }, cancellationToken);

    /// <summary>
    /// 通信が切れているおそれのあった AGV から、また GET か通知が来た（交通整理から）。割り当ての候補に戻ったので、待っている搬送を割り当て直す
    /// （docs/domain/traffic.md「AGV との通信」）。
    /// </summary>
    internal Task OnAgvContactRestoredAsync(AgvContactRestored restored, CancellationToken cancellationToken) =>
        RunAsync(async () =>
        {
            ArgumentNullException.ThrowIfNull(restored);
            await AssignWaitingAsync(cancellationToken).ConfigureAwait(false); // AGV が候補に戻った
            return true;
        }, cancellationToken);

    /// <summary>
    /// 位置リセットが済んだ。交通整理は位置リセットで緊急停止も解いているので、搬送の一時停止（緊急停止のわけ）を外す
    /// （中断していればコマンドは出さない。やり直したあとなら、出さずにおいた続きを出す）。
    /// キャリアの上げ下げの途中だったら（緊急停止したかどうかによらず）、交通整理が位置リセットで上げ下げを捨てたので、受け渡しの途中で中断した搬送にする。
    /// </summary>
    internal Task OnAgvPositionResetCompletedAsync(AgvPositionResetCompleted reset, CancellationToken cancellationToken) =>
        RunAsync(async () =>
        {
            if (Agv(reset.Agv).Active is { } transport)
            {
                await ExecuteAsync(transport, transport.OnCarrierCommandDiscarded(), cancellationToken).ConfigureAwait(false);
                if (transport.IsPausedBy(PauseReason.AgvStopped))
                {
                    await ExecuteAsync(transport, TransportResumption.Resume(transport, PauseReason.AgvStopped), cancellationToken).ConfigureAwait(false);
                }
            }

            RecheckCharging(reset.Agv);
            if (Agv(reset.Agv).Charging.State == ChargingState.SeekingPort)
            {
                await _charging.SeekPortAsync(reset.Agv, cancellationToken).ConfigureAwait(false);
            }

            await AssignWaitingAsync(cancellationToken).ConfigureAwait(false); // AGV が空いた
            return true;
        }, cancellationToken);

    /// <summary>
    /// 充電ポートが空いた。行ける充電ポートがなくて待っている AGV に、もう一度探させる。
    /// 充電残量が少ない AGV から、同じなら空いた充電ポートに近い AGV から探させる。停止中は何もしない（スタートしたときに探させる）。
    /// </summary>
    internal Task OnChargingPortReleasedAsync(ChargingPortReleased released, CancellationToken cancellationToken) =>
        RunAsync(async () =>
        {
            await _charging.OnPortReleasedAsync(released.Panel, cancellationToken).ConfigureAwait(false);
            return true;
        }, cancellationToken);

    internal Task OnAgvBatteryChangedAsync(AgvBatteryChanged changed, CancellationToken cancellationToken) =>
        RunAsync(async () =>
        {
            var agv = Agv(changed.Agv);
            var wasUnknown = agv.Charging.BatteryPercent is null;
            var decision = agv.Charging.OnBatteryChanged(changed.Percent, SituationOf(changed.Agv));
            await OnChargingDecisionAsync(changed.Agv, decision, cancellationToken).ConfigureAwait(false);
            if (wasUnknown && decision != ChargingDecision.Recovered)
            {
                // 充電残量がわかったので、割り当ての候補になる（わかるまでは、割り当てていない）
                await AssignWaitingAsync(cancellationToken).ConfigureAwait(false);
            }

            return true;
        }, cancellationToken);

    // ---- 内部 ----

    private Task<bool> OnTransportEventAsync(AgvSerialNumber id, TransportReportKind report, Func<Transport, TransportEventResult> handle, CancellationToken cancellationToken) =>
        RunAsync(async () =>
        {
            if (Agv(id).Active is { } transport)
            {
                await ApplyAsync(transport, report, handle(transport), cancellationToken).ConfigureAwait(false);
            }

            return true;
        }, cancellationToken);

    /// <summary>
    /// 知らせを受けた結果を行う。段階と合わない知らせだったら（状態は変えていない）、そのことを知らせる。
    /// </summary>
    private async Task ApplyAsync(Transport transport, TransportReportKind report, TransportEventResult result, CancellationToken cancellationToken)
    {
        await ExecuteAsync(transport, result.Actions, cancellationToken).ConfigureAwait(false);
        if (!result.Accepted)
        {
            await PublishAsync(
                CorrelationIds.Of("transport", transport.Id),
                m => new TransportReportMismatched(m, transport.Id, transport.Request.Requester, report),
                cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 搬送の状態遷移が返した、頼むことと知らせることを行う。
    /// </summary>
    /// <param name="firstMoveForTransport">
    /// 最初の動作（AGV を動かす）で、搬送があることも交通整理に知らせるか（割り当てたときに、知らせと移動を1回で頼む）。
    /// </param>
    private async Task ExecuteAsync(Transport transport, IReadOnlyList<TransportAction> actions, CancellationToken cancellationToken, bool firstMoveForTransport = false)
    {
        var correlationId = CorrelationIds.Of("transport", transport.Id);
        var request = transport.Request;
        var first = true;
        foreach (var action in actions)
        {
            var forTransport = first && firstMoveForTransport;
            first = false;
            switch (action)
            {
                case MoveAgv move:
                    var result = forTransport
                        ? await _traffic.MoveAgvForTransportAsync(move.Agv, move.To, MoveDeadline.At(request.NeededBy), correlationId, cancellationToken).ConfigureAwait(false)
                        : await _traffic.MoveAgvAsync(move.Agv, move.To, MoveDeadline.At(request.NeededBy), correlationId, cancellationToken).ConfigureAwait(false);
                    switch (result)
                    {
                        case MoveResult.Started:
                        case MoveResult.AlreadyThere:
                            break;
                        case MoveResult.Waiting:
                            await PublishAsync(correlationId, m => new MoveBlocked(m, move.Agv, move.To), cancellationToken).ConfigureAwait(false);
                            break;
                        case MoveResult.NoRoute:
                            await ExecuteAsync(transport, transport.Interrupt(), cancellationToken).ConfigureAwait(false);
                            return;
                        case MoveResult.NotSystemControlled:
                            // 割り当てたあと、マニュアルなどに切り替わった（入れ違い）。経路がないときと同じく中断し、わけを残す
                            await PublishAsync(correlationId, m => new AgvMoveRefused(m, move.Agv, move.To, _traffic.GetAgv(move.Agv).Control), cancellationToken).ConfigureAwait(false);
                            await ExecuteAsync(transport, transport.Interrupt(), cancellationToken).ConfigureAwait(false);
                            return;
                        default:
                            throw new InvalidOperationException($"知らない移動の結果です：{result}");
                    }

                    break;

                case LowerCarrier lower:
                    await _traffic.LowerCarrierAsync(lower.Agv, correlationId, cancellationToken).ConfigureAwait(false);
                    break;

                case RaiseCarrier raise:
                    await _traffic.RaiseCarrierAsync(raise.Agv, correlationId, cancellationToken).ConfigureAwait(false);
                    break;

                case RequestTransferPermission permission:
                    _transferTimers.Start(transport, permission, OnTransferOverdueAsync); // 受け渡しを始めた。決めた時間を過ぎても同じ段階のままなら、知らせる
                    await PublishAsync(correlationId, m => new TransferPermissionRequested(m, permission.Transport, request.Requester, request.CargoRefs, permission.At.Endpoint, permission.Side), cancellationToken).ConfigureAwait(false);
                    break;

                case NotifyCompleted completed:
                    RememberFinished(completed.Transport);
                    await PublishAsync(correlationId, m => new TransportCompleted(m, completed.Transport, request.Requester), cancellationToken).ConfigureAwait(false);
                    // 降ろした（一部だけなら、まだ積んだまま。積んだまま止まった AGV として覚え、運び出す搬送の相手にできる）
                    await OnTransportFinishedAsync(transport, transport.AssignedAgv!, stillLoaded: request.CargoRemains, cancellationToken).ConfigureAwait(false);
                    break;

                case StopAgv stop:
                    await _traffic.StopAgvAsync(stop.Agv, correlationId, cancellationToken).ConfigureAwait(false);
                    break;

                case NotifyCanceled canceled:
                    RememberFinished(canceled.Transport);
                    await PublishAsync(correlationId, m => new TransportCanceled(m, canceled.Transport, request.Requester, canceled.Agv, canceled.Loaded, canceled.CargoLost), cancellationToken).ConfigureAwait(false);
                    // 積んだままなら、積んだまま止まった AGV として覚える。積んでいなければ、その AGV を指す覚えを消す
                    await OnTransportFinishedAsync(transport, canceled.Agv, stillLoaded: canceled.Loaded, cancellationToken).ConfigureAwait(false);
                    break;

                case NotifyInterrupted interrupted:
                    await PublishAsync(correlationId, m => new TransportInterrupted(m, interrupted.Transport, request.Requester), cancellationToken).ConfigureAwait(false);
                    break;

                default:
                    throw new InvalidOperationException($"未知の頼みです：{action.GetType().Name}");
            }
        }
    }

    /// <summary>搬送が終わった（ロックの中で呼ぶ）。決めた件数より古い、終わった搬送を忘れる。</summary>
    private void RememberFinished(TransportId id)
    {
        _finished.Enqueue(id);
        while (_finished.Count > FinishedTransportsKept)
        {
            var old = _finished.Dequeue();
            _queue.Forget(old);
            _unassignableNoticed.Forget(old);
        }
    }

    /// <summary>
    /// 決めた時間が過ぎた。まだその受け渡しの段階のままなら、1回知らせ（そのまま待つ）、ロックを外してから、組み立てがつないだ後始末（イベントを届ける）を呼ぶ。
    /// </summary>
    private async Task OnTransferOverdueAsync(TransferOverdueTicket ticket)
    {
        if (await NoticeTransferOverdueAsync(ticket).ConfigureAwait(false) && _afterBackgroundWork is { } afterBackgroundWork)
        {
            await afterBackgroundWork(CancellationToken.None).ConfigureAwait(false);
        }
    }

    /// <summary>まだその受け渡しの段階のままなら、1回知らせる（ロックの中で）。知らせたら true。</summary>
    private Task<bool> NoticeTransferOverdueAsync(TransferOverdueTicket ticket) =>
        RunAsync(async () =>
        {
            if (!_transferTimers.TryEnd(ticket))
            {
                return false; // もう数え直したか、片づけた
            }

            var id = ticket.Transport;
            if (!_queue.TryGet(id, out var transport) || transport.Stage != ticket.Stage || transport.AssignedAgv is not { } agv)
            {
                return false; // 受け渡しを終えたか、取りやめた
            }

            var permission = ticket.Permission;
            await PublishAsync(
                CorrelationIds.Of("transport", id),
                m => new TransferOverdue(m, id, transport.Request.Requester, agv, permission.At.Endpoint, permission.Side, TransferOverdueAfter),
                CancellationToken.None).ConfigureAwait(false);
            return true;
        }, CancellationToken.None);

    /// <summary>
    /// 搬送を終えた。まだ積んでいれば積んだまま止まった AGV として覚え、積んでいなければその AGV を指す覚えを消す。
    /// 充電を待っていたなら充電に向かわせ、割り当てをやり直す。
    /// </summary>
    private async Task OnTransportFinishedAsync(Transport transport, AgvSerialNumber id, bool stillLoaded, CancellationToken cancellationToken)
    {
        var agv = Agv(id);
        // AGV 自身が搬送元の搬送なら、最初に積んだ搬送のまま覚える
        _agvs.FinishTransport(id, transport.Request.LoadedBy ?? transport.Id, stillLoaded);
        await _traffic.SetHasTransportAsync(id, false, cancellationToken).ConfigureAwait(false); // 搬送がなくなったので、通り道を塞いでいたら、どかしてよい
        var decision = agv.Charging.OnTransportFinished(SituationOf(id));
        await OnChargingDecisionAsync(id, decision, cancellationToken).ConfigureAwait(false);
        await AssignWaitingAsync(cancellationToken).ConfigureAwait(false); // AGV が空いた
    }

    /// <summary>
    /// 充電の判断に従う。充電ポートを探すなら探させ、回復したなら割り当てをやり直す。
    /// ものを積んだまま止まった AGV が充電を始めたら、積んだまま充電を待つことを知らせる（待ちはじめに1回）。
    /// </summary>
    private async Task OnChargingDecisionAsync(AgvSerialNumber id, ChargingDecision decision, CancellationToken cancellationToken)
    {
        if (Agv(id).StartsChargingWhileLoaded(decision))
        {
            await PublishAsync(CorrelationIds.Of("charge", id), m => new LoadedAgvWaitingForCharge(m, id), cancellationToken).ConfigureAwait(false);
        }

        if (decision is ChargingDecision.FindPort or ChargingDecision.ChargeInPlace)
        {
            // 充電が要る AGV は寄せない。寄せている途中なら止める（行ける充電ポートがなくても、寄せる先へ走り続けない）
            await _approaches.EndForAgvAsync(id, ApproachEndReason.Charging, stop: true, cancellationToken).ConfigureAwait(false);
        }

        switch (decision)
        {
            case ChargingDecision.None:
            case ChargingDecision.ChargeInPlace:
                break;
            case ChargingDecision.FindPort:
                await _charging.SeekPortAsync(id, cancellationToken).ConfigureAwait(false);
                break;
            case ChargingDecision.Recovered:
                await AssignWaitingAsync(cancellationToken).ConfigureAwait(false);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(decision), decision, "知らない充電の判断です。");
        }
    }

    /// <summary>
    /// 割り当て待ちの搬送に、割り当てられる AGV を割り当てる。
    /// </summary>
    private async Task AssignWaitingAsync(CancellationToken cancellationToken)
    {
        if (!_running)
        {
            return; // 停止中は割り当てない（スタートしたら割り当てる）
        }

        // AGV 自身が搬送元の搬送で、その AGV がもう積んでいなければ、割り当てずに取りやめて知らせる
        foreach (var unheld in _queue.CancelUnheld(_agvs.StillHolds))
        {
            RememberFinished(unheld.Id);
            var request = unheld.Request;
            await PublishAsync(
                CorrelationIds.Of("transport", unheld.Id),
                m => new TransportCanceled(m, unheld.Id, request.Requester, request.FromAgv!, Loaded: false, CargoLost: false),
                cancellationToken).ConfigureAwait(false);
        }

        // 寄せている AGV は、走っている途中でも、割り当ての候補のままにする（先回りは、いつでも搬送に譲る）
        await _approaches.EndLostAsync(cancellationToken).ConfigureAwait(false);
        var candidates = _agvs.All.Select(agv => agv.CandidateFrom(_traffic.GetAgv(agv.Id), _approaches.IsOnTheWay(agv.Id))).OfType<AgvCandidate>().ToArray();
        var specialPanels = CurrentMap().Panels.Where(p => p.Type == PanelType.SpecialTransfer).Select(p => p.Id).ToHashSet();
        // 求めた移動コスト（向きも含む）は覚えておき、運べない理由の判断にも使う（同じ経路を2度探さない）
        var estimated = new Dictionary<(AgvSerialNumber Agv, PanelId Source), TimeSpan?>();
        TimeSpan? Estimate(AgvCandidate candidate, PanelId source)
        {
            if (!estimated.TryGetValue((candidate.Id, source), out var cost))
            {
                cost = CostOf(_traffic.EstimateMoveCost(candidate.Id, source));
                estimated[(candidate.Id, source)] = cost;
            }

            return cost;
        }

        var active = _agvs.Assigned.ToDictionary(agv => agv.Id, agv => agv.Active!);
        var assignments = _queue.AssignWaiting(candidates, Estimate, specialPanels.Contains, active);

        foreach (var assignment in assignments)
        {
            var agv = assignment.Transport.AssignedAgv!;
            var to = assignment.Transport.Id;
            var requester = assignment.Transport.Request.Requester;
            var requestedAt = assignment.Transport.RequestedAt;
            Agv(agv).Assign(assignment.Transport, assignment.Released);
            // 寄せていた AGV なら、寄せは終わり（行き先は、このあと搬送が決め直すので、止めない）
            await _approaches.EndForAgvAsync(agv, ApproachEndReason.TakenByTransport, stop: false, cancellationToken).ConfigureAwait(false);
            // 搬送のある AGV を、交通整理が「行き先のない AGV」としてどかさないように、動かす前に知らせる（着いてからキャリアを下げるまでの間など）。
            // 最初にその AGV を動かすなら、動かすときに一緒に知らせる（全台の経路の計画を、知らせと移動で2回立て直さないため）
            var movesFirst = assignment.Actions.Count > 0 && assignment.Actions[0] is MoveAgv { Agv: var mover } && mover == agv;
            if (!movesFirst)
            {
                await _traffic.SetHasTransportAsync(agv, true, cancellationToken).ConfigureAwait(false);
            }

            if (assignment.Released is { } released)
            {
                await PublishAsync(CorrelationIds.Of("transport", to), m => new TransportReassigned(m, agv, released.Id, to), cancellationToken).ConfigureAwait(false);
            }

            // 割り当てたことを、頼んだ側へ知らせる（このあとの、受け渡しの許可などの知らせより先に）
            await PublishAsync(CorrelationIds.Of("transport", to), m => new TransportAssigned(m, to, requester, agv, requestedAt), cancellationToken).ConfigureAwait(false);

            await ExecuteAsync(assignment.Transport, assignment.Actions, cancellationToken, firstMoveForTransport: movesFirst).ConfigureAwait(false);
        }

        await NoticeUnassignableAsync(specialPanels, estimated, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// まだ割り当て待ちの搬送のうち、運べる AGV がいないものを、待ちはじめに1回知らせる（わけが変わったら、また知らせる）。
    /// AGV 自身が搬送元の搬送（積んだまま止まった AGV）は、その AGV を待つだけなので、ここでは扱わない。
    /// 割り当てで移動コストを求めた AGV と搬送元は、その結果（向きも含む）で行けるかを決める。求めていなければ、マップのつながりだけで決める。
    /// </summary>
    private async Task NoticeUnassignableAsync(
        HashSet<PanelId> specialPanels, Dictionary<(AgvSerialNumber Agv, PanelId Source), TimeSpan?> estimated, CancellationToken cancellationToken)
    {
        var map = CurrentMap();
        var waiting = _queue.Waiting.Where(t => t.Request.FromAgv is null).ToArray();
        _unassignableNoticed.KeepOnly(waiting.Select(t => t.Id)); // ほかは、割り当てたか、取りやめた

        if (waiting.Length == 0)
        {
            return;
        }

        // AGV ごとに、行けるパネルを1回だけ求める（搬送ごと・AGV ごとに経路を探し直さない。台数が多いと重くなるため）
        var fleet = _agvs.All.Select(agv => agv.Id).Select(id =>
        {
            var view = _traffic.GetAgv(id);
            var reachable = view.StopsAt is KnownAgvPosition at ? PathDistance.ReachableFrom(map, at.Panel, view.CanTravelSpecialTransfer) : null;
            return (Id: id, Carrier: Agv(id).Carrier, Controlled: IsSystemControlled(id), view.CanTravelSpecialTransfer, Reachable: reachable);
        }).ToArray();
        foreach (var transport in waiting)
        {
            var source = transport.Request.Source.Panel;
            var request = AssignmentRequest.For(transport.Request, specialPanels.Contains);
            var agvs = fleet.Select(agv => new AgvReach(
                agv.Id,
                agv.Carrier,
                agv.Controlled,
                agv.CanTravelSpecialTransfer,
                Unassignable.ReachOf(agv.Reachable, source, estimated.TryGetValue((agv.Id, source), out var cost) ? cost is not null : null)));
            var waitingFor = Unassignable.Of(request, agvs);
            if (_unassignableNoticed.ShouldNotify(transport.Id, waitingFor) && waitingFor is WaitingFor.NoCapableAgv { Reason: var reason })
            {
                await PublishAsync(
                    CorrelationIds.Of("transport", transport.Id),
                    m => new TransportUnassignable(m, transport.Id, transport.Request.Requester, reason, transport.Request.Carrier, source),
                    cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// 充電の判断に使う AGV の様子（充電ピンのあるパネルにいるか、搬送の途中か）。
    /// </summary>
    private AgvSituation SituationOf(AgvSerialNumber id) => Agv(id).SituationOn(_traffic.GetAgv(id), CurrentMap());

    private Task PublishAsync(string correlationId, Func<EventMetadata, IIntegrationEvent> create, CancellationToken cancellationToken) =>
        _notices.PublishAsync(correlationId, create, cancellationToken);

    /// <summary>同期の入り口。非同期の入り口（<see cref="RunAsync{T}"/>）と同じロックを取って行う。</summary>
    private T Run<T>(Func<T> action)
    {
        _gate.Wait();
        try
        {
            return action();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc cref="Run{T}(Func{T})"/>
    private void Run(Action action) => Run(() =>
    {
        action();
        return true;
    });

    private async Task<T> RunAsync<T>(Func<Task<T>> action, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await action().ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<TravelDistance> EstimateDistanceAsync(DistanceStart from, PanelId destination, CancellationToken cancellationToken) =>
        (await EstimateDistancesAsync([new DistanceRequest(from, destination)], cancellationToken).ConfigureAwait(false))[0];

    /// <inheritdoc />
    public Task<IReadOnlyList<TravelDistance>> EstimateDistancesAsync(IReadOnlyList<DistanceRequest> queries, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(queries);
        return RunAsync(() =>
        {
            if (_mapReader.Current is not PublishedMap { Snapshot: var map })
            {
                return Task.FromResult<IReadOnlyList<TravelDistance>>([.. queries.Select(_ => TravelDistance.Unreachable)]);
            }

            // 始まりごとに1回だけ経路を調べる。キャリアを付けた AGV が特殊消耗品受け渡しパネルを走れるかも、キャリアごとに1回だけ交通整理に聞く
            var specialTravel = new Dictionary<CarrierTypeId, bool>();
            var byStart = queries
                .GroupBy(q => q.From)
                .ToDictionary(
                    group => group.Key,
                    group => StartOf(group.Key, specialTravel) is ({ } start, var canTravelSpecialTransfer)
                        ? PathDistance.ShortestTo(map, start, [.. group.Select(q => q.To)], canTravelSpecialTransfer)
                        : null);
            return Task.FromResult<IReadOnlyList<TravelDistance>>([.. queries.Select(q =>
                byStart[q.From]?[q.To] is { } mm ? TravelDistance.Of(mm) : TravelDistance.Unreachable)]);
        }, cancellationToken);
    }

    /// <summary>距離を測り始めるパネルと、特殊消耗品受け渡しパネルを走れるか（ロックの中で呼ぶ）。始まりがわからなければ、パネルは null。</summary>
    /// <param name="specialTravel">キャリアごとの、付けている AGV の中に特殊消耗品受け渡しパネルを走れるものがあるか（聞いたものを覚える）。</param>
    private (PanelId? Start, bool CanTravelSpecialTransfer) StartOf(DistanceStart from, Dictionary<CarrierTypeId, bool> specialTravel) => from switch
    {
        DistanceFromPanel panel => (panel.Panel, CanTravelSpecialTransfer(panel.Carrier, specialTravel)),
        DistanceFromAgvHolding holding when _agvs.TryGetCargoHolder(holding.LoadedBy, out var holder)
            && _traffic.GetAgv(holder) is { StopsAt: KnownAgvPosition stopsAt } view => (stopsAt.Panel, view.CanTravelSpecialTransfer),
        DistanceFromAgvHolding => (null, false),
        _ => throw new ArgumentOutOfRangeException(nameof(from), from, "知らない始まりです。"),
    };

    private bool CanTravelSpecialTransfer(CarrierTypeId carrier, Dictionary<CarrierTypeId, bool> known)
    {
        if (!known.TryGetValue(carrier, out var can))
        {
            can = _agvs.All.Where(agv => agv.Carrier == carrier).Any(agv => _traffic.GetAgv(agv.Id).CanTravelSpecialTransfer);
            known[carrier] = can;
        }

        return can;
    }

    // ---- 寄せておく頼み（先回り） ----

    /// <inheritdoc />
    public Task<ApproachEstimate> EstimateApproachAsync(ApproachOrder order, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(order);
        return RunAsync(() => _approaches.EstimateAsync(order, cancellationToken), cancellationToken);
    }

    /// <inheritdoc />
    public Task<ApproachRequestResult> RequestApproachAsync(ApproachOrder order, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(order);
        return RunAsync(() => _approaches.RequestAsync(order, cancellationToken), cancellationToken);
    }

    /// <inheritdoc />
    public Task<ApproachCancelResult> CancelApproachAsync(ApproachId approach, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(approach);
        return RunAsync(() => _approaches.CancelAsync(approach, cancellationToken), cancellationToken);
    }

    private MapSnapshot CurrentMap() => DispatchingQueries.CurrentMap(_mapReader);

    private AgvDispatch Agv(AgvSerialNumber id) => _agvs.Get(id);

    private static TimeSpan? CostOf(MoveEstimate estimate) => DispatchingQueries.CostOf(estimate);
}
