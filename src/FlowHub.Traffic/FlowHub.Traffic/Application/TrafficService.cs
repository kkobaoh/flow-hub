using FlowHub.BuildingBlocks;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Map;
using FlowHub.Map.Contracts;
using FlowHub.PathPlanning.Contracts;
using FlowHub.Routing.Contracts;
using FlowHub.Traffic.Domain;
using FlowHub.Traffic.Contracts;

namespace FlowHub.Traffic.Application;

/// <summary>
/// 交通整理の窓口。配車からの頼み（AGV を動かす、キャリアを上げ下げする、移動コストを求める）と、
/// AGV からのリクエストや通知を受け、起きたことをイベントで知らせる。
/// </summary>
/// <remarks>
/// AGV からのリクエストと通知を受ける窓口は、同じプロジェクトの AGV との通信の部分から呼ぶので internal にする。
/// 処理は1つずつ順に行う（同時に呼ばれても状態が崩れないようにする）。
/// </remarks>
/// <param name="routePlanner">1台の経路探索（ルーティング）。</param>
/// <param name="fleetPlanner">全台の経路の計画。</param>
/// <param name="commandNumbers">次に付けるコマンドの番号の保存場所。省略したら、メモリーの中にだけ持つ（再起動すると 1 に戻る）。</param>
/// <param name="planning">全台の経路の計画の設定。省略したら既定値。</param>
/// <param name="controlStatuses">コントロールステータスの保存場所。省略したら、メモリーの中にだけ持つ（オートから始める）。</param>
/// <param name="travels">AGV ごとの走行（位置、予約、渡した区間）の保存場所。省略したら、メモリーの中にだけ持つ（再起動すると消える）。</param>
public sealed class TrafficService : ITrafficService, IAgvDirectory, IDisposable
{
    private readonly IMapStore _mapStore;
    private readonly IEventPublisher _publisher;
    private readonly TimeProvider _timeProvider;
    private readonly IAgvAutoRegistrationStore _autoRegistrations;
    private readonly ICommandNumberStore _commandNumbers;
    private readonly IControlStatusStore _controlStatuses;
    private readonly IAgvTravelStore _travels;
    private readonly TrafficPlanningOptions _planning;
    private readonly TrafficMap _map;
    private readonly TrafficTimers _timers;

    public TrafficService(
        IMapStore mapStore,
        IEventPublisher publisher,
        TimeProvider timeProvider,
        IRoutePlanner routePlanner,
        IPathPlanner fleetPlanner,
        ICommandNumberStore? commandNumbers = null,
        TrafficPlanningOptions? planning = null,
        IControlStatusStore? controlStatuses = null,
        IAgvAutoRegistrationStore? autoRegistrations = null,
        IAgvTravelStore? travels = null)
    {
        _mapStore = mapStore;
        _publisher = publisher;
        _timeProvider = timeProvider;
        _planner = routePlanner;
        _autoRegistrations = autoRegistrations ?? NoAgvAutoRegistrationStore.Instance;
        _commandNumbers = commandNumbers ?? new InMemoryCommandNumberStore();
        _controlStatuses = controlStatuses ?? new InMemoryControlStatusStore();
        _travels = travels ?? new InMemoryAgvTravelStore();
        _planning = planning ?? new TrafficPlanningOptions();
        _map = new TrafficMap(mapStore);
        _timers = new TrafficTimers(timeProvider, RunTimerWorkAsync, AfterBackgroundWorkAsync);
        _fleet = new FleetPlanning(_agvs, _reservations, _map, fleetPlanner, _planning, timeProvider);
        _charging = new ChargingWatch(_agvs, _map, timeProvider, _planning, _timers);
        _waitCycles = new WaitCycleWatch(_agvs, _reservations, _map, _fleet, routePlanner, _planning, timeProvider, _timers);
    }

    /// <summary>全台の経路の計画。</summary>
    private readonly FleetPlanning _fleet;

    /// <summary>AGV から GET も通知も来なくなってから、通信が切れているおそれにするまでの時間（設定から）。</summary>
    public TimeSpan ContactLossAfter => _planning.ContactLossAfter;

    /// <summary>充電の見張り。</summary>
    private readonly ChargingWatch _charging;

    /// <summary>待ちの輪の見張り（docs/domain/traffic.md「保険：デッドロックを検出して解消する」）。</summary>
    private readonly WaitCycleWatch _waitCycles;

    /// <summary>種類が決まっていない AGV（自動で登録したもの）。種類が決まったら、動かす AGV に登録して外す。</summary>
    private readonly HashSet<AgvSerialNumber> _unconfigured = [];

    /// <summary>逃がした AGV が待機パネルに着いた（もとの行き先へ向かう計画に戻す）。</summary>
    private bool _escapeFinished;

    private long _requestOrder;

    /// <summary>塞がれて待っている AGV を試し直すのを休んでいるときに、休み終わりにかけるタイマー（かけていなければ null）。</summary>
    private ITimer? _retryTimer;

    /// <summary>マニュアルの1つずつの動作で、予約しているパネルが変わった（ほかの AGV の計画を立て直す）。</summary>
    private bool _manualStepsChanged;

    /// <summary>タイマーなど、リクエストの外で状態を変えたあとに呼ぶ後始末（組み立てが渡す。なければ呼ばない）。</summary>
    private Func<CancellationToken, Task>? _afterBackgroundWork;

    private readonly SemaphoreSlim _gate = new(1, 1);

    public void Dispose()
    {
        foreach (var entry in _agvs.Values)
        {
            entry.ContactTimer?.Dispose();
            entry.StopTimer?.Dispose();
        }

        _retryTimer?.Dispose();
        _waitCycles.Dispose();
        _gate.Dispose();
    }
    private readonly PanelReservations _reservations = new();
    private readonly Dictionary<AgvSerialNumber, AgvEntry> _agvs = [];
    private readonly IRoutePlanner _planner;

    // ---- AGV の登録と参照 ----

    /// <summary>種類が決まっていない AGV として覚える（起動したときに、DB から読んで呼ぶ）。</summary>
    public void MarkUnconfigured(AgvSerialNumber id)
    {
        Locked(() =>
        {
            if (!_agvs.ContainsKey(id))
            {
                _unconfigured.Add(id);
            }
        });
    }

    /// <summary>
    /// 切り離しの AGV を、動かす AGV から外す（AGV の登録を消すとき、種類を変えるとき）。種類が決まっていない AGV も外す。
    /// 切り離しの AGV は、予約も指示も持っていない。
    /// </summary>
    public AgvUnregisterResult UnregisterAgv(AgvSerialNumber id)
    {
        return Locked(() =>
        {
            if (_unconfigured.Remove(id))
            {
                return AgvUnregisterResult.Unregistered;
            }

            if (!_agvs.TryGetValue(id, out var entry))
            {
                return AgvUnregisterResult.NotFound;
            }

            if (entry.Control != ControlStatus.Detached)
            {
                return AgvUnregisterResult.NotDetached;
            }

            entry.ContactTimer?.Dispose();
            _agvs.Remove(id);
            return AgvUnregisterResult.Unregistered;
        });
    }

    /// <summary>
    /// AGV が GET してきた。動かす AGV でも種類が決まっていない AGV でもなければ、種類を決めないまま登録し（保存してから）、知らせる。
    /// </summary>
    internal async Task<AgvLinkContact> ContactAsync(AgvSerialNumber id, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_agvs.ContainsKey(id))
            {
                return AgvLinkContact.Registered;
            }

