using FlowHub.BuildingBlocks;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Dispatching.Domain;
using FlowHub.Map;
using FlowHub.Map.Contracts;
using FlowHub.Routing;
using FlowHub.Routing.Contracts;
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
public sealed class DispatchingService(
    ITrafficService traffic,
    IMapStore mapStore,
    IEventPublisher publisher,
    TimeProvider timeProvider) : IDispatchingService, IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private int _mapPublications;
    private readonly TransportQueue _queue = new();
    private readonly Dictionary<TransportId, Transport> _transports = [];
    private readonly Dictionary<AgvSerialNumber, AgvDispatch> _agvs = [];

    /// <summary>運べる AGV がいないと知らせた、割り当て待ちの搬送と、そのわけ（わけが変わるか、割り当てるまで、もう知らせない）。</summary>
    private readonly Dictionary<TransportId, UnassignableReason> _unassignableNoticed = [];

    /// <summary>積み込んだあとに取りやめた搬送と、そのものを積んだまま止まっている AGV。</summary>
    private readonly Dictionary<TransportId, AgvSerialNumber> _cargoHolders = [];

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

    /// <summary>受け渡しを始めてから、終わらないと知らせるまでの時間（既定5分）。</summary>
    public TimeSpan TransferOverdueAfter { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>受け渡しが終わらないと知らせるタイマー（搬送ごと。受け渡しを始めるたびに数え直す。番号で古いタイマーを見分ける）。</summary>
    private readonly Dictionary<TransportId, (ITimer Timer, long Number)> _transferTimers = [];
    private long _transferTimerNumber;

    public void Dispose()
    {
        foreach (var (timer, _) in _transferTimers.Values)
        {
            timer.Dispose();
        }

        _transferTimers.Clear();
        _gate.Dispose();
    }

    // ---- 登録と頼み ----

    /// <summary>
    /// AGV を登録する。キャリアの種類と充電の設定値は、AGV の種類ごとの設定から渡す。
    /// </summary>
    public void RegisterAgv(AgvSerialNumber id, CarrierTypeId carrier, int goChargeBelowPercent, int resumeAtPercent)
    {
        var policy = new ChargingPolicy(goChargeBelowPercent, resumeAtPercent);
        _gate.Wait();
        try
        {
            if (!_agvs.TryAdd(id, new AgvDispatch(id, carrier, policy, new AgvCharging(id, policy))))
            {
                throw new InvalidOperationException($"{id} はすでに登録されています。");
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// AGV を、配車が動かす AGV から外す（AGV の登録を消すとき）。搬送を割り当てているか、取りやめでものを積んだまま止まっていれば、外さない。
    /// </summary>
    public AgvRemovalResult UnregisterAgv(AgvSerialNumber id)
    {
        _gate.Wait();
        try
        {
            if (!_agvs.TryGetValue(id, out var agv))
            {
                return AgvRemovalResult.NotFound;
            }

            if (agv.Active is not null)
            {
                return AgvRemovalResult.HasTransport;
            }

            if (agv.Loaded)
            {
                return AgvRemovalResult.Loaded;
            }

            _agvs.Remove(id);
            return AgvRemovalResult.Unregistered;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>取りやめで、ものを積んだまま止まっているか（登録されていなければ false）。</summary>
    public bool IsLoaded(AgvSerialNumber id)
    {
        _gate.Wait();
        try
        {
            return _agvs.TryGetValue(id, out var agv) && agv.Loaded;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>AGV のキャリアの種類を置き換える（AGV の登録を変えたとき）。次の割り当てから効く。</summary>
    public void UpdateCarrier(AgvSerialNumber id, CarrierTypeId carrier)
    {
        _gate.Wait();
        try
        {
            (_agvs.TryGetValue(id, out var agv) ? agv : throw new InvalidOperationException($"{id} は登録されていません。")).Carrier = carrier;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// AGV の種類の充電の値が変わったので、その AGV の充電の値を置き換える。次の充電残量の知らせから効く。
    /// </summary>
    public void UpdateChargingPolicy(AgvSerialNumber id, int goChargeBelowPercent, int resumeAtPercent)
    {
        var policy = new ChargingPolicy(goChargeBelowPercent, resumeAtPercent);
        _gate.Wait();
        try
        {
            var agv = _agvs.TryGetValue(id, out var found) ? found : throw new InvalidOperationException($"{id} は登録されていません。");
            agv.Policy = policy;
            agv.Charging.ChangePolicy(policy);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// AGV に割り当てている搬送（中断したものも含む）を、AGV の ID の順に返す（画面に出すため）。
    /// </summary>
    public IReadOnlyList<AgvAssignment> ListAssignments()
    {
        _gate.Wait();
        try
        {
            return [.. _agvs
                .Where(pair => pair.Value.Active is not null)
                .OrderBy(pair => pair.Key.Value, StringComparer.Ordinal)
                .Select(pair => AssignmentOf(pair.Key, pair.Value.Active!))];
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// 搬送の一覧（待ち行列にあるものと、AGV に割り当てているもの。中断したものも含む）を、搬送の番号の順に返す（画面に出すため）。
    /// 終わった搬送と、取りやめた搬送は出さない。
    /// </summary>
    public TransferReadiness TransferReadinessOf(TransportId id)
    {
        _gate.Wait();
        try
        {
            var holder = _agvs.FirstOrDefault(pair => pair.Value.Active?.Id == id);
            if (holder.Value?.Active is not { } transport)
            {
                return TransferReadiness.NotTransferring;
            }

            var assignment = AssignmentOf(holder.Key, transport);
            return TransferReadinessRule.Of(_running, new AssignedTo(assignment.Agv, assignment.Stage, assignment.Paused));
        }
        finally
        {
            _gate.Release();
        }
    }

    public IReadOnlyList<TransportListing> ListTransports()
    {
        _gate.Wait();
        try
        {
            var assigned = _agvs
                .Where(pair => pair.Value.Active is not null)
                .Select(pair => ListingOf(pair.Value.Active!, AssignmentOf(pair.Key, pair.Value.Active!)));
            var waiting = _queue.Waiting.Select(transport => ListingOf(transport, null));
            return [.. assigned.Concat(waiting).OrderBy(listing => listing.Transport.Value)];
        }
        finally
        {
            _gate.Release();
        }
    }

    private static TransportListing ListingOf(Transport transport, AgvAssignment? assignment)
    {
        var request = transport.Request;
        var source = SourceOf(request);
        TransportProgress progress = assignment is null ? new WaitingForAgv() : new AssignedTo(assignment.Agv, assignment.Stage, assignment.Paused);
        return new TransportListing(transport.Id, request.Requester, [.. request.CargoRefs], source, request.Destination.Panel, request.Destination.Endpoint, request.NeededBy, progress);
    }

    /// <summary>搬送元（受け渡しをする場所か、ものを積んだまま止まっている AGV 自身）。</summary>
    private static AssignmentSource SourceOf(TransportRequest request) =>
        request.FromAgv is { } holder ? new SourceAgv(holder) : new SourceTransferPoint(request.Source.Panel, request.Source.Endpoint);

    private static AgvAssignment AssignmentOf(AgvSerialNumber agv, Transport transport)
    {
        var request = transport.Request;
        var source = SourceOf(request);
        var stage = transport.Stage switch
        {
            TransportStage.MovingToSource => AssignedTransportStage.MovingToSource,
            TransportStage.LoweringAtSource => AssignedTransportStage.LoweringAtSource,
            TransportStage.TransferringAtSource => AssignedTransportStage.TransferringAtSource,
            TransportStage.RaisingAtSource => AssignedTransportStage.RaisingAtSource,
            TransportStage.MovingToDestination => AssignedTransportStage.MovingToDestination,
            TransportStage.LoweringAtDestination => AssignedTransportStage.LoweringAtDestination,
            TransportStage.TransferringAtDestination => AssignedTransportStage.TransferringAtDestination,
            TransportStage.RaisingAtDestination => AssignedTransportStage.RaisingAtDestination,
            TransportStage.Interrupted when transport.InterruptedDuringTransfer => AssignedTransportStage.InterruptedDuringTransfer,
            TransportStage.Interrupted => AssignedTransportStage.Interrupted,
            TransportStage.RaisingForRetry => AssignedTransportStage.RaisingForRetry,
            _ => throw new InvalidOperationException($"搬送 {transport.Id} は割り当て済みの段階ではありません（{transport.Stage}）。"),
        };
        return new AgvAssignment(agv, transport.Id, source, request.Destination.Panel, request.Destination.Endpoint, stage, transport.IsPaused);
    }

    /// <summary>
    /// 搬送を頼む。待ち行列に入れ、割り当てられる AGV がいれば割り当てる。
    /// </summary>
    public Task<TransportId> RequestTransportAsync(TransportOrder order, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(order);
        return RunAsync(async () =>
        {
            var transport = _queue.Add(new TransportRequest(
                order.Requester,
                order.CargoRefs,
                new TransferPoint(order.SourcePanel, order.SourceEndpoint),
                new TransferPoint(order.DestinationPanel, order.DestinationEndpoint),
                order.Carrier,
                order.Priority,
                order.NeededBy));
            _transports.Add(transport.Id, transport);

            await AssignWaitingAsync(cancellationToken).ConfigureAwait(false);
            return transport.Id;
        });
    }

    /// <summary>
    /// AGV 自身を搬送元にした搬送を頼む（ものを積んだまま止まっている AGV に、届けるか返すかさせる）。
    /// 待ち行列に入れ、その AGV が割り当てられる状態なら割り当てる。積み込みを飛ばして、搬送先へ向かう。
    /// </summary>
    /// <exception cref="InvalidOperationException">そのものを積んだまま止まっている AGV がいないとき。その AGV を搬送元にした搬送が、すでにあるとき。</exception>
    public Task<TransportId> RequestTransportFromAgvAsync(AgvTransportOrder order, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(order);
        return RunAsync(async () =>
        {
            if (!_cargoHolders.TryGetValue(order.LoadedBy, out var holder) || !Agv(holder).Loaded)
            {
                throw new InvalidOperationException($"搬送 {order.LoadedBy} で積んだものを、積んだまま止まっている AGV はいません。");
            }

            if (_transports.Values.Any(t => t.Request.FromAgv == holder && t.Stage is not (TransportStage.Completed or TransportStage.Canceled or TransportStage.Interrupted)))
            {
                throw new InvalidOperationException($"{holder} を搬送元にした搬送が、すでにあります。");
            }

            var here = traffic.GetAgv(holder).StopsAt is KnownAgvPosition stopsAt ? stopsAt.Panel : order.DestinationPanel;
            var transport = _queue.Add(new TransportRequest(
                order.Requester,
                order.CargoRefs,
                new TransferPoint(here, $"agv:{holder}"),
                new TransferPoint(order.DestinationPanel, order.DestinationEndpoint),
                Agv(holder).Carrier,
                order.Priority,
                order.NeededBy,
                FromAgv: holder,
                CargoRemains: order.CargoRemains,
                LoadedBy: order.LoadedBy));
            _transports.Add(transport.Id, transport);

            await AssignWaitingAsync(cancellationToken).ConfigureAwait(false);
            return transport.Id;
        });
    }

    /// <summary>
    /// 割り当て前の搬送を取りやめる。割り当てたあとなら取りやめずに false を返す（そのまま運ぶ）。
    /// </summary>
    public Task<bool> CancelTransportAsync(TransportId id, CancellationToken cancellationToken) =>
        RunAsync(() =>
        {
            if (!_transports.ContainsKey(id))
            {
                throw new InvalidOperationException($"搬送 {id} はありません。");
            }

            if (!_queue.Waiting.Any(t => t.Id == id))
            {
                return Task.FromResult(false);
            }

            _queue.Cancel(id);
            RememberFinished(id);
            return Task.FromResult(true);
        });

    /// <summary>
    /// 搬送を取りやめる。割り当て前なら待ち行列から外す。割り当てたあとなら、AGV へのコマンドの単位で取りやめる
    /// （docs/domain.md「搬送の流れ」）。運転状態が停止でも受け付ける。
    /// </summary>
    /// <exception cref="InvalidOperationException">知らない搬送のとき。</exception>
    public Task<TransportCancelResult> CancelAsync(TransportId id, CancellationToken cancellationToken) =>
        RunAsync(async () =>
        {
            var transport = _transports.TryGetValue(id, out var found)
                ? found
                : throw new InvalidOperationException($"搬送 {id} はありません。");

            if (transport.Stage == TransportStage.Waiting)
            {
                _queue.Cancel(id);
                RememberFinished(id);
                return TransportCancelResult.Canceled;
            }

            var outcome = transport.RequestCancel();
            await ExecuteAsync(transport, outcome.Actions, cancellationToken).ConfigureAwait(false);
            return outcome.Result;
        });

    /// <summary>
    /// 中断した搬送をやり直す（docs/domain.md「中断した搬送のやり直しと取りやめ」）。AGV が動かせる（待機中で、コントロールステータスがオート）ときだけ受け付ける。
    /// </summary>
    /// <exception cref="InvalidOperationException">知らない搬送のとき。</exception>
    public Task<InterruptedTransportResult> RetryInterruptedAsync(TransportId id, CancellationToken cancellationToken) =>
        OnInterruptedAsync(id, (transport, view) => transport.Retry(view.CarrierRaised), cancellationToken);

    /// <summary>
    /// 中断した搬送を取りやめる（docs/domain.md「中断した搬送のやり直しと取りやめ」）。AGV が動かせる（待機中で、コントロールステータスがオート）ときだけ受け付ける。
    /// </summary>
    /// <exception cref="InvalidOperationException">知らない搬送のとき。</exception>
    public Task<InterruptedTransportResult> CancelInterruptedAsync(TransportId id, CancellationToken cancellationToken) =>
        OnInterruptedAsync(id, (transport, _) => transport.CancelInterrupted(), cancellationToken);

    private Task<InterruptedTransportResult> OnInterruptedAsync(
        TransportId id, Func<Transport, AgvView, InterruptedTransportOutcome> decide, CancellationToken cancellationToken) =>
        RunAsync(async () =>
        {
            var transport = _transports.TryGetValue(id, out var found)
                ? found
                : throw new InvalidOperationException($"搬送 {id} はありません。");
            if (transport.Stage != TransportStage.Interrupted)
            {
                return InterruptedTransportResult.NotInterrupted;
            }

            var view = traffic.GetAgv(transport.AssignedAgv!);
            if (view.State != AgvState.Idle || view.Control != ControlStatus.Auto)
            {
                return InterruptedTransportResult.AgvNotReady;
            }

            var outcome = decide(transport, view);
            await ExecuteAsync(transport, outcome.Actions, cancellationToken).ConfigureAwait(false);
            return outcome.Result;
        });

    /// <summary>
    /// 受け渡しの相手が、受け渡しを終えた（消耗品の管理から）。
    /// </summary>
    public Task ReportTransferCompletedAsync(TransportId id, CancellationToken cancellationToken) =>
        RunAsync(async () =>
        {
            var transport = _transports.TryGetValue(id, out var found)
                ? found
                : throw new InvalidOperationException($"搬送 {id} はありません。");

            await ApplyAsync(transport, TransportReportKind.TransferCompleted, transport.OnTransferCompleted(), cancellationToken).ConfigureAwait(false);
            return true;
        });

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
                checkPermission(traffic.GetAgv(id).Control);
                throw new InvalidOperationException($"{id} は搬送を割り当てているため、{target} に切り替えられません。");
            }

            if (!await traffic.ChangeControlStatusAsync(id, target, position, checkPermission, cancellationToken).ConfigureAwait(false))
            {
                return false;
            }

            if (target is ControlStatus.Manual or ControlStatus.Locked)
            {
                agv.Charging.OnRouteDiscarded(); // 交通整理が行き先を捨てたので、充電ポートへ向かっていても着かない
            }

            await AfterControlChangedAsync(id, cancellationToken).ConfigureAwait(false);
            return true;
        });

    /// <summary>コントロールステータスが変わった。システムで動かせるようになったなら、待っていた充電に向かわせ、割り当てをやり直す。</summary>
    private async Task AfterControlChangedAsync(AgvSerialNumber id, CancellationToken cancellationToken)
    {
        if (!IsSystemControlled(id))
        {
            return;
        }

        if (Agv(id).Charging.State is ChargingState.SeekingPort or ChargingState.WaitingForPort)
        {
            await SeekChargingPortAsync(id, cancellationToken).ConfigureAwait(false);
        }

        await AssignWaitingAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>システムの判断で動かせる（運転状態がスタートで、AGV がオートか割り当て停止）か。</summary>
    private bool IsSystemControlled(AgvSerialNumber id) => _running && traffic.GetAgv(id).Control is ControlStatus.Auto or ControlStatus.AssignmentPaused;

    // ---- 運転状態 ----

    /// <summary>
    /// 運転状態をスタートにする。一時停止していた搬送を続きから進め、待ち行列の搬送を割り当て、充電を待っていた AGV を充電ポートへ向かわせる。
    /// <see cref="OperationStarted"/> で知らせる（搬送計画が、不足と回収の判断を1回行う）。すでにスタートなら何もしない。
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

            // 今の版が、今の検証の決まりに合わないあいだは、動かさない（人が直して公開し直すのを待つ。基本の原則2）
            if (mapStore.CurrentProblems.Count > 0)
            {
                return OperationStartResult.MapNeedsRepublish;
            }

            _running = true;
            traffic.SetEvacuationEnabled(true);
            foreach (var transport in _agvs.Values.Select(agv => agv.Active).OfType<Transport>().ToArray())
            {
                await ExecuteAsync(transport, TransportResumption.Resume(transport, PauseReason.OperationStopped), cancellationToken).ConfigureAwait(false);
            }

            await AssignWaitingAsync(cancellationToken).ConfigureAwait(false);
            foreach (var (id, agv) in _agvs.ToArray())
            {
                if (agv.Charging.State is ChargingState.SeekingPort or ChargingState.WaitingForPort)
                {
                    await SeekChargingPortAsync(id, cancellationToken).ConfigureAwait(false);
                }
            }

            await PublishAsync("operation", m => new OperationStarted(m), cancellationToken).ConfigureAwait(false);
            return OperationStartResult.Accepted;
        });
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

            _running = false;
            traffic.SetEvacuationEnabled(false);
            foreach (var transport in _agvs.Values.Select(agv => agv.Active).OfType<Transport>())
            {
                transport.Pause(PauseReason.OperationStopped);
            }

            await ParkAsync(cancellationToken).ConfigureAwait(false);
            return true;
        });

    /// <summary>
    /// 通路にいる、システムが動かす AGV を、待機パネルへ動かして止める（docs/domain.md「スタートから停止にしたとき」）。
    /// 充電ピンのある待機パネル、一番近い待機パネル、一番近い受け渡しパネルの順に選び、どれも空いていなければその場で止めて知らせる。
    /// 取り合うときは、充電残量が少ない AGV（わからなければ最後）、同じなら空いている候補に近い AGV から決める。
    /// </summary>
    private async Task ParkAsync(CancellationToken cancellationToken)
    {
        if (mapStore.Current is not PublishedMap { Snapshot: var map })
        {
            return; // マップがなければ、AGV もマップの上にいない
        }

        // 止める先の決め方は ParkingPlanner（Domain）。ここは、交通整理に聞くことと、動かすことを受け持つ
        var views = _agvs.Keys.ToDictionary(id => id, traffic.GetAgv);
        var taken = ParkingPlanner.TakenBy(_agvs.Select(pair => (pair.Value, views[pair.Key])));
        var corridor = ParkingPlanner.CorridorOf(map);

        // 通路で緊急停止中の AGV は、待機パネルへ向かわせず、アラームクリアのあとも続きを走らないように、その場を行き先にしておく
        foreach (var (id, _) in _agvs.Where(pair => ParkingPlanner.IsStoppedInCorridor(pair.Value, views[pair.Key], corridor)).ToArray())
        {
            await traffic.MoveAgvAsync(id, ((KnownAgvPosition)views[id].StopsAt).Panel, MoveDeadline.None, $"park:{id}", cancellationToken).ConfigureAwait(false);
        }

        var parking = _agvs.Values.Where(agv => ParkingPlanner.ShouldPark(agv, views[agv.Id], corridor)).ToArray();
        var spots = ParkingPlanner.SpotsOf(map);

        bool IsFree(AgvSerialNumber id, PanelId panel) => !taken.Contains(panel) && !traffic.IsReservedByOther(panel, id);
        TimeSpan? Cost(AgvSerialNumber id, PanelId panel) => CostOf(traffic.EstimateMoveCost(id, panel));

        var ordered = ParkingPlanner.Order(parking, id => ParkingPlanner.Nearest(spots.All, panel => IsFree(id, panel), panel => Cost(id, panel))?.Cost);
        foreach (var id in ordered)
        {
            var correlationId = $"park:{id}";
            if (ParkingPlanner.Choose(spots, panel => IsFree(id, panel), panel => Cost(id, panel)) is { } spot)
            {
                taken.Add(spot);
                await traffic.MoveAgvAsync(id, spot, MoveDeadline.None, correlationId, cancellationToken).ConfigureAwait(false);
                continue;
            }

            // どこも空いていない：止まれる最初の位置で止めて、知らせる
            var stopsAt = ((KnownAgvPosition)views[id].StopsAt).Panel;
            await traffic.MoveAgvAsync(id, stopsAt, MoveDeadline.None, correlationId, cancellationToken).ConfigureAwait(false);
            await PublishAsync(correlationId, m => new NoParkingSpace(m, id), cancellationToken).ConfigureAwait(false);
        }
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
            else if (agv.Charging.OnArrived(arrived.Panel) == ChargingDecision.Recovered)
            {
                await AssignWaitingAsync(cancellationToken).ConfigureAwait(false);
            }

            return true;
        });

    internal Task OnCarrierLoweredAsync(CarrierLowered lowered, CancellationToken cancellationToken) =>
        OnTransportEventAsync(lowered.Agv, TransportReportKind.CarrierLowered, transport => transport.OnCarrierLowered(), cancellationToken);

    internal Task OnCarrierRaisedAsync(CarrierRaised raised, CancellationToken cancellationToken) =>
        OnTransportEventAsync(raised.Agv, TransportReportKind.CarrierRaised, transport => transport.OnCarrierRaised(), cancellationToken);

    internal Task OnAgvStoppedAsync(AgvStopped stopped, CancellationToken cancellationToken) =>
        RunAsync(() =>
        {
            Agv(stopped.Agv).Active?.Pause(PauseReason.AgvStopped);
            return Task.FromResult(true);
        });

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
        });

    internal Task OnAgvFaultedAsync(AgvFaulted faulted, CancellationToken cancellationToken) =>
        RunAsync(async () =>
        {
            var agv = Agv(faulted.Agv);
            agv.Charging.OnFaulted();
            if (agv.Active is { } transport)
            {
                await ExecuteAsync(transport, transport.Interrupt(), cancellationToken).ConfigureAwait(false);
            }

            return true;
        });

    internal Task OnAgvPositionResetCompletedAsync(AgvPositionResetCompleted reset, CancellationToken cancellationToken) =>
        RunAsync(async () =>
        {
            if (Agv(reset.Agv).Charging.State == ChargingState.SeekingPort)
            {
                await SeekChargingPortAsync(reset.Agv, cancellationToken).ConfigureAwait(false);
            }

            await AssignWaitingAsync(cancellationToken).ConfigureAwait(false); // AGV が空いた
            return true;
        });

    /// <summary>
    /// 充電ポートが空いた。行ける充電ポートがなくて待っている AGV に、もう一度探させる。
    /// 充電残量が少ない AGV から、同じなら空いた充電ポートに近い AGV から探させる。停止中は何もしない（スタートしたときに探させる）。
    /// </summary>
    internal Task OnChargingPortReleasedAsync(ChargingPortReleased released, CancellationToken cancellationToken) =>
        RunAsync(async () =>
        {
            // 停止中は、充電ポートを探す処理が向かわせない（スタートしたときに探させる）
            var waiting = _agvs
                .Where(pair => pair.Value.Charging.State == ChargingState.WaitingForPort)
                .Select(pair => pair.Key)
                .OrderBy(id => _agvs[id].Charging.BatteryPercent is null)
                .ThenBy(id => _agvs[id].Charging.BatteryPercent)
                .ThenBy(id => traffic.EstimateMoveCost(id, released.Panel).DurationOrMax)
                .ThenBy(id => id.Value, StringComparer.Ordinal)
                .ToArray();
            foreach (var id in waiting)
            {
                await SeekChargingPortAsync(id, cancellationToken).ConfigureAwait(false);
            }

            return true;
        });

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
        });

    // ---- 内部 ----

    private Task<bool> OnTransportEventAsync(AgvSerialNumber id, TransportReportKind report, Func<Transport, TransportEventResult> handle, CancellationToken cancellationToken) =>
        RunAsync(async () =>
        {
            if (Agv(id).Active is { } transport)
            {
                await ApplyAsync(transport, report, handle(transport), cancellationToken).ConfigureAwait(false);
            }

            return true;
        });

    /// <summary>
    /// 知らせを受けた結果を行う。段階と合わない知らせだったら（状態は変えていない）、そのことを知らせる。
    /// </summary>
    private async Task ApplyAsync(Transport transport, TransportReportKind report, TransportEventResult result, CancellationToken cancellationToken)
    {
        await ExecuteAsync(transport, result.Actions, cancellationToken).ConfigureAwait(false);
        if (!result.Accepted)
        {
            await PublishAsync(
                $"transport:{transport.Id}",
                m => new TransportReportMismatched(m, transport.Id, transport.Request.Requester, report),
                cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 搬送の状態遷移が返した、頼むことと知らせることを行う。
    /// </summary>
    private async Task ExecuteAsync(Transport transport, IReadOnlyList<TransportAction> actions, CancellationToken cancellationToken)
    {
        var correlationId = $"transport:{transport.Id}";
        var request = transport.Request;
        foreach (var action in actions)
        {
            switch (action)
            {
                case MoveAgv move:
                    var result = await traffic.MoveAgvAsync(move.Agv, move.To, MoveDeadline.At(request.NeededBy), correlationId, cancellationToken).ConfigureAwait(false);
                    if (result == MoveResult.NoRoute)
                    {
                        await ExecuteAsync(transport, transport.Interrupt(), cancellationToken).ConfigureAwait(false);
                        return;
                    }

                    if (result == MoveResult.Waiting)
                    {
                        await PublishAsync(correlationId, m => new MoveBlocked(m, move.Agv, move.To), cancellationToken).ConfigureAwait(false);
                    }

                    break;

                case LowerCarrier lower:
                    await traffic.LowerCarrierAsync(lower.Agv, correlationId, cancellationToken).ConfigureAwait(false);
                    break;

                case RaiseCarrier raise:
                    await traffic.RaiseCarrierAsync(raise.Agv, correlationId, cancellationToken).ConfigureAwait(false);
                    break;

                case RequestTransferPermission permission:
                    StartTransferTimer(transport, permission);
                    await PublishAsync(correlationId, m => new TransferPermissionRequested(m, permission.Transport, request.Requester, request.CargoRefs, permission.At.Endpoint, permission.Side), cancellationToken).ConfigureAwait(false);
                    break;

                case NotifyCompleted completed:
                    Agv(transport.AssignedAgv!).Loaded = request.CargoRemains; // 降ろした（一部だけなら、まだ積んだまま）
                    if (request.LoadedBy is { } loadedBy && !request.CargoRemains)
                    {
                        _cargoHolders.Remove(loadedBy);
                    }

                    RememberFinished(completed.Transport);
                    await PublishAsync(correlationId, m => new TransportCompleted(m, completed.Transport, request.Requester), cancellationToken).ConfigureAwait(false);
                    await OnTransportFinishedAsync(transport.AssignedAgv!, cancellationToken).ConfigureAwait(false);
                    break;

                case StopAgv stop:
                    await traffic.StopAgvAsync(stop.Agv, correlationId, cancellationToken).ConfigureAwait(false);
                    break;

                case NotifyCanceled canceled:
                    RememberFinished(canceled.Transport);
                    await PublishAsync(correlationId, m => new TransportCanceled(m, canceled.Transport, request.Requester, canceled.Agv, canceled.Loaded, canceled.CargoLost), cancellationToken).ConfigureAwait(false);
                    Agv(canceled.Agv).Loaded = canceled.Loaded;
                    if (canceled.Loaded && request.LoadedBy is null)
                    {
                        _cargoHolders[canceled.Transport] = canceled.Agv; // AGV 自身が搬送元の搬送なら、最初に積んだ搬送のまま
                    }

                    await OnTransportFinishedAsync(canceled.Agv, cancellationToken).ConfigureAwait(false);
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
            _transports.Remove(old);
            _unassignableNoticed.Remove(old);
        }
    }

    /// <summary>受け渡しを始めた（ロックの中で呼ぶ）。決めた時間を過ぎても同じ段階のままなら、知らせる。</summary>
    private void StartTransferTimer(Transport transport, RequestTransferPermission permission)
    {
        if (_transferTimers.Remove(transport.Id, out var old))
        {
            old.Timer.Dispose();
        }

        var number = ++_transferTimerNumber;
        var stage = transport.Stage;
        var timer = timeProvider.CreateTimer(_ => _ = OnTransferOverdueAsync(transport.Id, number, stage, permission), null, TransferOverdueAfter, Timeout.InfiniteTimeSpan);
        _transferTimers[transport.Id] = (timer, number);
    }

    /// <summary>決めた時間が過ぎた。まだその受け渡しの段階のままなら、1回知らせる（そのまま待つ）。</summary>
    private Task<bool> OnTransferOverdueAsync(TransportId id, long number, TransportStage stage, RequestTransferPermission permission) =>
        RunAsync(async () =>
        {
            if (!_transferTimers.TryGetValue(id, out var entry) || entry.Number != number)
            {
                return false; // もう数え直したか、片づけた
            }

            _transferTimers.Remove(id);
            entry.Timer.Dispose();
            if (!_transports.TryGetValue(id, out var transport) || transport.Stage != stage || transport.AssignedAgv is not { } agv)
            {
                return false; // 受け渡しを終えたか、取りやめた
            }

            await PublishAsync(
                $"transport:{id}",
                m => new TransferOverdue(m, id, transport.Request.Requester, agv, permission.At.Endpoint, permission.Side, TransferOverdueAfter),
                CancellationToken.None).ConfigureAwait(false);
            return true;
        });

    /// <summary>
    /// 搬送を終えた。充電を待っていたなら充電に向かわせ、割り当てをやり直す。
    /// </summary>
    private async Task OnTransportFinishedAsync(AgvSerialNumber id, CancellationToken cancellationToken)
    {
        var agv = Agv(id);
        agv.Active = null;
        traffic.SetHasTransport(id, false); // 搬送がなくなったので、通り道を塞いでいたら、どかしてよい
        var decision = agv.Charging.OnTransportFinished(SituationOf(id));
        await OnChargingDecisionAsync(id, decision, cancellationToken).ConfigureAwait(false);
        await AssignWaitingAsync(cancellationToken).ConfigureAwait(false); // AGV が空いた
    }

    private async Task OnChargingDecisionAsync(AgvSerialNumber id, ChargingDecision decision, CancellationToken cancellationToken)
    {
        switch (decision)
        {
            case ChargingDecision.FindPort:
                await SeekChargingPortAsync(id, cancellationToken).ConfigureAwait(false);
                break;
            case ChargingDecision.Recovered:
                await AssignWaitingAsync(cancellationToken).ConfigureAwait(false);
                break;
        }
    }

    /// <summary>
    /// 一番近い、空いている充電ポートへ向かわせる。なければ待たせて知らせる。
    /// </summary>
    /// <remarks>マニュアル、ロック、切り離しの AGV は動かさず、探している状態のまま待つ（オートか割り当て停止に戻したら探す）。</remarks>
    private async Task SeekChargingPortAsync(AgvSerialNumber id, CancellationToken cancellationToken)
    {
        if (!IsSystemControlled(id))
        {
            return;
        }

        var charging = Agv(id).Charging;
        var ports = CurrentMap().Panels.Where(p => p.HasChargingPin).Select(p => p.Id);
        var correlationId = $"charge:{id}";

        // ほかの AGV が予約している、または向かっている充電ポートは、使っているものとみなす
        bool IsTaken(PanelId port) =>
            traffic.IsReservedByOther(port, id)
            || _agvs.Any(other => other.Key != id && other.Value.Charging.State == ChargingState.GoingToPort && other.Value.Charging.Port == port);

        if (ChargingPortSelector.Choose(ports, IsTaken, port => CostOf(traffic.EstimateMoveCost(id, port))) is not { } chosen)
        {
            charging.WaitForPort();
            await PublishAsync(correlationId, m => new NoChargingPortAvailable(m, id), cancellationToken).ConfigureAwait(false);
            return;
        }

        charging.GoTo(chosen);
        var result = await traffic.MoveAgvAsync(id, chosen, MoveDeadline.None, correlationId, cancellationToken).ConfigureAwait(false); // 搬送のない移動
        if (result == MoveResult.Waiting)
        {
            await PublishAsync(correlationId, m => new MoveBlocked(m, id, chosen), cancellationToken).ConfigureAwait(false);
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

        var candidates = _agvs.Values.Select(agv => agv.CandidateFrom(traffic.GetAgv(agv.Id))).OfType<AgvCandidate>().ToArray();
        var specialPanels = CurrentMap().Panels.Where(p => p.Type == PanelType.SpecialTransfer).Select(p => p.Id).ToHashSet();
        // 求めた移動コスト（向きも含む）は覚えておき、運べない理由の判断にも使う（同じ経路を2度探さない）
        var estimated = new Dictionary<(AgvSerialNumber Agv, PanelId Source), TimeSpan?>();
        TimeSpan? Estimate(AgvCandidate candidate, PanelId source)
        {
            if (!estimated.TryGetValue((candidate.Id, source), out var cost))
            {
                cost = CostOf(traffic.EstimateMoveCost(candidate.Id, source));
                estimated[(candidate.Id, source)] = cost;
            }

            return cost;
        }

        var active = _agvs.Values.Where(agv => agv.Active is not null).ToDictionary(agv => agv.Id, agv => agv.Active!);
        var assignments = _queue.AssignWaiting(candidates, Estimate, specialPanels.Contains, active);

        foreach (var assignment in assignments)
        {
            Agv(assignment.Transport.AssignedAgv!).Active = assignment.Transport;
            // 搬送のある AGV を、交通整理が「行き先のない AGV」としてどかさないように、動かす前に知らせる（着いてからキャリアを下げるまでの間など）
            traffic.SetHasTransport(assignment.Transport.AssignedAgv!, true);
            if (assignment.Released is { } released)
            {
                var agv = assignment.Transport.AssignedAgv!;
                var to = assignment.Transport.Id;
                await PublishAsync(to.ToString(), m => new TransportReassigned(m, agv, released.Id, to), cancellationToken).ConfigureAwait(false);
            }

            await ExecuteAsync(assignment.Transport, assignment.Actions, cancellationToken).ConfigureAwait(false);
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
        foreach (var id in _unassignableNoticed.Keys.Where(id => waiting.All(t => t.Id != id)).ToArray())
        {
            _unassignableNoticed.Remove(id); // 割り当てたか、取りやめた
        }

        if (waiting.Length == 0)
        {
            return;
        }

        // AGV ごとに、行けるパネルを1回だけ求める（搬送ごと・AGV ごとに経路を探し直さない。台数が多いと重くなるため）
        var fleet = _agvs.Keys.Select(id =>
        {
            var view = traffic.GetAgv(id);
            var reachable = view.StopsAt is KnownAgvPosition at ? PathDistance.ReachableFrom(map, at.Panel, view.CanTravelSpecialTransfer) : null;
            return (Id: id, Carrier: Agv(id).Carrier, Controlled: IsSystemControlled(id), view.CanTravelSpecialTransfer, Reachable: reachable);
        }).ToArray();
        foreach (var transport in waiting)
        {
            var source = transport.Request.Source.Panel;
            var request = new AssignmentRequest(source, transport.Request.Carrier, specialPanels.Contains(source) || specialPanels.Contains(transport.Request.Destination.Panel));
            var agvs = fleet.Select(agv => new AgvReach(
                agv.Id,
                agv.Carrier,
                agv.Controlled,
                agv.CanTravelSpecialTransfer,
                agv.Reachable is null ? ReachToSource.PositionUnknown
                : estimated.TryGetValue((agv.Id, source), out var cost) ? (cost is null ? ReachToSource.NoRoute : ReachToSource.Reachable)
                : agv.Reachable.Contains(source) ? ReachToSource.Reachable : ReachToSource.NoRoute));
            switch (Unassignable.Of(request, agvs))
            {
                case WaitingFor.NoCapableAgv { Reason: var reason }:
                    if (_unassignableNoticed.TryGetValue(transport.Id, out var noticed) && noticed == reason)
                    {
                        break;
                    }

                    _unassignableNoticed[transport.Id] = reason;
                    await PublishAsync(
                        $"transport:{transport.Id}",
                        m => new TransportUnassignable(m, transport.Id, transport.Request.Requester, reason, transport.Request.Carrier, source),
                        cancellationToken).ConfigureAwait(false);
                    break;
                case WaitingFor.FreeAgv:
                    _unassignableNoticed.Remove(transport.Id); // 運べる AGV が戻ったので、また知らせられる
                    break;
                default:
                    throw new InvalidOperationException("知らない待ち方です。");
            }
        }
    }

    /// <summary>
    /// 充電の判断に使う AGV の様子（充電ピンのあるパネルにいるか、搬送の途中か）。
    /// </summary>
    private AgvSituation SituationOf(AgvSerialNumber id) => Agv(id).SituationOn(traffic.GetAgv(id), CurrentMap());

    private Task PublishAsync(string correlationId, Func<EventMetadata, IIntegrationEvent> create, CancellationToken cancellationToken) =>
        publisher.PublishAsync(create(EventMetadata.Start(correlationId, timeProvider)), cancellationToken);

    private async Task<T> RunAsync<T>(Func<Task<T>> action)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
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
    public Task<TravelDistance> EstimateDistanceAsync(DistanceStart from, PanelId destination, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(destination);
        return RunAsync(() =>
        {
            if (mapStore.Current is not PublishedMap { Snapshot: var map })
            {
                return Task.FromResult(TravelDistance.Unreachable);
            }

            var (start, canTravelSpecialTransfer) = from switch
            {
                DistanceFromPanel panel => (panel.Panel, _agvs.Where(pair => pair.Value.Carrier == panel.Carrier).Any(pair => traffic.GetAgv(pair.Key).CanTravelSpecialTransfer)),
                DistanceFromAgvHolding holding when _cargoHolders.TryGetValue(holding.LoadedBy, out var holder)
                    && traffic.GetAgv(holder) is { StopsAt: KnownAgvPosition stopsAt } view => (stopsAt.Panel, view.CanTravelSpecialTransfer),
                DistanceFromAgvHolding => ((PanelId?)null, false),
                _ => throw new ArgumentOutOfRangeException(nameof(from), from, "知らない始まりです。"),
            };
            var distance = start is null ? null : PathDistance.Shortest(map, start, destination, canTravelSpecialTransfer);
            return Task.FromResult(distance is { } mm ? TravelDistance.Of(mm) : TravelDistance.Unreachable);
        });
    }

    private MapSnapshot CurrentMap() =>
        mapStore.Current is PublishedMap { Snapshot: var map } ? map : throw new InvalidOperationException("マップがまだ公開されていません。");

    private AgvDispatch Agv(AgvSerialNumber id) =>
        _agvs.TryGetValue(id, out var agv) ? agv : throw new InvalidOperationException($"{id} は登録されていません。");

    /// <summary>配車の判断に渡す移動コスト（行けなければ、ない）。</summary>
    private static TimeSpan? CostOf(MoveEstimate estimate) => estimate switch
    {
        ReachableEstimate reachable => reachable.Duration,
        UnreachableEstimate => null,
        _ => throw new ArgumentOutOfRangeException(nameof(estimate), estimate, "知らない移動コストの見積もりです。"),
    };
}