            if (!_unconfigured.Add(id))
            {
                return AgvLinkContact.Unconfigured;
            }
        }
        finally
        {
            _gate.Release();
        }

        // 保存と知らせは、ロックの外で行う。保存できなければ、覚えたことも取り消す（次の GET で、また登録を試す）
        try
        {
            await _autoRegistrations.AddUnconfiguredAgvAsync(id, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await _gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
            try
            {
                _unconfigured.Remove(id);
            }
            finally
            {
                _gate.Release();
            }

            throw;
        }

        await _publisher.PublishAsync(new AgvAutoRegistered(EventMetadata.CreateRoot(CorrelationIds.Of("agv", id), _timeProvider), id), cancellationToken).ConfigureAwait(false);
        return AgvLinkContact.Unconfigured;
    }

    /// <summary>種類が決まっていない AGV か（通知を受けて無視するため）。</summary>
    internal bool IsUnconfigured(AgvSerialNumber id) =>
        Locked(() => _unconfigured.Contains(id));

    /// <summary>
    /// AGV の種類の値が変わったので、その AGV の速さと、特殊消耗品受け渡しパネルを走れるかを置き換える。
    /// 次の経路の計算と移動コストの見積もりから効く（もう渡した指示や、立てた計画はそのまま）。
    /// </summary>
    public void UpdateAgvMotion(AgvSerialNumber id, AgvMotion motion, bool canTravelSpecialTransfer)
    {
        ArgumentNullException.ThrowIfNull(motion);
        Locked(() =>
        {
            var entry = _agvs.TryGetValue(id, out var found) ? found : throw new InvalidOperationException($"{id} は登録されていません。");
            entry.Motion = motion.ToMotionProfile();
            entry.CanTravelSpecialTransfer = canTravelSpecialTransfer;
        });
    }

    /// <summary>その AGV の動きの速さ（テストで確かめるため）。</summary>
    internal MotionProfile MotionOf(AgvSerialNumber id) =>
        Locked(() => _agvs[id].Motion);

    /// <summary>
    /// AGV を登録する。速さは移動コストの計算に使う（AGV の種類ごとの設定から渡す）。
    /// コントロールステータスは、保存場所から読む（再起動しても残す）。走行（位置、予約、渡した区間、状態の段階、キャリア、待っているコマンド）を残してあれば、戻す
    /// （docs/domain/system.md「外部とのやり取りと、再起動の決まり」。走っている途中だった AGV は、渡した区間を走り切ってよく、その通り道は予約したまま）。
    /// </summary>
    /// <param name="canTravelSpecialTransfer">特殊消耗品受け渡しパネルを走れるか（AGV の種類ごとの設定。既定は走れない）。</param>
    public void RegisterAgv(AgvSerialNumber id, AgvMotion motion, bool canTravelSpecialTransfer = false)
    {
        ArgumentNullException.ThrowIfNull(motion);
        Locked(() =>
        {
            var entry = new AgvEntry(new AgvTravel(id, _reservations, _commandNumbers.NextNumberOf(id), _fleet.TurnGate()), motion.ToMotionProfile())
            {
                Control = _controlStatuses.StatusOf(id),
                CanTravelSpecialTransfer = canTravelSpecialTransfer,
            };
            if (_agvs.ContainsKey(id))
            {
                throw new InvalidOperationException($"{id} はすでに登録されています。");
            }

            if (_travels.LoadTravels().TryGetValue(id, out var saved))
            {
                entry.Restore(AgvTravelStateJson.Read(saved));

                // 切り離し中（戻す先が決まっていない）の AGV は、マップの上にいないので、予約を戻さない（切り離したときと同じ。2026-12-11 に決定）。
                // 戻す途中（戻す先が決まっている）なら、位置リセットの先を予約したままにする
                if (entry.Control == ControlStatus.Detached && entry.PendingControl is null)
                {
                    _reservations.ReleaseAll(id);
                }
            }

            _agvs.Add(id, entry);

            // 緊急停止中のまま戻したら、長引いたかを、起動した（登録した）時刻から数え直す（止まった時刻は残さない。2026-12-11 に決定）
            if (entry.Travel.Status == AgvState.EmergencyStopped)
            {
                StartStopTimer(entry);
            }

            _unconfigured.Remove(id);
        });
    }

    /// <summary>AGV の行き先（テストで確かめる）。行き先がなければ null。</summary>
    internal PanelId? DestinationOf(AgvSerialNumber id) =>
        Locked(() => Entry(id).Destination);

    /// <summary>
    /// AGV の今の様子。
    /// </summary>
    public AgvView GetAgv(AgvSerialNumber id) =>
        Locked(() => ViewOf(id, Entry(id)));

    /// <summary>
    /// 登録しているすべての AGV の今の様子を、ID の順に返す（画面に出すため）。同じ時点の様子をそろえて読む。
    /// </summary>
    public IReadOnlyList<AgvView> ListAgvs() =>
        Locked<IReadOnlyList<AgvView>>(() => [.. _agvs.OrderBy(pair => pair.Key.Value, StringComparer.Ordinal).Select(pair => ViewOf(pair.Key, pair.Value))]);

    /// <summary>ほかのコンテキストに見せる位置（マップの型で表す）。</summary>
    private static AgvPosition PositionOf(Pose? pose) =>
        pose is null ? AgvPosition.Unknown : AgvPosition.At(new PanelId(pose.NodeId), new Heading(pose.Heading));

    private AgvView ViewOf(AgvSerialNumber id, AgvEntry entry)
    {
        var travel = entry.Travel;
        return new AgvView(id, PositionOf(travel.Position), entry.State, travel.Carrier == CarrierState.Raised, travel.CumulativeDistanceMm, entry.Control)
        {
            StopsAt = travel.Position is null ? AgvPosition.Unknown : PositionOf(travel.PlanningStart),
            CanTravelSpecialTransfer = entry.CanTravelSpecialTransfer,
            CarrierMoving = travel.Carrier is CarrierState.Lowering or CarrierState.Raising,
            HasUnfinishedCommands = travel.HasUnfinishedCommands,
            PanelsInUse = PanelsInUseOf(id, entry),
            Battery = entry.BatteryPercent is { } percent ? BatteryLevel.Of(percent) : BatteryLevel.NotReported,
            ChargingReport = entry.ChargingReport,
            Charging = _charging.ChargingOf(entry),
            ReservedPanels = _reservations.ReservedBy(id),
            ContactMaybeLost = entry.ContactMaybeLost,
            RoutePanels = RoutePanelsOf(travel),
            Manual = entry.ManualActivity,
            Waiting = WaitGraphs.WaitOf(entry, _reservations, _fleet.PassingGate),
        };
    }

    /// <summary>予約しているパネルと、行き先（あれば）。</summary>
    private PanelId[] PanelsInUseOf(AgvSerialNumber id, AgvEntry entry)
    {
        var reserved = _reservations.ReservedBy(id);
        return entry.Destination is { } destination && !reserved.Contains(destination) ? [.. reserved, destination] : reserved.ToArray();
    }

    /// <summary>走る予定の経路（今のパネルから、渡した区間と、まだ渡していない区間をつないで行き先まで）。走る予定がなければ空。</summary>
    private static PanelId[] RoutePanelsOf(AgvTravel travel) =>
        travel.RemainingRoutePanels is { Count: >= 2 } panels ? [.. panels] : [];

    /// <summary>
    /// AGV の今の位置から、パネルまでの移動コスト（所要時間）。経路が見つからなければ null。予約は考えない。
    /// </summary>
    public MoveEstimate EstimateMoveCost(AgvSerialNumber id, PanelId destination)
    {
        return Locked(() =>
        {
            var entry = Entry(id);
            if (entry.Travel.Position is null)
            {
                return MoveEstimate.Unreachable;
            }

            // 経路探索は、マップの版・走れるパネル・今の姿勢・行き先・着いたときの向き・速さだけで決まるので、同じなら覚えた答えを返す
            // （配車は、割り当てのたびに、待っている搬送 × AGV で見積もるため。tests/FlowHub.PerformanceTests/README.md）
            var map = CurrentMap();
            if (!ReferenceEquals(_moveCostsMap, map) || _moveCosts.Count >= MaxRememberedMoveCosts)
            {
                _moveCosts.Clear(); // マップの版が変わった（覚えすぎたときも、捨てて覚え直す）
                _moveCostsMap = map;
            }

            var key = new MoveCostKey(entry.CanTravelSpecialTransfer, entry.Travel.Position, destination, _fleet.GoalHeadingOf(entry, destination), entry.Motion);
            if (!_moveCosts.TryGetValue(key, out var estimate))
            {
                var route = Plan(entry, destination);
                estimate = route.Found ? MoveEstimate.Of(route.Cost) : MoveEstimate.Unreachable;
                _moveCosts[key] = estimate;
            }

            return estimate;
        });
    }

    /// <summary>移動コストの見積もりを覚えておく数の上限（AGV が動くたびに姿勢が変わり、覚えるものが増えるので）。</summary>
    private const int MaxRememberedMoveCosts = 100_000;

    /// <summary>移動コストの見積もりの答えを決める入力（マップの版は別に持つ）。</summary>
    private readonly record struct MoveCostKey(bool CanTravelSpecialTransfer, Pose Start, PanelId Destination, int? GoalHeading, MotionProfile Motion);

    /// <summary>覚えた移動コストの見積もり（ロックの中で読み書きする）と、それを求めたマップの版。</summary>
    private readonly Dictionary<MoveCostKey, MoveEstimate> _moveCosts = [];

    private MapSnapshot? _moveCostsMap;

    /// <summary>
    /// ほかの AGV がそのパネルを予約しているか（充電ポートが使われているかの判断などに使う）。
    /// </summary>
    public bool IsReservedByOther(PanelId panel, AgvSerialNumber self) =>
        Locked(() => _reservations.OwnerOf(panel) is { } owner && owner != self);

    /// <summary>
    /// タイマーなど、リクエストの外で状態を変えたあとに呼ぶ後始末をつなぐ（組み立てが、イベントを届ける処理を渡す）。
    /// </summary>
    public void AttachAfterBackgroundWork(Func<CancellationToken, Task> afterBackgroundWork)
    {
        ArgumentNullException.ThrowIfNull(afterBackgroundWork);
        _afterBackgroundWork = afterBackgroundWork;
    }

    /// <summary>
    /// タイマーの処理（緊急停止が長引いた、充電ピンに止まって決まった時間がたった、待ちの輪が続いた）で起きた例外を渡す口をつなぐ
    /// （組み立てが、ログと画面で知らせる処理を渡す。自動ではやり直さない）。
    /// </summary>
    /// <param name="onFailure">どの処理か（人が読む名前）と、起きた例外を受け取る。</param>
    public void AttachTimerFailures(Func<string, Exception, Task> onFailure) => _timers.AttachFailures(onFailure);

    /// <summary>今走っているタイマーの処理が、すべて終わるまで待つ（テストや、時刻を手で進めるシミュレーションのため）。</summary>
    public Task WhenTimersIdleAsync() => _timers.WhenIdleAsync();

    // ---- 配車などからの頼み ----

    /// <summary>
    /// AGV に搬送があるかを覚える。搬送のある AGV は、通り道を塞いでいても待機パネルへどかさない。変わったら、全台の経路を計画し直し、
    /// 後始末（<see cref="CompleteChangeAsync"/>）を通す。今と同じ値なら何もしない。
    /// </summary>
    /// <exception cref="InvalidOperationException">登録されていない AGV のとき。</exception>
    public async Task SetHasTransportAsync(AgvSerialNumber id, bool hasTransport, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(id);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!_agvs.TryGetValue(id, out var entry))
            {
                throw new InvalidOperationException($"{id} は登録されていません。");
            }

            if (entry.HasTransport == hasTransport)
            {
                return;
            }

            var start = BeginChange();
            entry.HasTransport = hasTransport;
            _fleet.ReplanAll(); // どかせるか・どかせないかが変わった
            await CompleteChangeAsync(start, actor: null, dispatches: true, cancellationToken).ConfigureAwait(false); // 区間の番号の保存も、ここで行う
            WakeAll(); // どの AGV にも、渡すコマンドができたかもしれない
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// 通り道を塞いでいる行き先のない AGV を、待機パネルへどかしてよいかを切り替える。切り替えたら、全台の経路を計画し直し、
    /// 後始末（<see cref="CompleteChangeAsync"/>）を通す。今と同じ値なら何もしない。
    /// </summary>
    public async Task SetEvacuationEnabledAsync(bool enabled, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_fleet.EvacuationEnabled == enabled)
            {
                return;
            }

            var start = BeginChange();
            _fleet.EvacuationEnabled = enabled;
            _fleet.ReplanAll();
            await CompleteChangeAsync(start, actor: null, dispatches: true, cancellationToken).ConfigureAwait(false); // 区間の番号の保存も、ここで行う
            WakeAll(); // どの AGV にも、渡すコマンドができたかもしれない
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>コマンドを待っている要求を、すべての AGV について起こす（ロックの中で呼ぶ。計画を立て直して、渡すコマンドができたかもしれない）。</summary>
    private void WakeAll()
    {
        foreach (var entry in _agvs.Values)
        {
            entry.NotifyChanged();
        }
    }

    /// <summary>
    /// 位置を上書きする（最初の登録も同じ）。指定のパネルをほかの AGV が予約していたら false。
    /// </summary>
    /// <exception cref="InvalidOperationException">切り離し中のとき（切り離しから切り替える操作で、位置を指定する）。</exception>
    /// <exception cref="ArgumentException">位置のパネルが、今のマップにないとき。</exception>
    public Task<bool> ResetPositionAsync(AgvSerialNumber id, KnownAgvPosition position, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(position);
        return ResetPositionAsync(id, new Pose(position.Panel.Value, position.Heading.Degrees), cancellationToken);
    }

    private Task<bool> ResetPositionAsync(AgvSerialNumber id, Pose position, CancellationToken cancellationToken) =>
        RunAsync(id, null, entry =>
        {
            RefuseWhenDetached(entry);
            RequireOnMap(position);
            return entry.ResetPosition(position).Succeeded;
        }, cancellationToken);

    /// <summary>
    /// コントロールステータスを切り替える。切り替えたら、全台の経路を計画し直す。
    /// </summary>
    /// <remarks>
    /// オートと割り当て停止へは、マニュアルで走っている途中（行き先か並べた1つずつの動作が残っている）でなければ、いつでも切り替えられる。
    /// マニュアルとロックへは、待機中か緊急停止中のときだけで、行き先と残りの経路を捨てる。
    /// 切り離しへは、ロック中のときだけで、予約を外す。切り離しからは、位置を指定してもらい、位置リセットの完了の通知を受けたら切り替わる。
    /// </remarks>
    public Task<bool> ChangeControlStatusAsync(AgvSerialNumber id, ControlStatus target, PositionReset position, Action<ControlStatus> checkPermission, CancellationToken cancellationToken) =>
        RunAsync(id, null, entry =>
        {
            ArgumentNullException.ThrowIfNull(position);
            ArgumentNullException.ThrowIfNull(checkPermission);
            checkPermission(entry.Control);
            if (entry.Control == ControlStatus.Detached)
            {
                return LeaveDetached(entry, target, position is PositionResetTo reset ? new Pose(reset.Panel.Value, reset.Heading.Degrees) : null);
            }

            // 切り替えられるかを確かめる（まだ何も変えない）
            switch (target)
            {
                case ControlStatus.Manual or ControlStatus.Locked:
                    if (entry.Travel.Status is not (AgvState.Idle or AgvState.EmergencyStopped))
                    {
                        throw new InvalidOperationException($"{id} は走っていないとき（待機中か緊急停止中）でないため、{target} に切り替えられません（今の状態：{entry.Travel.Status}）。");
                    }

                    break;
                case ControlStatus.Detached:
                    if (entry.Control != ControlStatus.Locked)
                    {
                        throw new InvalidOperationException($"{id} はロック中でないため、切り離しに切り替えられません。");
                    }

                    break;
                case ControlStatus.Auto or ControlStatus.AssignmentPaused:
                    // マニュアルで走っている AGV（行き先へ走っている、並べた1つずつの動作が残っている。緊急停止中で続きが残っているときも）は、
                    // 走り終えるまで断る（渡した区間とシステムの計画が食い違うため。docs/domain/traffic.md「コントロールステータス」。2026-12-17 に決定）
                    if (entry.ManualActivity != ManualActivity.None)
                    {
                        throw new InvalidOperationException($"{id} はマニュアルで走っている途中なので、走り終えてから切り替えてください（{target} に切り替えられません）。");
                    }

                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(target), target, "想定していないコントロールステータスです。");
            }

            // 残してから、メモリーを変える（残せなければ、例外のまま何も変えない。docs/domain/system.md「状態を変える処理の順番」）
            SetControl(entry, target);
            switch (target)
            {
                case ControlStatus.Manual or ControlStatus.Locked:
                    // 緊急停止中で行き先が残っていたら、行き先と残りの経路を捨てる（システムの判断では、もう動かさないため）
                    entry.DropDestination();
                    break;
                case ControlStatus.Detached:
                    _reservations.ReleaseAll(id);
                    break;
                case ControlStatus.Auto or ControlStatus.AssignmentPaused:
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(target), target, "想定していないコントロールステータスです。");
            }

            _fleet.ReplanAll();
            return true;
        }, cancellationToken);

    /// <summary>
    /// コントロールステータスを、再起動しても残るように保存してから変える（残せなければ、例外のまま変えない）。
    /// </summary>
    private void SetControl(AgvEntry entry, ControlStatus status)
    {
        _controlStatuses.Save(entry.Travel.Id, status);
        entry.Control = status;
    }

    /// <summary>切り離しから切り替える。位置リセットを送り、完了の通知を受けたら切り替わる。</summary>
    private bool LeaveDetached(AgvEntry entry, ControlStatus target, Pose? position)
    {
        if (target == ControlStatus.Detached)
        {
            return true;
        }

        if (position is null)
        {
            throw new ArgumentException($"{entry.Travel.Id} を切り離しから切り替えるには、位置（パネルと絶対角度）を指定してください。", nameof(position));
        }

        RequireOnMap(position);

        if (!entry.ResetPosition(position).Succeeded)
        {
            return false;
        }

        entry.PendingControl = target;
        return true;
    }

    /// <summary>新しいマップの版を公開したあとに、全台の経路を新しい版で計画し直す。</summary>
    public async Task MapPublishedAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var start = BeginChange();
            // まだ渡していない経路は、前の版のものなので捨てる（止まっている AGV は計画し直さないので、残すと、アラームクリアのあとに前の版の経路を渡してしまう）
            foreach (var entry in _agvs.Values)
            {
                entry.Travel.DropRemainingRoute();
            }

            _fleet.ReplanAll();
            await CompleteChangeAsync(start, null, dispatches: true, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// AGV をパネルへ動かす。その AGV を今の計画の一番あとに1台だけ足し（足せなければ、全台の経路を計画し直し）、
    /// パネルごとの通る順番を守らせて走らせる。着いたら <see cref="AgvArrived"/> で知らせる。
    /// </summary>
    /// <param name="neededBy">搬送の必要時刻（計画の順番に使う）。搬送のない移動は null。</param>
    /// <param name="correlationId">一連の流れの ID（例：搬送 ID）。このあとのイベントに付ける。</param>
    public Task<MoveResult> MoveAgvAsync(AgvSerialNumber id, PanelId destination, MoveDeadline neededBy, string correlationId, CancellationToken cancellationToken) =>
        RunAsync(id, correlationId, entry => Move(entry, destination, neededBy, forTransport: false), cancellationToken);

    public Task<MoveResult> MoveAgvForTransportAsync(AgvSerialNumber id, PanelId destination, MoveDeadline neededBy, string correlationId, CancellationToken cancellationToken) =>
        RunAsync(id, correlationId, entry => Move(entry, destination, neededBy, forTransport: true), cancellationToken);

    /// <summary>
    /// AGV をパネルへ動かす（ロックの中で）。forTransport なら、その前に搬送があることを覚える（どかしてよいかが変わる。動かすなら、
    /// その計画に含まれるので、搬送があることのためだけに計画を立て直さない）。
    /// </summary>
    private MoveResult Move(AgvEntry entry, PanelId destination, MoveDeadline neededBy, bool forTransport)
    {
        ArgumentNullException.ThrowIfNull(neededBy);
        if (!entry.IsSystemControlled)
        {
            // システムの判断からの頼み（配車の搬送・寄せ・充電・止める先）が、切り替えと入れ違いに届くことがある。例外にせず、結果で断る（2026-12-21）
            return MoveResult.NotSystemControlled;
        }

        var id = entry.Travel.Id;
        var transportNoticed = forTransport && !entry.HasTransport;
        if (forTransport)
        {
            entry.HasTransport = true;
        }

        var travel = entry.Travel;
        if (travel.Position?.NodeId == destination.Value && travel.RemainingSections.Count == 0 && travel.CommittedCommands.Count == 0)
        {
            entry.DropDestination(); // 塞がれて待っていた前の行き先は、新しい頼みで置き換わった（残すと、道が空いたときに走り出す）
            if (transportNoticed)
            {
                _fleet.ReplanAll(); // どかしてよいかが変わった（搬送があることを知らせたときと同じ）
            }

            entry.PendingEvents.Add(metadata => new AgvArrived(metadata, id, destination));
            return MoveResult.AlreadyThere;
        }

        entry.Destination = destination;
        entry.NeededBy = neededBy is MoveNeededBy deadline ? deadline.Time : null;
        entry.RequestOrder = ++_requestOrder;
        if (!_fleet.TryAddToPlan(entry))
        {
            _fleet.ReplanAll();
        }

        if (entry.Destination is null)
        {
            return MoveResult.AlreadyThere; // 計画したら、もう行き先にいて、走ることがなかった
        }

        switch (entry.PlanStatus)
        {
            case PlanStatus.NoRoute:
                entry.Destination = null;
                return MoveResult.NoRoute;
            case PlanStatus.Blocked:
                return MoveResult.Waiting;
            case PlanStatus.Planned or PlanStatus.Stays or null:
                return MoveResult.Started; // 計画できた。キャリアが下がっている（止まり続ける）か、障害物にしたときも、計画で動かすまで待つ
            default:
                throw new InvalidOperationException($"想定していない計画の結果です：{entry.PlanStatus}");
        }
    }

    /// <summary>
    /// AGV を止める（搬送の取りやめなど）。行き先とまだ渡していないコマンドを取り下げ、AGV が受け取ったコマンドを終えたところで止まる。
    /// 止まったパネル以外の予約を外して、全台の経路を計画し直す。着いたことは知らせない。
    /// </summary>
    /// <exception cref="InvalidOperationException">システムが動かす AGV（オートか割り当て停止）でないとき。</exception>
    public Task StopAgvAsync(AgvSerialNumber id, string correlationId, CancellationToken cancellationToken) =>
        RunAsync(id, correlationId, entry =>
        {
            RefuseUnlessSystemControlled(entry);
            entry.CancelRoute(); // 逃がしている途中なら、逃がす先も忘れる（障害物のままにしない）
            _fleet.ReplanAll();
            return true;
        }, cancellationToken);

    /// <summary>
    /// キャリアを下げる。高さはマップの設定から読む（設定されていなければ、AGV に測定させる）。
    /// </summary>
    public Task LowerCarrierAsync(AgvSerialNumber id, string correlationId, CancellationToken cancellationToken) =>
        RunAsync(id, correlationId, entry =>
        {
            RefuseUnlessSystemControlled(entry);
            LowerCarrier(entry);
            return true;
        }, cancellationToken);

    private void LowerCarrier(AgvEntry entry)
    {
        var panelId = new PanelId(entry.Travel.Position?.NodeId ?? throw new InvalidOperationException($"{entry.Travel.Id} は位置がわかりません。"));
        var panel = CurrentMap().Panels.Single(p => p.Id == panelId);
        entry.Travel.LowerCarrier(panel, _mapStore.CarrierHeightOf(panelId) is CarrierHeightSetting height ? height.HeightMm : null);
    }

    /// <summary>
    /// キャリアを上げる。
    /// </summary>
    public Task RaiseCarrierAsync(AgvSerialNumber id, string correlationId, CancellationToken cancellationToken) =>
        RunAsync(id, correlationId, entry =>
        {
            RefuseUnlessSystemControlled(entry);
            entry.Travel.RaiseCarrier();
            return true;
        }, cancellationToken);

    /// <summary>
    /// 緊急停止する。切り離し中のほかは、どのステータスでも受け付ける。
    /// </summary>
    public Task EmergencyStopAsync(AgvSerialNumber id, CancellationToken cancellationToken) =>
        RunAsync(id, null, entry =>
        {
            RefuseWhenDetached(entry);
            entry.Travel.EmergencyStop();
            return true;
        }, cancellationToken);

    /// <summary>
    /// アラームクリアする。完了の通知を受けたら <see cref="AgvResumed"/> で知らせる。ロック中と切り離し中は受け付けない。
    /// </summary>
    public Task ClearAlarmAsync(AgvSerialNumber id, CancellationToken cancellationToken) =>
        RunAsync(id, null, entry =>
        {
            if (entry.Control is ControlStatus.Locked or ControlStatus.Detached)
            {
                throw new InvalidOperationException($"{id} は {entry.Control} のため、アラームクリアを受け付けません。");
            }

            entry.Travel.ClearAlarm();
            return true;
        }, cancellationToken);

    /// <summary>システムの判断で動かすコマンド（移動、キャリアの上げ下げ）は、オートか割り当て停止のときだけ受け付ける。</summary>
    private static void RefuseUnlessSystemControlled(AgvEntry entry)
    {
        if (!entry.IsSystemControlled)
        {
            throw new InvalidOperationException($"{entry.Travel.Id} は {entry.Control} のため、システムの判断では動かせません。");
        }
    }

    private static void RefuseWhenDetached(AgvEntry entry)
    {
        if (entry.Control == ControlStatus.Detached)
        {
            throw new InvalidOperationException($"{entry.Travel.Id} は切り離し中のため、コマンドを受け付けません。");
        }
    }

    /// <summary>位置のパネルが、今のマップにあることを確かめる。</summary>
    private void RequireOnMap(Pose position)
    {
        var map = CurrentMap();
        var panel = new PanelId(position.NodeId);
        if (!map.Panels.Any(p => p.Id == panel))
        {
            throw new ArgumentException($"パネル {position.NodeId} は、今のマップにありません。", nameof(position));
        }

        // 行き止まりのパネルは、前進でだけ入り、後退でだけ出て、回転できない。ほかの向きでは動けないので、置かせない
        if (!map.AllowsHeadingAt(panel, new Heading(position.Heading)))
        {
            throw new ArgumentException(
                $"パネル {position.NodeId} は行き止まり（受け渡しパネルか待機パネル）なので、向きは入ってくる向きの {map.EntryHeadingOf(panel).Degrees}度にしてください。",
                nameof(position));
        }
    }

    // ---- マニュアルのコマンド（画面から） ----

    /// <summary>
    /// マニュアルで、行き先のパネルを指定して走らせる。経路はシステムが求め、全台の計画で一番先に計画する。
    /// 今はほかの AGV に塞がれていて行けないときと、マップの上に経路がないときは、受け付けない。着いても、着いたことは知らせない。
    /// </summary>
    /// <param name="arrival">
    /// 着いたときの向き（0・90・180・270度のどれか）。指定しなければ null で、向きは問わない。
    /// 今いるパネルで向きだけが違えば、その場で向きを合わせる。特殊消耗品受け渡しパネルでは、キャリアを下ろす角度と違う向きは受け付けない。
    /// </param>
    /// <exception cref="InvalidOperationException">マニュアルでないとき。待機中でない（走っている途中、緊急停止中など）とき。キャリアが上がっていないとき。</exception>
    /// <exception cref="ArgumentOutOfRangeException">特殊消耗品受け渡しパネルでないのに、着いたときの向きが 0・90・180・270度のどれでもないとき。</exception>
    public Task<ManualMoveResult> ManualMoveAsync(AgvSerialNumber id, PanelId destination, Heading? arrival, CancellationToken cancellationToken) =>
        RunAsync(id, CorrelationIds.Of("manual", id), entry =>
        {
            RequireManual(entry);
            var travel = entry.Travel;
            if (travel.Status != AgvState.Idle || entry.Destination is not null)
            {
                throw new InvalidOperationException($"{id} は待機中でないため、行き先を受け付けません（今の状態：{travel.Status}）。");
            }

            var arrivalHeading = arrival?.Degrees;
            if (arrivalHeading is not null)
            {
                if (SpecialPanelHeadings().TryGetValue(destination.Value, out var lowering))
                {
                    if (lowering != arrivalHeading)
                    {
                        return ManualMoveResult.ArrivalHeadingNotAllowed;
                    }
                }
                else if (arrivalHeading is not (0 or 90 or 180 or 270))
                {
                    throw new ArgumentOutOfRangeException(nameof(arrival), arrivalHeading, "着いたときの向きは、0・90・180・270度のどれかにしてください（ラインを読み取って回るため）。");
                }
            }

            if (travel.Position!.NodeId == destination.Value && (arrivalHeading is null || travel.Position.Heading == arrivalHeading))
            {
                return ManualMoveResult.AlreadyThere;
            }

            if (travel.Carrier != CarrierState.Raised)
            {
                throw new InvalidOperationException($"{id} はキャリアが上がっていないため、走らせられません。");
            }

            entry.SetManualDestination(destination, arrivalHeading);
            entry.NeededBy = null;
            entry.RequestOrder = ++_requestOrder;
            _fleet.ReplanAll();

            switch (entry.PlanStatus)
            {
                case PlanStatus.NoRoute:
                    entry.DropDestination();
                    return ManualMoveResult.NoRoute;
                case PlanStatus.Blocked:
                    entry.DropDestination();
                    _fleet.ReplanAll(); // 待たないので、行き先のない AGV として計画し直す
                    return ManualMoveResult.Blocked;
                case PlanStatus.Planned or PlanStatus.Stays or null:
                    return ManualMoveResult.Started;
                default:
                    throw new InvalidOperationException($"想定していない計画の結果です：{entry.PlanStatus}");
            }
        }, cancellationToken);

    /// <summary>
    /// マニュアルで、1つずつの動作を送る。前の動作が終わる前なら、後ろに並べる（渡すときに予約が取れなければ、そこで止めて残りを捨て、
    /// <see cref="ManualStepsDropped"/> で知らせる）。全台の計画の通る順番には従わず、予約だけで守る。
    /// </summary>
    /// <exception cref="InvalidOperationException">マニュアルでないとき。行き先へ走っている途中や、緊急停止中などのとき。キャリアが上がっていないとき。</exception>
    public Task<ManualStepResult> ManualStepAsync(AgvSerialNumber id, ManualStep step, CancellationToken cancellationToken) =>
        RunAsync(id, CorrelationIds.Of("manual", id), entry =>
        {
            ArgumentNullException.ThrowIfNull(step);
            RequireManual(entry);
            var travel = entry.Travel;
            if (entry.Destination is not null || travel.Status is not (AgvState.Idle or AgvState.Moving))
            {
                throw new InvalidOperationException($"{id} は行き先へ走っている途中か、待機中でないため、1つずつの動作を受け付けません（今の状態：{travel.Status}）。");
            }

            if (ManualStepBuilder.Build(CurrentMap(), travel.RouteEnd, step, entry.CanTravelSpecialTransfer) is not { } section)
            {
                return ManualStepResult.NotAllowed;
            }

            var queued = travel.HasRoute;
            travel.AppendSection(section);
            if (!queued && !travel.TryDispatchNext())
            {
                travel.SetRoute([]); // すぐに渡せるのに予約が取れない
                return ManualStepResult.Blocked;
            }

            _manualStepsChanged = true;
            return ManualStepResult.Accepted;
        }, cancellationToken);

    /// <summary>マニュアルで、キャリアを下げる。高さはマップの設定から読む（設定されていなければ、AGV に測定させる）。</summary>
    /// <exception cref="InvalidOperationException">マニュアルでないとき。</exception>
    public Task ManualLowerCarrierAsync(AgvSerialNumber id, CancellationToken cancellationToken) =>
        RunAsync(id, CorrelationIds.Of("manual", id), entry =>
        {
            RequireManual(entry);
            LowerCarrier(entry);
            return true;
        }, cancellationToken);

    /// <summary>マニュアルで、キャリアを上げる。</summary>
    /// <exception cref="InvalidOperationException">マニュアルでないとき。</exception>
    public Task ManualRaiseCarrierAsync(AgvSerialNumber id, CancellationToken cancellationToken) =>
        RunAsync(id, CorrelationIds.Of("manual", id), entry =>
        {
            RequireManual(entry);
            entry.Travel.RaiseCarrier();
            return true;
        }, cancellationToken);

    private static void RequireManual(AgvEntry entry)
    {
        if (entry.Control != ControlStatus.Manual)
        {
            throw new InvalidOperationException($"{entry.Travel.Id} はマニュアルでないため、マニュアルのコマンドを受け付けません（今のステータス：{entry.Control}）。");
        }
    }

    // ---- AGV からのリクエストと通知（AGV との通信の部分から呼ぶ） ----

    /// <summary>登録されている AGV か。</summary>
    internal bool IsRegistered(AgvSerialNumber id) =>
        Locked(() => _agvs.ContainsKey(id));

    /// <summary>
    /// 次に状態が変わったときに完了する。コマンドを取りに来た GET が、渡すコマンドができるのを待つのに使う。
    /// 取り逃しのないよう、コマンドを取り出す前に呼んでおく。
    /// </summary>
    internal Task NextChangeAsync(AgvSerialNumber id) =>
        Locked(() => Entry(id).Changed.Task);

    // コマンドや位置を取り出すだけの処理では、待っている GET を起こさない（起こすと、取りに来るたびに起き続けるため）
    internal Task<IReadOnlyList<AgvCommand>> HandleCommandRequestAsync(AgvSerialNumber id, long lastReceived, CancellationToken cancellationToken) =>
        RunAsync<IReadOnlyList<AgvCommand>>(id, null, entry =>
        {
            if (entry.IsDetachedForGood)
            {
                return [];
            }

            if (lastReceived == -1)
            {
                // 前回受け取った番号なしで取りに来た：AGV を再起動したので、通知の連番は、1 から数え直す（docs/agv-protocol.md「通知の連番」）
                entry.ReportSequences = AgvReportSequences.None;
            }

            var hadRoute = entry.Travel.HasRoute;
            var request = entry.Travel.HandleCommandRequest(lastReceived);
            if (hadRoute && entry.NeedsRoute)
            {
                // 受け取っていなかった区間を取り下げ、その続きの経路も捨てた。今いるところから求め直して、渡せる区間をこの応答で渡す
                _fleet.ReplanAll();
                request = request with { Commands = entry.Travel.HandleCommandRequest(lastReceived).Commands };
            }

            switch (request.Recount)
            {
                case NoNumberRecount:
                    break;
                case NumbersRecounted recounted:
                    entry.PendingEvents.Add(metadata => new AgvCommandNumbersRecounted(metadata, id, recounted.LastIssued, recounted.LastReceived));
                    break;
                default:
                    throw new InvalidOperationException($"想定していない番号の数え直しです：{request.Recount}");
            }

            return request.Commands;
        }, cancellationToken, wakesPollers: false, fromAgv: true);

    internal Task<Pose?> HandlePositionRequestAsync(AgvSerialNumber id, CancellationToken cancellationToken) =>
        RunAsync(id, null, entry => entry.Travel.OnPositionRequest(), cancellationToken, wakesPollers: false, fromAgv: true);

    /// <summary>動作コマンドの受信の完了の通知。ログに残すだけで、状態は変えない（受信は GET の番号で判断する）。</summary>
    internal Task<NotificationOutcome> HandleMotionReceivedAsync(AgvSerialNumber id, CancellationToken cancellationToken) =>
        RunAsync(id, null, _ => NotificationOutcome.Logged, cancellationToken, fromAgv: true);

    internal Task<NotificationOutcome> HandleMoveCompletedAsync(
        AgvSerialNumber id, long number, MoveDirection direction, PanelId arrived, CancellationToken cancellationToken) =>
        RunAsync(id, null, entry => Judge(entry, AgvReportKind.Moved, number, AfterStep(entry, entry.Travel.OnMoveCompleted(number, direction, arrived))), cancellationToken, fromAgv: true);

    internal Task<NotificationOutcome> HandleRotationCompletedAsync(AgvSerialNumber id, long number, int reportedHeading, CancellationToken cancellationToken) =>
        RunAsync(id, null, entry => Judge(entry, AgvReportKind.Rotated, number, AfterStep(entry, entry.Travel.OnRotationCompleted(number, reportedHeading))), cancellationToken, fromAgv: true);

    internal Task<NotificationOutcome> HandleCarrierLoweredAsync(AgvSerialNumber id, long number, CancellationToken cancellationToken) =>
        RunAsync(id, null, entry => Judge(entry, AgvReportKind.CarrierLowered, number, Announce(entry, entry.Travel.OnCarrierLowered(number), metadata => new CarrierLowered(metadata, id))), cancellationToken, fromAgv: true);

    internal Task<NotificationOutcome> HandleCarrierRaisedAsync(AgvSerialNumber id, long number, CancellationToken cancellationToken) =>
        RunAsync(id, null, entry => Judge(entry, AgvReportKind.CarrierRaised, number, RequestReplan(Announce(entry, entry.Travel.OnCarrierRaised(number), metadata => new CarrierRaised(metadata, id)))), cancellationToken, fromAgv: true);

    internal Task<NotificationOutcome> HandleCarrierHeightMeasuredAsync(AgvSerialNumber id, long number, int heightMm, CancellationToken cancellationToken) =>
        RunAsync(id, null, entry =>
        {
            var outcome = entry.Travel.OnCarrierHeightMeasured(number, heightMm);
            if (outcome == NotificationOutcome.Accepted)
            {
                var panel = new PanelId(entry.Travel.Position!.NodeId);
                switch (_mapStore.SetCarrierHeight(panel, heightMm, _timeProvider.GetUtcNow()))
                {
                    case CarrierHeightSaveResult.Saved:
                    case CarrierHeightSaveResult.Superseded:
                        break;
                    case CarrierHeightSaveResult.NoMap:
                    case CarrierHeightSaveResult.NotTransferPanel:
                        // 受け渡しパネルで下げているときだけ測るので、ここへは来ない（来たら、記録と現場がずれている）
                        throw new InvalidOperationException($"AGV {id} が測ったキャリアの高さを、{panel} に設定できません。公開中のマップの受け渡しパネルではありません。");
                    default:
                        throw new InvalidOperationException("知らない、キャリアの高さの設定の結果です。");
                }
            }

            return Judge(entry, AgvReportKind.CarrierHeightMeasured, number, outcome);
        }, cancellationToken, fromAgv: true);

    /// <param name="sequence">通知の連番（受けたら、これより前に送られたエラーを古いものとして捨てる）。</param>
    internal Task<NotificationOutcome> HandleAlarmClearedAsync(AgvSerialNumber id, long number, AgvReportSequence sequence, CancellationToken cancellationToken) =>
        RunAsync(id, null, entry => Cleared(entry, sequence, Judge(entry, AgvReportKind.AlarmCleared, number, RequestReplan(Announce(entry, entry.Travel.OnAlarmCleared(number), metadata => new AgvResumed(metadata, id))))), cancellationToken, fromAgv: true);

    /// <param name="sequence">通知の連番（受けたら、これより前に送られたエラーを古いものとして捨てる）。</param>
    internal Task<NotificationOutcome> HandlePositionResetCompletedAsync(AgvSerialNumber id, long number, AgvReportSequence sequence, CancellationToken cancellationToken) =>
        RunAsync(id, null, entry =>
        {
            if (entry.Travel.AwaitsPositionReset(number) && entry.PendingControl is { } pending)
            {
                // 切り離しから切り替える位置リセットが済んだので、切り替える。切り替えを残してから、位置リセットの完了を受ける
                // （残せなければ、例外のまま何も変えない。AGV が完了を送り直せば、また受ける。docs/domain/system.md「状態を変える処理の順番」）
                SetControl(entry, pending);
                entry.PendingControl = null;
            }

            var outcome = entry.Travel.OnPositionResetCompleted(number);

            return Cleared(entry, sequence, Judge(entry, AgvReportKind.PositionResetCompleted, number, RequestReplan(Announce(entry, outcome, metadata => new AgvPositionResetCompleted(metadata, id)))));
        }, cancellationToken, fromAgv: true);

    /// <param name="sequence">通知の連番（同じエラーの送り直しと、エラーを解いた通知より前に送られたエラーは、捨てる）。</param>
    internal Task<NotificationOutcome> HandleAgvErrorAsync(AgvSerialNumber id, AgvReportedError kind, AgvReportSequence sequence, CancellationToken cancellationToken) =>
        RunAsync(id, null, entry =>
        {
            var (verdict, next) = entry.ReportSequences.JudgeError(sequence);
            if (verdict != SequenceVerdict.Accepted)
            {
                return IgnoredBySequence(entry, AgvReportKind.Error, sequence, verdict);
            }

            entry.ReportSequences = next;
            if (entry.IsDetachedForGood)
            {
                // 切り離し中（戻す先が決まっていない）の AGV は、マップの上にいないので、異常にせず、ログにだけ出す（2026-12-21）。
                // 戻す位置リセットを待っている途中は、位置リセットを送っているので、今までどおり異常にする
                var number = sequence is AgvReportSequence.Numbered { Value: var value } ? value : 0;
                return Judge(entry, AgvReportKind.Error, number, NotificationOutcome.IgnoredDetached);
            }

            return entry.Travel.OnAgvError(kind);
        }, cancellationToken, fromAgv: true);

    /// <param name="sequence">通知の連番（同じか、受けた充電残量より古い連番なら、捨てる）。</param>
    internal Task HandleBatteryChangedAsync(AgvSerialNumber id, int percent, AgvChargingReport charging, AgvReportSequence sequence, CancellationToken cancellationToken) =>
        RunAsync(id, null, entry =>
        {
            var (verdict, next) = entry.ReportSequences.JudgeBattery(sequence);
            if (verdict != SequenceVerdict.Accepted)
            {
                IgnoredBySequence(entry, AgvReportKind.Battery, sequence, verdict);
                return false;
            }

            entry.ReportSequences = next;
            entry.BatteryPercent = percent;
            entry.ChargingReport = charging;
            entry.PendingEvents.Add(metadata => new AgvBatteryChanged(metadata, id, percent));
            return true;
        }, cancellationToken, fromAgv: true);

    // ---- 内部 ----

    /// <summary>
    /// ロックを取って、待たずに済む処理をする（読むだけか、登録を変えるだけ。後始末はしない）。後始末やイベントの要る処理は <see cref="RunAsync{T}"/> を通す
    /// （ロックの包みは、この2つの形だけ。R11。2026-12-21）。
    /// </summary>
    private T Locked<T>(Func<T> action)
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

    private void Locked(Action action) => Locked(() =>
    {
        action();
        return true;
    });

    /// <summary>
    /// AGV ごとの処理を1つずつ順に行い、状態の変わり目（止まった、異常になった）と、処理の中で起きたことをイベントで知らせる。
    /// </summary>
    /// <param name="fromAgv">AGV からの GET か通知か（来た時刻を覚え、通信が切れているおそれを解く）。</param>
    private async Task<T> RunAsync<T>(
        AgvSerialNumber id, string? correlationId, Func<AgvEntry, T> action, CancellationToken cancellationToken, bool wakesPollers = true, bool fromAgv = false)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var entry = Entry(id);
            if (correlationId is not null)
            {
                entry.CorrelationId = correlationId;
            }

            var start = BeginChange();
            if (fromAgv)
            {
                NoteContact(entry);
            }

            var before = entry.Travel.Status;
            var result = action(entry);
            var after = entry.Travel.Status;

            if (after == AgvState.EmergencyStopped && before != AgvState.EmergencyStopped)
            {
                entry.PendingEvents.Add(metadata => new AgvStopped(metadata, id));
                StartStopTimer(entry);
            }

            if (after != AgvState.EmergencyStopped)
            {
                entry.StopTimer?.Dispose();
                entry.StopTimer = null;
                entry.StoppedLong = false;
            }

            if (after == AgvState.Error && before != AgvState.Error)
            {
                entry.PendingEvents.Add(metadata => new AgvFaulted(metadata, id));

                // 異常になったら、行き先と残りの経路を捨て、障害物にして、すぐに計画を立て直す
                entry.DropDestination();
                _fleet.ReplanAll();
            }

            await CompleteChangeAsync(start, entry, dispatches: wakesPollers, cancellationToken).ConfigureAwait(false);
            return result;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// 処理の前の様子。後始末で、処理の中で変わったもの（予約を外した充電ポート、新しいコマンドができた AGV）を見つけるのに使う。
    /// </summary>
    private sealed record ChangeStart(
        HashSet<PanelId> ReservedChargingPorts, IReadOnlyDictionary<AgvSerialNumber, long> NextNumbers, IReadOnlyDictionary<AgvSerialNumber, AgvTravelState> Travels);

    /// <summary>処理を始める前の様子を覚える（ロックの中で呼ぶ）。</summary>
    private ChangeStart BeginChange() =>
        new(
            ReservedChargingPorts(),
            _agvs.ToDictionary(pair => pair.Key, pair => pair.Value.Travel.NextNumber),
            _agvs.ToDictionary(pair => pair.Key, pair => pair.Value.Snapshot()));

    /// <summary>
    /// 処理のあとの後始末（ロックの中で呼ぶ）。ロックを取る入り口は、すべてここを通す。
    /// 処理の中で起きたことをイベントで知らせ、区間を渡せる AGV に渡し、待っているコマンドの要求を起こし、空いた充電ポートを知らせる。
    /// </summary>
    /// <param name="actor">処理を頼まれた AGV（タイマーなど、AGV の頼みでないときは null）。</param>
    /// <param name="dispatches">区間を渡すか（コマンドや位置を取り出すだけの処理では、渡さない）。</param>
    private async Task CompleteChangeAsync(ChangeStart start, AgvEntry? actor, bool dispatches, CancellationToken cancellationToken)
    {
        _charging.Watch();
        if (dispatches)
        {
            // マニュアルの1つずつの動作で予約するパネルが変わったら、ほかの AGV はそれを避けて計画し直す。
            // 逃がした AGV が待機パネルに着いたら、もとの行き先へ向かう計画に戻す
            _fleet.RetryRequested &= _agvs.Values.Any(e => e.PlanStatus == PlanStatus.Blocked || e.WasObstacle || e.NeedsRoute);
            if ((_fleet.RetryRequested && _fleet.RetryRestLeft == TimeSpan.Zero)
                || _manualStepsChanged || _escapeFinished || WaitsForStandingAgv())
            {
                _fleet.ReplanAll();
            }

            if (_fleet.RetryRequested)
            {
                StartRetryTimer(); // 続けて立て直しすぎないように休んでいる。ほかにきっかけがなくても、休み終わったら試す
            }

            _manualStepsChanged = false;
            _escapeFinished = false;
            _fleet.DispatchAll();
            DropBlockedManualSteps();
        }

        _waitCycles.Watch();

        SaveAdvancedNumbers(start);
        SaveChangedTravels(start);

        // 立て直しで出た知らせ（寄り道など）も、この回のうちに届ける。番号を保存してから公開する
        await PublishPendingEventsAsync(cancellationToken).ConfigureAwait(false);

        // コマンドを待っている要求を起こす。頼まれた AGV は、区間を渡す処理のときに起こす
        // （コマンドや位置を取り出すだけの処理で起こすと、取りに来るたびに起き続けるため）。ほかの AGV は、新しいコマンドができたときに起こす
        foreach (var (id, entry) in _agvs)
        {
            var gotCommand = start.NextNumbers.TryGetValue(id, out var numberBefore) && entry.Travel.NextNumber != numberBefore;
            if (entry == actor ? dispatches : gotCommand)
            {
                entry.NotifyChanged();
            }
        }

        // 充電ポートの予約を外したら、空いたことを知らせる（充電ポートが空くのを待っている AGV がいるかもしれない）
        foreach (var port in start.ReservedChargingPorts.Except(ReservedChargingPorts()))
        {
            var metadata = EventMetadata.CreateRoot(CorrelationIds.Of("charging-port", port), _timeProvider);
            await _publisher.PublishAsync(new ChargingPortReleased(metadata, port), cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 走る予定のない（そこに止まり続ける）AGV を待っている AGV がいるか。待っていても空かないので、計画を立て直す
    /// （相手が着く前に通り抜ける計画でも、相手の区間の予約が先なら、着くまで待つことになる）。塞がれていて行けないとわかっている AGV は数えない。
    /// </summary>
    private bool WaitsForStandingAgv() =>
        WaitGraphs.Of(_agvs.Values.Where(e => e.PlanStatus != PlanStatus.Blocked), _reservations, _fleet.PassingGate).Values
            .SelectMany(others => others)
            .Any(other => _agvs.TryGetValue(other, out var entry) && !entry.Travel.HasRoute);

    /// <summary>処理の中で起きたこと（AGV ごとの知らせと、待ちの輪の知らせ）を公開して忘れる（ロックの中で呼ぶ）。</summary>
    private async Task PublishPendingEventsAsync(CancellationToken cancellationToken)
    {
        foreach (var entry in _agvs.Values)
        {
            foreach (var create in entry.PendingEvents)
            {
                var metadata = EventMetadata.CreateRoot(entry.CorrelationId ?? CorrelationIds.Of("agv", entry.Travel.Id), _timeProvider);
                await _publisher.PublishAsync(create(metadata), cancellationToken).ConfigureAwait(false);
            }

            entry.PendingEvents.Clear();
        }

        foreach (var systemEvent in _waitCycles.PendingEvents)
        {
            await _publisher.PublishAsync(systemEvent, cancellationToken).ConfigureAwait(false);
        }

        _waitCycles.ClearEvents();
    }

    /// <summary>
    /// 番号を付けたら、再起動しても続きから数えられるように保存する（ロックの中で呼ぶ）。頼まれた AGV だけでなく、
    /// 処理の中で番号が進んだ AGV すべて（計画の立て直しや、区間を渡したほかの AGV も）。
    /// </summary>
    private void SaveAdvancedNumbers(ChangeStart start)
    {
        foreach (var (id, entry) in _agvs)
        {
            if (!start.NextNumbers.TryGetValue(id, out var before) || entry.Travel.NextNumber != before)
            {
                _commandNumbers.Save(id, entry.Travel.NextNumber);
            }
        }
    }

    /// <summary>
    /// 走行（位置、予約、渡した区間、状態の段階、キャリア、待っているコマンド）が変わった AGV のぶんを、再起動しても戻せるように、まとめて保存する（ロックの中で呼ぶ。番号の保存のあと）。
    /// 予約はほかの AGV と分け合うので、処理の中で変わった AGV すべてを1回で残す。保存に失敗したら、番号の保存と同じく例外をそのまま投げる
    /// （覚えたイベントは公開しないまま残り、次の後始末で公開する）。
    /// </summary>
    private void SaveChangedTravels(ChangeStart start)
    {
        var changed = new Dictionary<AgvSerialNumber, string>();
        foreach (var (id, entry) in _agvs)
        {
            var now = entry.Snapshot();
            if (!start.Travels.TryGetValue(id, out var before) || before != now)
            {
                changed[id] = AgvTravelStateJson.Write(now);
            }
        }

        if (changed.Count > 0)
        {
            _travels.SaveTravels(changed);
        }
    }

    /// <summary>
    /// 前進・後退・回転の完了を受け付けたあと、頼まれたパネルに着いて経路を走り終えていたら、着いたことを知らせる。
    /// </summary>
    private NotificationOutcome AfterStep(AgvEntry entry, NotificationOutcome outcome)
    {
        var travel = entry.Travel;
        if (outcome == NotificationOutcome.Accepted
            && entry.EscapingTo is { } standby
            && !travel.HasRoute
            && travel.Position?.NodeId == standby.Value)
        {
            entry.EscapingTo = null; // 逃がす先に着いた。もとの行き先へ向かう計画に戻す
            _escapeFinished = true;
            return outcome;
        }

        if (outcome == NotificationOutcome.Accepted
            && entry.Destination is { } destination
            && !travel.HasRoute
            && travel.Position?.NodeId == destination.Value)
        {
            entry.Arrive();
        }

        if (outcome == NotificationOutcome.Accepted && entry.IsManualStepping)
        {
            _manualStepsChanged = true; // 1つずつの動作を終えた（パネルが空いたかもしれない）
        }

        if (outcome == NotificationOutcome.Accepted && (entry.Destination is null || (entry.PlanStatus == PlanStatus.Blocked && !travel.HasRoute)))
        {
            _fleet.RetryRequested = true; // 着いた（道が空いたかもしれない）か、ほかの AGV を通すために待機パネルへ退き終えた（もう行き先へ行けるかもしれない）
        }

        return outcome;
    }

    /// <summary>止まっていた AGV が再開した（道が空いたかもしれない）ので、塞がれて待っている AGV がいれば計画を立て直す。</summary>
    private NotificationOutcome RequestReplan(NotificationOutcome outcome)
    {
        if (outcome == NotificationOutcome.Accepted)
        {
            _fleet.RetryRequested = true;
        }

        return outcome;
    }

    /// <summary>特殊消耗品受け渡しパネルと、そのキャリアを下ろす角度。</summary>
    private IReadOnlyDictionary<string, int> SpecialPanelHeadings() => _map.SpecialPanelHeadings();

    /// <summary>予約されている充電ポート（充電ピンのあるパネル）。</summary>
    private HashSet<PanelId> ReservedChargingPorts() => _map.ReservedChargingPorts(_reservations);

    /// <summary>
    /// マニュアルで並べた1つずつの動作を、渡そうとしたのに予約が取れなかった AGV は、そこで止めて残りを捨て、知らせる（後始末で公開する）。
    /// </summary>
    private void DropBlockedManualSteps()
    {
        foreach (var entry in _agvs.Values)
        {
            var travel = entry.Travel;
            if (!entry.IsManualStepping || travel.Status != AgvState.Moving || travel.HasActiveSection || travel.RemainingSections.Count == 0)
            {
                continue;
            }

            travel.SetRoute([]);
            var agv = travel.Id;
            entry.PendingEvents.Add(metadata => new ManualStepsDropped(metadata, agv));
        }
    }

    /// <summary>
    /// AGV から GET か通知が来た（ロックの中で呼ぶ）。来た時刻を覚え、通信が切れているおそれがあったら解いて知らせる（割り当ての候補に戻す）。
    /// 見張りのタイマーがなければかける（来るたびにはかけ直さない。たったときに、最後に来た時刻から数え直す）。
    /// </summary>
    private void NoteContact(AgvEntry entry)
    {
        entry.LastContact = _timeProvider.GetUtcNow();
        if (entry.ContactMaybeLost)
        {
            entry.ContactMaybeLost = false;
            var agv = entry.Travel.Id;
            entry.PendingEvents.Add(metadata => new AgvContactRestored(metadata, agv));
        }

        entry.ContactTimer ??= StartContactTimer(entry, _planning.ContactLossAfter);
    }

    private ITimer StartContactTimer(AgvEntry entry, TimeSpan dueTime) =>
        _timers.Start($"通信が切れているおそれの見張り（{entry.Travel.Id}）", dueTime, () => OnContactSilent(entry));

    /// <summary>
    /// 見張りのタイマーがたった（タイマーから、ロックの中で）。最後に来てから決めた時間たっていれば、通信が切れているおそれにして知らせる（1回）。
    /// 予約と今の搬送はそのまま（現物を確かめずに外さない。基本の原則1・2）。まだなら、残りの時間でかけ直す。登録を外した AGV なら何もしない。
    /// </summary>
    private TimerFollowUp OnContactSilent(AgvEntry entry)
    {
        entry.ContactTimer?.Dispose();
        entry.ContactTimer = null;
        if (!_agvs.TryGetValue(entry.Travel.Id, out var current) || current != entry || entry.LastContact is not { } last || entry.ContactMaybeLost)
        {
            return TimerFollowUp.Nothing;
        }

        var silent = _timeProvider.GetUtcNow() - last;
        if (silent < _planning.ContactLossAfter)
        {
            entry.ContactTimer = StartContactTimer(entry, _planning.ContactLossAfter - silent);
            return TimerFollowUp.Nothing;
        }

        entry.ContactMaybeLost = true;
        var agv = entry.Travel.Id;
        entry.PendingEvents.Add(metadata => new AgvContactLost(metadata, agv, last));
        return TimerFollowUp.Complete;
    }

    /// <summary>塞がれて待っている AGV の試し直しを休み終わったら、試し直す（もうタイマーをかけていれば、何もしない）。</summary>
    private void StartRetryTimer() =>
        _retryTimer ??= _timers.Start("塞がれて待っている AGV の計画の試し直し", _fleet.RetryRestLeft, () =>
        {
            _retryTimer?.Dispose();
            _retryTimer = null;
            return TimerFollowUp.CompleteAndDispatch; // 試し直すかは、後始末が決める（まだ休んでいれば、かけ直す）
        });

    /// <summary>
    /// 緊急停止になったら、設定の時間（既定1分）たっても再開しなければ、障害物にして計画を立て直す。
    /// </summary>
    private void StartStopTimer(AgvEntry entry)
    {
        entry.StopTimer?.Dispose();
        entry.StopTimer = _timers.Start($"緊急停止が長引いたときの計画の立て直し（{entry.Travel.Id}）", _planning.EmergencyStopReplanDelay, () => OnStoppedLong(entry));
    }

    /// <summary>
    /// 緊急停止が長引いた（タイマーから、ロックの中で）。障害物にして計画を立て直す。もう再開していたら、何もしない。
    /// </summary>
    private TimerFollowUp OnStoppedLong(AgvEntry entry)
    {
        if (entry.Travel.Status != AgvState.EmergencyStopped || entry.StoppedLong)
        {
            return TimerFollowUp.Nothing;
        }

        entry.StoppedLong = true;
        _fleet.ReplanAll();
        return TimerFollowUp.CompleteAndDispatch;
    }

    /// <summary>
    /// タイマーの処理を行う（<see cref="TrafficTimers"/> から）。ロックを取り、処理の前の様子を覚えてから処理し、ほかの入り口と同じ後始末をする。
    /// 処理が何もしなかったときは後始末をせず、false を返す（<see cref="TrafficTimers"/> は、組み立てがつないだ後始末も呼ばない）。
    /// 処理か後始末が失敗したら、ロックの中で <paramref name="afterFailure"/> を行ってから、例外をそのまま投げる（状態は戻さない）。
    /// </summary>
    private async Task<bool> RunTimerWorkAsync(Func<TimerFollowUp> work, Action? afterFailure)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var start = BeginChange();
            var followUp = work();
            switch (followUp)
            {
                case TimerFollowUp.Nothing:
                    return false;
                case TimerFollowUp.Complete or TimerFollowUp.CompleteAndDispatch:
                    await CompleteChangeAsync(start, actor: null, dispatches: followUp == TimerFollowUp.CompleteAndDispatch, CancellationToken.None).ConfigureAwait(false);
                    return true;
                default:
                    throw new InvalidOperationException($"想定していないタイマーのあとの処理です：{followUp}");
            }
        }
        catch (Exception) when (afterFailure is not null)
        {
            afterFailure();
            throw;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>組み立てがつないだ後始末（イベントを届ける）を呼ぶ。つないでいなければ何もしない（ロックの外で呼ぶ）。</summary>
    private Task AfterBackgroundWorkAsync() =>
        _afterBackgroundWork is { } afterBackgroundWork ? afterBackgroundWork(CancellationToken.None) : Task.CompletedTask;

    /// <summary>
    /// 通知を無視したときは、そのことを知らせる（ログと画面の警告は、購読する側が受け持つ）。受け付けた通知と、ログに残すだけの通知と、
    /// 異常にした通知（「異常になった」で知らせる）は、ここでは知らせない。
    /// </summary>
    private static NotificationOutcome Judge(AgvEntry entry, AgvReportKind report, long number, NotificationOutcome outcome)
    {
        if (ReportJudgement.IgnoredReasonOf(outcome) is { } reason)
        {
            var agv = entry.Travel.Id;
            entry.PendingEvents.Add(metadata => new AgvReportIgnored(metadata, agv, report, number, reason));
        }

        return outcome;
    }

    /// <summary>連番で捨てた通知（重なった、古い）を知らせる（ログに残すのは、購読する側。画面では警告しない）。</summary>
    private static NotificationOutcome IgnoredBySequence(AgvEntry entry, AgvReportKind report, AgvReportSequence sequence, SequenceVerdict verdict)
    {
        var outcome = verdict switch
        {
            SequenceVerdict.Duplicate => NotificationOutcome.IgnoredDuplicate,
            SequenceVerdict.Stale => NotificationOutcome.IgnoredStale,
            _ => throw new ArgumentOutOfRangeException(nameof(verdict), verdict, "捨てる扱いではありません。"),
        };
        var number = sequence is AgvReportSequence.Numbered { Value: var value } ? value : throw new ArgumentException("連番のない通知は、捨てません。", nameof(sequence));
        return Judge(entry, report, number, outcome);
    }

    /// <summary>エラーを解いた通知（アラームクリア・位置リセットの完了）を受けたら、その連番を覚える（これより前に送られたエラーを捨てるため）。</summary>
    private static NotificationOutcome Cleared(AgvEntry entry, AgvReportSequence sequence, NotificationOutcome outcome)
    {
        if (outcome == NotificationOutcome.Accepted)
        {
            entry.ReportSequences = entry.ReportSequences.Cleared(sequence);
        }

        return outcome;
    }

    private static NotificationOutcome Announce(AgvEntry entry, NotificationOutcome outcome, Func<EventMetadata, IIntegrationEvent> create)
    {
        if (outcome == NotificationOutcome.Accepted)
        {
            entry.PendingEvents.Add(create);
        }

        return outcome;
    }

    private RouteResult Plan(AgvEntry entry, PanelId destination)
    {
        var graph = _map.RouteGraphFor(entry.CanTravelSpecialTransfer);
        return _planner.Plan(new RouteRequest(graph, entry.Travel.Position!, destination.Value, _fleet.GoalHeadingOf(entry, destination) is { } heading ? GoalHeading.Exactly(heading) : GoalHeading.Any, entry.Motion));
    }

    private MapSnapshot CurrentMap() => _map.Current;

    private AgvEntry Entry(AgvSerialNumber id) =>
        _agvs.TryGetValue(id, out var entry) ? entry : throw new InvalidOperationException($"{id} は登録されていません。");
}
