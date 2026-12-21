using System.Globalization;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.HostLink.Contracts;
using FlowHub.HostLink.Domain;
using FlowHub.Traffic.Contracts;
using FlowHub.Works.Contracts;

namespace FlowHub.HostLink.Application;

/// <summary>受けた頼み（コマンド ID ごとの覚え）を残す先。</summary>
internal interface IHostCommandRepository
{
    Task<IReadOnlyList<HostCommand>> LoadAsync(CancellationToken cancellationToken);

    /// <summary>加えるか、同じコマンド ID の覚えを書き換える。</summary>
    Task SaveAsync(HostCommand command, CancellationToken cancellationToken);

    /// <summary>覚えを消す（終わってから決めた期間がたった頼み。2026-12-21）。</summary>
    Task DeleteAsync(IReadOnlyCollection<HostCommandId> commands, CancellationToken cancellationToken);
}

/// <summary>装置とローダーの知らせの覚えを残す先（コネクテッド）。</summary>
internal interface IHostEquipmentRepository
{
    Task<IReadOnlyList<HostHeardEquipment>> LoadAsync(CancellationToken cancellationToken);

    /// <summary>加えるか、同じ相手の覚えを書き換える。</summary>
    Task SaveAsync(HostHeardEquipment heard, CancellationToken cancellationToken);
}

/// <summary>
/// 上位との連携の窓口（ワークのスタンダードとコネクテッド）。上位からの搬送の頼みを受けて配車へ頼み、取りやめと「物が外へ出た」の知らせを受け、
/// 配車とワークの管理のイベントから、進み具合と所在の変化を、報告の帳面（<see cref="HostReportBook"/>）へ書く。
/// docs/domain/host-link.md「上位システムとの連携のモード（スタンダード、コネクテッド、インテグレーテッド）」。
/// </summary>
/// <remarks>
/// <para>受けるか断るかの判断は Domain（<see cref="HostTransportRules"/>）。この窓口は、ロックを取って今の様子を読み、決めたことを実行する。</para>
/// <para>
/// コネクテッドでは、装置とローダーの知らせを受けるだけ受けて覚え（<see cref="HostEquipmentBook"/>）、搬送先の装置が受け入れできない頼みと、
/// 搬送元の装置の加工が終わっていない頼みを、配車へ頼まずに待たせる（判断は <see cref="HostHoldRules"/>）。知らせだけでは物を運ばず、
/// ワークの記録と所在も変えない。装置には指示を出さない。知らせの覚えは DB に残す。待たせている頼みは、再起動したら「中断した」と報告して終わりにする。
/// </para>
/// <para>
/// ロックの順は、この窓口 → ワークの管理 → 配車（下のコンテキストは、この窓口を呼ばない。イベントは、ロックの外で届く）。
/// 取りやめを配車に頼むのは、ロックの外で行う。上位へ送るのは、報告の帳面が、裏で行う（このロックを持ったまま、上位との通信を待たない）。
/// </para>
/// <para>
/// 受けた頼みは DB に残す。配車の搬送は再起動で残らないので、再起動したら、終わっていなかった頼みは「中断した」と報告して終わりにする
/// （同じコマンド ID には、前の答えを返す。2度運ばない）。
/// </para>
/// </remarks>
public sealed class HostWorkLinkService : IHostWorkLink, IHostEquipmentSignals, IDisposable
{
    private readonly IHostCommandRepository _repository;
    private readonly IHostEquipmentRepository _equipmentRepository;
    private readonly HostReportBook _reports;
    private readonly IWorkLedger _ledger;
    private readonly IWorkSettings _settings;
    private readonly IEquipmentDirectory _equipment;
    private readonly IDispatchingService _dispatching;
    private readonly IAgvDirectory _agvs;
    private readonly IEventPublisher _publisher;
    private readonly TimeProvider _timeProvider;

    /// <summary>ロックの包み（ロックを取る入り口は、すべてここを通す。上位との連携の窓口で共通）。</summary>
    private readonly HostLinkLock _lock;

    /// <summary>運転状態の報告を、起きた順に、1回ずつにする覚え（ロックの中で使う）。</summary>
    private readonly HostOperationReportOrder _operationReports = new();

    /// <summary>装置とローダーの知らせを受けて覚えるか（コネクテッド）。スタンダードでは、受けずに捨て、どの頼みも待たせない。</summary>
    private readonly bool _watching;

    /// <summary>受けた頼み（終わったものも。同じコマンド ID の頼みに、前の答えを返すため）。</summary>
    private readonly Dictionary<HostCommandId, HostCommand> _commands = [];

    /// <summary>まだ終わっていない、配車へ頼んだ頼み（搬送ごと）。</summary>
    private readonly Dictionary<TransportId, HostCommandId> _active = [];

    /// <summary>まだ終わっていない、待たせている頼み（まだ配車へ頼んでいない。コネクテッド）。</summary>
    private readonly HashSet<HostCommandId> _held = [];

    /// <summary>まだ終わっていない頼みの写し（問い合わせは、ロックを取らずにこれを読む）。受けた順。</summary>
    private volatile IReadOnlyList<HostCommand> _activeSnapshot = [];

    /// <summary>装置とローダーの知らせの覚え（変えるのは、ロックの中。読むだけなら、ロックを取らずに、この写しを読む）。</summary>
    private volatile HostEquipmentBook _book = HostEquipmentBook.Empty;

    /// <summary>先回りと、時間の実績（コネクテッド。ロックの中から呼ぶ）。</summary>
    private readonly HostPrepositioning _prepositioning;

    /// <summary>待たせる期限（頼みを受けた時刻から数える。過ぎた頼みは、知らせを待たずに配車へ頼む。コネクテッド）。</summary>
    private readonly TimeSpan _holdLimit;

    /// <summary>
    /// 先回りと、待たせている頼みの期限を見直すタイマー（1本だけ。掛け直すたびに番号を進め、古いタイマーが遅れて鳴っても、番号で見分けて捨てる。
    /// 見直しは、今の時刻と今の様子から判断し直すので、遅れて鳴っても、2度鳴っても、結果は変わらない）。
    /// </summary>
    private ITimer? _prepositionTimer;
    private long _prepositionTimerNumber;
    private DateTimeOffset? _prepositionWakeAt;
    private readonly Lock _prepositionSync = new();
    private readonly HashSet<Task> _prepositionWork = [];
    private Func<CancellationToken, Task> _afterBackgroundWork = _ => Task.CompletedTask;
    private Func<string, Exception, Task>? _onTimerFailure;
    private volatile bool _disposed;

    /// <exception cref="ArgumentOutOfRangeException">ワークの搬送のモードが、スタンダードでもコネクテッドでもないとき。</exception>
    internal HostWorkLinkService(
        IHostCommandRepository repository,
        IHostEquipmentRepository equipmentRepository,
        IHostProcessRepository processRepository,
        HostReportBook reports,
        IWorkLedger ledger,
        IWorkSettings settings,
        IEquipmentDirectory equipment,
        IDispatchingService dispatching,
        IAgvApproaches approaches,
        IAgvDirectory agvs,
        IEventPublisher publisher,
        TimeProvider timeProvider,
        HostPrepositionSettings prepositionSettings,
        HostHoldSettings holdSettings,
        HostLinkMode workMode)
    {
        ArgumentNullException.ThrowIfNull(holdSettings);
        _holdLimit = holdSettings.HoldLimit;
        _prepositioning = new HostPrepositioning(
            processRepository, approaches, publisher, timeProvider, prepositionSettings, () => dispatching.IsRunning, PickupRequested, ApproachOrderFor);
        _repository = repository;
        _equipmentRepository = equipmentRepository;
        _reports = reports;
        _ledger = ledger;
        _settings = settings;
        _equipment = equipment;
        _dispatching = dispatching;
        _agvs = agvs;
        _publisher = publisher;
        _timeProvider = timeProvider;
        _watching = workMode switch
        {
            HostLinkMode.Standard => false,
            HostLinkMode.Connected => true,
            _ => throw new ArgumentOutOfRangeException(nameof(workMode), workMode, "上位との連携の窓口を開けるのは、ワークの搬送のモードがスタンダードかコネクテッドのときだけです。"),
        };

        // コネクテッドでは、ロックを取る入り口のたびに、先回りの予定を見直す
        _lock = new HostLinkLock(reports, _watching ? ReviewPrepositionAsync : null);
    }

    /// <summary>
    /// 報告の帳面を、ほかの窓口（消耗品の搬送の頼みの窓口など）と分け合っているか（分け合っていれば、帳面を読むのも閉じるのも、持ち主の組み立てが行う。
    /// 連番は、帳面で1つにつながる）。
    /// </summary>
    internal bool SharesReports { get; init; }

    /// <summary>まだ上位へ届いていない報告（連番の順）。</summary>
    public IReadOnlyList<HostReport> PendingReports => _reports.Pending;

    /// <summary>上位へ報告か確かめが届いているか（起動してから、最初の結果が出るまでは、まだわからない）。</summary>
    public HostReach Reach => _reports.Reach;

    /// <summary>報告を裏で送り終えたあとの、組み立ての後始末（知らせたイベントを届ける）をつなぐ。</summary>
    public void AttachAfterBackgroundWork(Func<CancellationToken, Task> afterBackgroundWork)
    {
        _reports.AttachAfterBackgroundWork(afterBackgroundWork);
        _afterBackgroundWork = afterBackgroundWork; // 先回りを見直すタイマーのあとにも呼ぶ
    }

    /// <summary>
    /// タイマーの処理（先回りの見直し）で起きた例外を渡す口をつなぐ（組み立てが、ログと画面で知らせる処理を渡す。自動ではやり直さない）。
    /// つないでいなければ、例外はタイマーの処理のタスクに残す（<see cref="WhenPrepositionIdleAsync"/> で待つと、例外になる）。
    /// </summary>
    /// <param name="onFailure">どの処理か（人が読む名前）と、起きた例外を受け取る。</param>
    public void AttachTimerFailures(Func<string, Exception, Task> onFailure)
    {
        ArgumentNullException.ThrowIfNull(onFailure);
        _onTimerFailure = onFailure;
    }

    /// <summary>裏で送っている報告を、送り終える（届くか、届かずに送り直しを待つ）まで待つ（テストと、時刻を手で進めるとき）。</summary>
    public Task WhenReportsIdleAsync() => _reports.WhenIdleAsync();

    /// <summary>今走っている、先回りを見直すタイマーの処理が、すべて終わるまで待つ（テストと、時刻を手で進めるとき）。</summary>
    public async Task WhenPrepositionIdleAsync()
    {
        while (true)
        {
            Task[] pending;
            lock (_prepositionSync)
            {
                _prepositionWork.RemoveWhere(task => task.IsCompletedSuccessfully);
                pending = [.. _prepositionWork];
            }

            if (pending.Length == 0)
            {
                return;
            }

            await Task.WhenAll(pending).ConfigureAwait(false);
        }
    }

    public void Dispose()
    {
        _disposed = true;
        lock (_prepositionSync)
        {
            _prepositionTimer?.Dispose();
            _prepositionTimer = null;
        }

        if (!SharesReports)
        {
            _reports.Dispose();
        }

        _lock.Dispose();
    }

    /// <summary>
    /// 残してある頼みと報告を読む（起動のとき）。配車の搬送は再起動で残らないので、終わっていなかった頼みは「中断した」と報告して終わりにする
    /// （待たせていた頼みも同じ）。コネクテッドでは、装置とローダーの知らせの覚えも読む（押さえていた「受け入れできる」の知らせは、まだ使っていないに戻る）。
    /// </summary>
    internal async Task LoadAsync(CancellationToken cancellationToken)
    {
        if (!SharesReports)
        {
            await _reports.LoadAsync(cancellationToken).ConfigureAwait(false); // 分け合う帳面は、持ち主が先に読んである
        }

        await LockedAsync(
            async reports =>
            {
                if (_watching)
                {
                    _book = HostEquipmentBook.Of(await _equipmentRepository.LoadAsync(cancellationToken).ConfigureAwait(false));
                    await _prepositioning.LoadAsync(cancellationToken).ConfigureAwait(false); // 時間の実績。先回りの予定は残っていない（やり直さない）
                }

                foreach (var command in await _repository.LoadAsync(cancellationToken).ConfigureAwait(false))
                {
                    var loaded = command;
                    if (!command.Ended)
                    {
                        loaded = command.WithoutAcceptance() with
                        {
                            Progress = HostTransportProgress.Interrupted,
                            Waiting = HostWaitingReason.NotWaiting,
                            Ended = true,
                            ProgressAt = _timeProvider.GetUtcNow(),
                            Dispatch = command.Dispatch is HostDispatch.Requested ? command.WithoutAcceptance().Dispatch : HostDispatch.NotRequested,
                        };
                        await _repository.SaveAsync(loaded, cancellationToken).ConfigureAwait(false);
                        reports.Add(new HostTransportProgressReport(loaded.Request.Command, HostTransportProgress.Interrupted));
                    }

                    _commands[loaded.Request.Command] = loaded;
                }

                await ForgetEndedAsync(_timeProvider.GetUtcNow(), cancellationToken).ConfigureAwait(false);
            },
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 終わってから決めた期間（<see cref="HostProgressRules.EndedRetention"/>）がたった頼みの覚えを消す（ロックの中で）。DB から消してから、手元から消す。
    /// 消したあとに同じコマンド ID が届いたら、新しい頼みとして判断する（docs/domain/host-link.md「上位からの搬送の頼み」）。
    /// </summary>
    private async Task ForgetEndedAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var forgettable = _commands.Values.Where(c => HostProgressRules.IsForgettable(c.Ended, c.ProgressAt, now)).Select(c => c.Request.Command).ToArray();
        if (forgettable.Length == 0)
        {
            return;
        }

        await _repository.DeleteAsync(forgettable, cancellationToken).ConfigureAwait(false);
        foreach (var id in forgettable)
        {
            _commands.Remove(id);
        }
    }

    public async Task<HostRequestAnswer> RequestTransportAsync(HostWorkTransportRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        HostRequestAnswer? answer = null;
        await LockedAsync(
            async reports =>
            {
                var now = _timeProvider.GetUtcNow();
                await ForgetEndedAsync(now, cancellationToken).ConfigureAwait(false);
                var record = _ledger.Works().FirstOrDefault(w => w.Id == request.Work);
                var facts = new HostTransportFacts(
                    _commands.GetValueOrDefault(request.Command),
                    record,
                    record is not null && _activeSnapshot.Any(active => active.Work == record.Number), // 待たせている頼みも、運ぶ搬送に数える
                    _settings.DeviceSettings().ToDictionary(d => d.Device),
                    _settings.Loaders().Where(l => l.Setting is LoaderConfigured).ToDictionary(l => l.Registration.SerialNumber, l => ((LoaderConfigured)l.Setting).Setting),
                    _settings.CarrierFor,
                    PlaceOf,
                    _dispatching.IsRunning,
                    now);
                switch (HostTransportRules.Decide(request, facts))
                {
                    case HostTransportDecision.Replay { Answer: var previous }:
                        answer = previous;
                        break;
                    case HostTransportDecision.Refuse { Reason: var reason }:
                        answer = new HostRequestRefused(reason);
                        break;
                    case HostTransportDecision.Carry { Plan: var plan }:
                        answer = await CarryAsync(request, plan, record, now, reports, cancellationToken).ConfigureAwait(false);
                        break;
                    case var unknown:
                        throw new InvalidOperationException($"知らない、頼みの判断です（{unknown}）。");
                }
            },
            cancellationToken).ConfigureAwait(false);
        return answer ?? throw new InvalidOperationException("頼みへの答えが決まっていません。");
    }

    /// <summary>
    /// 受けて運ぶ（ロックの中で）：知らない ID なら記録を作り、配車へ頼み、受けた頼みを残す。
    /// コネクテッドで、搬送元の装置の加工が終わっていないか、搬送先の装置が受け入れできなければ、配車へ頼まずに待たせる（<see cref="HostHoldRules"/>）。
    /// </summary>
    private async Task<HostRequestAccepted> CarryAsync(
        HostWorkTransportRequest request, HostTransportPlan plan, WorkRecord? record, DateTimeOffset now, List<HostReportContent> reports, CancellationToken cancellationToken)
    {
        if (plan.RegisterAtSource)
        {
            record = await RegisterAsync(request.Work, plan.Source, cancellationToken).ConfigureAwait(false);
            reports.Add(new HostWorkLocationReport(record.Id, HostWorkPlace.Outside, HostWorkPlace.Of(record.Location)));
        }

        var number = (record ?? throw new InvalidOperationException($"ワーク {request.Work} の記録がありません。")).Number;
        var candidate = new HostCommand(request, number, plan.Source, new HostDispatch.Held(plan), new HostRequestAccepted(plan.Waiting), now);

        // もう待たせている頼みと並べて判断する（先に運ぶ頼みが待っている知らせを、あとから来た頼みが先に使わない）
        var decision = HostHoldRules.Decide([.. HeldCommands(), candidate], _book, PromisedPlaces(), now, _holdLimit).Single(d => ReferenceEquals(d.Command, candidate));
        if (decision is HostHoldDecision.Wait { Reason: var reason, Why: var why })
        {
            return await HoldBackAsync(candidate, reason, why, reports, cancellationToken).ConfigureAwait(false);
        }

        var takesAcceptance = decision switch
        {
            HostHoldDecision.Release release => release.TakesAcceptance,
            _ => throw new InvalidOperationException($"知らない、待たせるかの判断です（{decision}）。"),
        };
        var transport = await _dispatching.RequestTransportAsync(OrderOf(number, plan), cancellationToken).ConfigureAwait(false);
        var waiting = plan.Waiting != HostWaitingReason.NotWaiting;
        var command = candidate.Requested(transport, takesAcceptance) with
        {
            Progress = waiting ? HostTransportProgress.Waiting : HostTransportProgress.Accepted,
            Waiting = plan.Waiting,
        };
        await SaveOrCancelAsync(command, transport, cancellationToken).ConfigureAwait(false);
        Remember(command);
        reports.Add(new HostTransportProgressReport(request.Command, HostTransportProgress.Accepted));
        if (waiting)
        {
            reports.Add(new HostTransportProgressReport(request.Command, HostTransportProgress.Waiting, plan.Waiting));
        }

        return command.Answer;
    }

    /// <summary>受けるが、配車へ頼まずに待たせる（ロックの中で）。受けたことと、待っているわけを報告する。</summary>
    private async Task<HostRequestAccepted> HoldBackAsync(
        HostCommand candidate, HostWaitingReason reason, string why, List<HostReportContent> reports, CancellationToken cancellationToken)
    {
        var accepted = new HostRequestAccepted(reason);
        var held = candidate with { Answer = accepted, Progress = HostTransportProgress.Waiting, Waiting = reason };
        await _repository.SaveAsync(held, cancellationToken).ConfigureAwait(false);
        Remember(held);
        reports.Add(new HostTransportProgressReport(held.Request.Command, HostTransportProgress.Accepted));
        reports.Add(new HostTransportProgressReport(held.Request.Command, HostTransportProgress.Waiting, reason));
        await PublishHeldBackAsync(held, reason, why).ConfigureAwait(false);
        return accepted;
    }

    /// <summary>
    /// 待たせている頼みを見直す（ロックの中で。知らせを受けたあと、押さえていた知らせが空いたあと）：待っていた知らせが来た頼みを、先に運ぶ順に配車へ頼む。
    /// 待つわけが変わった頼みは、新しいわけを報告する。配車へ頼めなかった頼みは、待たせたままにして失敗を伝える（次の見直しでやり直す）。
    /// 待たせる期限を過ぎた頼みは、知らせを待たずに配車へ頼み（スタンダードと同じに運ぶ）、そのことを、警報として上位へ報告する
    /// （画面のメッセージとログは、イベントを受けた組み立てが出す）。期限の時刻には、タイマーが、この見直しを呼ぶ。
    /// </summary>
    private async Task ReviewHeldAsync(List<HostReportContent> reports, CancellationToken cancellationToken)
    {
        if (_held.Count == 0)
        {
            return;
        }

        foreach (var decision in HostHoldRules.Decide(HeldCommands(), _book, PromisedPlaces(), _timeProvider.GetUtcNow(), _holdLimit))
        {
            switch (decision)
            {
                case HostHoldDecision.Release { Command: var command, TakesAcceptance: var takesAcceptance, Basis: var basis, Why: var why }:
                    var plan = ((HostDispatch.Held)command.Dispatch).Plan;
                    var transport = await _dispatching.RequestTransportAsync(OrderOf(command.Work, plan), cancellationToken).ConfigureAwait(false);

                    // 待ちが解けたことは、進み具合「受けた」で報告する（運転が停止なら、停止で待っていると報告する）
                    var requested = _dispatching.IsRunning
                        ? command.Requested(transport, takesAcceptance).Advance(HostTransportProgress.Accepted, HostWaitingReason.NotWaiting, _timeProvider.GetUtcNow())
                        : command.Requested(transport, takesAcceptance).Advance(HostTransportProgress.Waiting, HostWaitingReason.OperationStopped, _timeProvider.GetUtcNow());
                    await SaveOrCancelAsync(requested, transport, cancellationToken).ConfigureAwait(false);
                    Remember(requested);
                    switch (basis)
                    {
                        case HostReleaseBasis.SignalsReady:
                            break;
                        case HostReleaseBasis.HoldLimitPassed:
                            // 期限を過ぎて運ぶことを、進み具合より先に、警報として報告する
                            reports.Add(new HostAlarmReport(HostAlarm.HoldLimitPassed, $"コマンド {requested.Request.Command}：{why}"));
                            break;
                        default:
                            throw new InvalidOperationException($"知らない、配車へ頼むことにしたもとです（{basis}）。");
                    }

                    reports.Add(new HostTransportProgressReport(requested.Request.Command, requested.Progress, requested.Waiting));
                    await _publisher.PublishAsync(
                        new HostTransportReleased(MetadataOf(requested), requested.Request.Command, requested.Request.Work, basis, why), CancellationToken.None).ConfigureAwait(false);
                    break;
                case HostHoldDecision.Wait { Command: var command, Reason: var reason, Why: var why }:
                    var waiting = command.Advance(HostTransportProgress.Waiting, reason, _timeProvider.GetUtcNow());
                    if (!ReferenceEquals(waiting, command))
                    {
                        await _repository.SaveAsync(waiting, cancellationToken).ConfigureAwait(false);
                        Remember(waiting);
                        reports.Add(new HostTransportProgressReport(waiting.Request.Command, HostTransportProgress.Waiting, reason));
                        await PublishHeldBackAsync(waiting, reason, why).ConfigureAwait(false);
                    }

                    break;
                default:
                    throw new InvalidOperationException($"知らない、待たせるかの判断です（{decision}）。");
            }
        }
    }

    /// <summary>受けた頼みを残す。残せなければ、覚えのない搬送を残さないよう、頼んだ搬送を取りやめてから、失敗をそのまま伝える（上位は、同じコマンド ID で送り直せる）。</summary>
    private async Task SaveOrCancelAsync(HostCommand command, TransportId transport, CancellationToken cancellationToken)
    {
        try
        {
            await _repository.SaveAsync(command, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            await _dispatching.CancelAsync(transport, TransportCancelScope.AnyStage, CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>配車への頼み。運ぶものの参照は、ワークの変わらない内部の番号（ワークの受け渡しが、この番号でワークを探す）。</summary>
    private static TransportOrder OrderOf(WorkNumber number, HostTransportPlan plan) =>
        new(HostLinkTransports.WorkRequester, [number.CargoRef], plan.From.Panel, plan.From.Endpoint, plan.To.Panel, plan.To.Endpoint, plan.Carrier, plan.Priority, plan.NeededBy);

    private Task PublishHeldBackAsync(HostCommand command, HostWaitingReason reason, string why) =>
        _publisher.PublishAsync(new HostTransportHeldBack(MetadataOf(command), command.Request.Command, command.Request.Work, reason, why), CancellationToken.None);

    private EventMetadata MetadataOf(HostCommand command) => EventMetadata.CreateRoot(CorrelationIds.Of("host-command", command.Request.Command), _timeProvider);

    /// <summary>待たせている頼み（ロックの中で）。</summary>
    private HostCommand[] HeldCommands() => [.. _held.Select(id => _commands[id])];

    /// <summary>「受け入れできる」の知らせを、運ぶ途中の搬送が押さえている装置（ロックの中で）。</summary>
    private HashSet<WorkAcceptor> PromisedPlaces() =>
        [.. _active.Values.Select(id => _commands[id]).Where(c => c.Dispatch is HostDispatch.Requested { HoldsAcceptance: true }).Select(c => c.Request.Destination)];

    /// <summary>
    /// 知らない ID のワークを、添えた搬送元にあるものとして記録する。ローダーなら、ワークの管理の「入庫した」と同じ記録（形は、ローダーの入庫する形）を、
    /// 置ける数を見ない入り口で作る（運ぶものと置く場所は、上位が決める。超えても知らせない）。
    /// 装置なら、上位が知らせた装置の上のワークの記録（形は、装置の出す形。入庫のもとは、その装置）。
    /// </summary>
    private async Task<WorkRecord> RegisterAsync(WorkId work, WorkAcceptor source, CancellationToken cancellationToken)
    {
        var recorded = source switch
        {
            LoaderAcceptor { SerialNumber: var loader } =>
                await _ledger.ReportFoundOnLoaderAsync(loader, work, cancellationToken).ConfigureAwait(false) == LoaderEntryResult.Recorded,
            DeviceAcceptor { SerialNumber: var device } =>
                await _ledger.ReportFoundOnDeviceAsync(device, work, cancellationToken).ConfigureAwait(false) == DeviceEntryResult.Recorded,
            _ => throw new ArgumentOutOfRangeException(nameof(source), source, "知らない、受け入れる相手です。"),
        };
        return recorded && _ledger.Works().FirstOrDefault(w => w.Id == work) is { } record
            ? record
            : throw new InvalidOperationException($"ワーク {work} を、{HostWorkPlace.Of(source)} の上のものとして記録できませんでした。");
    }

    public async Task<HostCancelResult> CancelAsync(HostCommandId command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        TransportId? transport = null;
        HostCancelResult? decided = null;
        await LockedAsync(
            async reports =>
            {
                if (!_commands.TryGetValue(command, out var found))
                {
                    decided = HostCancelResult.UnknownCommand;
                }
                else if (found.Ended)
                {
                    decided = HostCancelResult.NotCancelable;
                }
                else
                {
                    switch (found.Dispatch)
                    {
                        case HostDispatch.Requested { Transport: var requested }:
                            transport = requested;
                            break;
                        case HostDispatch.Held:
                            // 待たせている頼みは、配車へ頼んでいないので、ここで取りやめて報告する
                            await EndHeldAsync(found, reports, cancellationToken).ConfigureAwait(false);
                            decided = HostCancelResult.Canceled;
                            break;
                        default:
                            throw new InvalidOperationException($"まだ終わっていない頼みの、知らない頼み方です（{found.Dispatch}）。");
                    }
                }
            },
            cancellationToken).ConfigureAwait(false);
        if (transport is null)
        {
            return decided ?? throw new InvalidOperationException("取りやめる搬送が決まっていません。");
        }

        // 取りやめは、ロックの外で頼む。取りやめたら、答えを返す前に、ここで終わりにして報告する。
        // 配車も取りやめを知らせてくるが（割り当て前でも、あとでも）、もう終わりにしてあるので、報告は重ならない
        var canceled = await _dispatching.CancelAsync(transport, TransportCancelScope.AnyStage, cancellationToken).ConfigureAwait(false);
        if (canceled == TransportCancelResult.Canceled)
        {
            await AdvanceAsync(transport, HostTransportProgress.Canceled, HostWaitingReason.NotWaiting, cancellationToken).ConfigureAwait(false);
        }

        return HostEventReports.CancelResultOf(canceled);
    }

    /// <summary>
    /// 画面から、待たせている頼みを取りやめる（現場の操作。上位の取りやめ <see cref="CancelAsync"/> の、待たせている頼みの扱いと同じ：
    /// 配車へ頼んでいないので、ここで取りやめて、上位へ「取りやめた」と報告する）。もう配車へ頼んだ頼みと、終わった頼みは、取りやめない
    /// （配車へ頼んだ頼みは、画面の搬送の取りやめで、搬送の番号で取りやめる）。判断は、ロックの中で、今の頼みの様子で行う。
    /// </summary>
    public async Task<HostHeldCancelResult> CancelHeldAsync(HostCommandId command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        HostHeldCancelResult? decided = null;
        await LockedAsync(
            async reports =>
            {
                if (!_commands.TryGetValue(command, out var found))
                {
                    decided = HostHeldCancelResult.UnknownCommand;
                }
                else if (found.Ended || found.Dispatch is not HostDispatch.Held)
                {
                    decided = HostHeldCancelResult.NotHeld;
                }
                else
                {
                    await EndHeldAsync(found, reports, cancellationToken).ConfigureAwait(false);
                    decided = HostHeldCancelResult.Canceled;
                }
            },
            cancellationToken).ConfigureAwait(false);
        return decided ?? throw new InvalidOperationException("取りやめの結果が決まっていません。");
    }

    public async Task<HostTakenOutResult> ReportTakenOutAsync(WorkId work, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(work);

        // 記録から外す決まりは、画面の「取り除いた」と同じ（ワークの管理）。外したことの報告と、積む前の搬送の取りやめは、外したことのイベントで行う
        return await _ledger.RemoveAsync(work, cancellationToken).ConfigureAwait(false) switch
        {
            WorkChangeResult.Saved => HostTakenOutResult.Removed,
            WorkChangeResult.NotFound => HostTakenOutResult.UnknownWork,
            var other => throw new InvalidOperationException($"知らない、記録から外した結果です（{other}）。"),
        };
    }

    public IReadOnlyList<HostTransportStatus> Transports() => [.. _activeSnapshot.Select(StatusOf)];

    private static HostTransportStatus StatusOf(HostCommand c) =>
        new(c.Request.Command, c.Request.Work, HostWorkPlace.Of(c.Source), HostWorkPlace.Of(c.Request.Destination), c.Progress, c.Waiting);

    public IReadOnlyList<HostWorkLocation> WorkLocations() => [.. _ledger.Works().Select(w => new HostWorkLocation(w.Id, HostWorkPlace.Of(w.Location)))];

    public IReadOnlyList<HostAgvStatus> Agvs() => [.. _agvs.ListAgvs().Select(HostEventReports.AgvStatusOf)];

    public HostSystemStatus SystemStatus() =>new(_dispatching.IsRunning ? HostOperationState.Started : HostOperationState.Stopped);

    /// <summary>まだ終わっていない頼みの搬送と、運んでいるワーク（変わらない内部の番号。画面の AGV と搬送の一覧に出す）。待たせている頼みは、配車の搬送がないので入らない。</summary>
    public IReadOnlyDictionary<TransportId, WorkNumber> ActiveTrips() =>
        _activeSnapshot.Where(c => c.Dispatch is HostDispatch.Requested).ToDictionary(c => ((HostDispatch.Requested)c.Dispatch).Transport, c => c.Work);

    /// <summary>
    /// まだ終わっていない頼みの、搬送先（重ねない。待たせている頼みのものも）。ワークの管理が、ローダーと装置を「ワークが使っている」と数えるのに使う
    /// （そこへ運んでいる途中。組み立てが渡す。ロックを取らずに、写しを読む）。
    /// </summary>
    public IReadOnlyCollection<WorkAcceptor> DestinationsOnTheWay() => [.. _activeSnapshot.Select(c => c.Request.Destination).Distinct()];

    /// <summary>
    /// 待たせている頼み（コネクテッド：搬送先の装置が受け入れできない、搬送元の装置の加工が終わっていない。まだ配車へ頼んでいないので、配車の搬送の一覧にはない）。
    /// 受けた順。画面の搬送の一覧に、待っているわけを出すのに使う。
    /// </summary>
    public IReadOnlyList<HostTransportStatus> HeldBack() => [.. _activeSnapshot.Where(c => c.Dispatch is HostDispatch.Held).Select(StatusOf)];

    /// <summary>
    /// 装置ごとの、加工が終わる見込みと待ち時間の実績、先回りで寄せている AGV（コネクテッドの見える化）。スタンダードでは、何も見ていない。
    /// </summary>
    public HostTimingWatch TimingWatch() => _watching
        ? _prepositioning.Watch([.. _settings.DeviceSettings().Select(d => d.Device)])
        : HostTimingWatch.Nothing;

    /// <summary>装置とローダーの知らせから覚えた様子（コネクテッドの見える化）。スタンダードでは、何も見ていない。</summary>
    public HostEquipmentWatch EquipmentWatch() => _watching
        ? HostEquipmentWatches.From(
            _book,
            [.. _settings.DeviceSettings().Select(d => d.Device)],
            [.. _settings.Loaders().Where(l => l.Setting is LoaderConfigured).Select(l => l.Registration.SerialNumber)],
            _ledger.Works())
        : HostEquipmentWatch.Nothing;

    // ---- 装置とローダーの知らせ（コネクテッド。受けるだけ受けて覚える。ワークの記録と所在は変えない） ----

    public Task<HostSignalResult> ReportDeviceAcceptingAsync(DeviceSerialNumber device, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        return OnSignalAsync(
            () => IsWorkDevice(device)
                ? ApplyAsync(_book.RecordAccepting(WorkAcceptor.Device(device), _timeProvider.GetUtcNow()), cancellationToken)
                : Task.FromResult(HostSignalResult.NotWorkEquipment),
            cancellationToken);
    }

    public Task<HostSignalResult> ReportProcessingFinishedAsync(DeviceSerialNumber device, WorkId work, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(work);
        return OnSignalAsync(
            async () =>
            {
                if (!IsWorkDevice(device))
                {
                    return HostSignalResult.NotWorkEquipment;
                }

                var result = await RecordSignaledWorkAsync(WorkAcceptor.Device(device), work, cancellationToken).ConfigureAwait(false);
                if (result == HostSignalResult.Recorded)
                {
                    // 初めて受けた「加工が終わった」：加工の終わり（重なった知らせと、ほかのところにあるワークの知らせは、数えない）
                    await _prepositioning.OnFinishedAsync(device, work, _timeProvider.GetUtcNow(), cancellationToken).ConfigureAwait(false);
                }

                return result;
            },
            cancellationToken);
    }

    public Task<HostSignalResult> ReportLoaderAcceptingAsync(LoaderSerialNumber loader, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(loader);
        return OnSignalAsync(
            () => IsWorkLoader(loader)
                ? ApplyAsync(_book.RecordAccepting(WorkAcceptor.Loader(loader), _timeProvider.GetUtcNow()), cancellationToken)
                : Task.FromResult(HostSignalResult.NotWorkEquipment),
            cancellationToken);
    }

    public Task<HostSignalResult> ReportEnteredAsync(LoaderSerialNumber loader, ReadWorkId read, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(loader);
        ArgumentNullException.ThrowIfNull(read);
        return OnSignalAsync(
            () => (IsWorkLoader(loader), read) switch
            {
                (false, _) => Task.FromResult(HostSignalResult.NotWorkEquipment),
                (true, WorkIdRead { Id: var work }) => RecordSignaledWorkAsync(WorkAcceptor.Loader(loader), work, cancellationToken),

                // 読めなかった ID は覚えない（仮の ID を付けるのは、ワークの記録を作るとき。コネクテッドでは、記録を作るのは上位の頼み）
                (true, WorkIdUnreadable) => ApplyAsync(_book.HearWork(WorkAcceptor.Loader(loader)), cancellationToken),
                _ => throw new ArgumentOutOfRangeException(nameof(read), read, "知らない、読んだ ID です。"),
            },
            cancellationToken);
    }

    public Task<HostSignalResult> ReportTakenOutAsync(LoaderSerialNumber loader, WorkId work, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(loader);
        ArgumentNullException.ThrowIfNull(work);
        return OnSignalAsync(
            async () =>
            {
                if (!IsWorkLoader(loader))
                {
                    return HostSignalResult.NotWorkEquipment;
                }

                var place = WorkAcceptor.Loader(loader);
                await ApplyAsync(_book.HearWork(place), cancellationToken).ConfigureAwait(false);
                return await ApplyAsync(_book.ForgetWork(place, work), cancellationToken).ConfigureAwait(false);
            },
            cancellationToken);
    }

    /// <summary>
    /// ワークの知らせ（装置の「加工が終わった」、ローダーの「入庫した」）を覚える（ロックの中で）。記録では、そのワークがほかのところにあるなら、
    /// ワークのことは覚えない（遅れて届いた知らせ。推測で直さない）。このシステムがまだ知らないワークの知らせは、覚えておく（上位が、あとから、そこから運ぶ頼みを出す）。
    /// </summary>
    private async Task<HostSignalResult> RecordSignaledWorkAsync(WorkAcceptor place, WorkId work, CancellationToken cancellationToken)
    {
        if (_ledger.Works().FirstOrDefault(w => w.Id == work) is { } record && AcceptorOf(record.Location) != place)
        {
            await ApplyAsync(_book.HearWork(place), cancellationToken).ConfigureAwait(false);
            return HostSignalResult.WorkNotThere;
        }

        return await ApplyAsync(_book.RecordWork(place, work), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 装置かローダーの知らせを受ける。スタンダードでは、受けずに捨てる。覚えたあと（重なった知らせでも）、待たせている頼みを見直す。
    /// </summary>
    private async Task<HostSignalResult> OnSignalAsync(Func<Task<HostSignalResult>> record, CancellationToken cancellationToken)
    {
        if (!_watching)
        {
            return HostSignalResult.NotWatching;
        }

        var result = HostSignalResult.NotWatching;
        await LockedAsync(
            async reports =>
            {
                result = await record().ConfigureAwait(false);
                await ReviewHeldAsync(reports, cancellationToken).ConfigureAwait(false);
            },
            cancellationToken).ConfigureAwait(false);
        return result;
    }

    /// <summary>覚えを変える（ロックの中で）。残してから、メモリーの覚えを差し替える。</summary>
    private async Task<HostSignalResult> ApplyAsync(HostBookChange change, CancellationToken cancellationToken)
    {
        foreach (var write in change.Writes)
        {
            await _equipmentRepository.SaveAsync(write, cancellationToken).ConfigureAwait(false);
        }

        _book = change.Book;
        return change.Result;
    }

    private bool IsWorkDevice(DeviceSerialNumber device) => _settings.DeviceSettings().Any(d => d.Device == device);

    private bool IsWorkLoader(LoaderSerialNumber loader) => _settings.Loaders().Any(l => l.Registration.SerialNumber == loader && l.Setting is LoaderConfigured);

    /// <summary>ワークの所在の、装置かローダー（AGV の中と所在不明は、どちらでもない）。</summary>
    private static WorkAcceptor? AcceptorOf(WorkLocation location) => location switch
    {
        OnDevice { Device: var device } => WorkAcceptor.Device(device),
        OnLoader { Loader: var loader } => WorkAcceptor.Loader(loader),
        InAgv or WorkLocationUnknown => null,
        _ => throw new ArgumentOutOfRangeException(nameof(location), location, "知らないワークの所在です。"),
    };

    /// <summary>
    /// 運転状態を、画面で停止にした（配車は、停止を知らせてこないので、停止を受けた組み立てが伝える）。スタートから停止に変わったときだけ、全体の状態として報告する
    /// （スタートの知らせがまだ届いていなければ、スタート → 停止の順に。<see cref="HostOperationReportOrder"/>）。
    /// </summary>
    /// <param name="wasRunning">停止にする前に、スタートしていたか。</param>
    public Task NoticeStoppedOnScreenAsync(bool wasRunning, CancellationToken cancellationToken) =>
        LockedAsync(
            reports =>
            {
                reports.AddRange(_operationReports.OnStopped(wasRunning));
                return Task.CompletedTask;
            },
            cancellationToken);

    /// <summary>起動したときに、運転状態を停止にした（いつも停止から始める）。画面の操作を通らない停止も、全体の状態として報告する。</summary>
    public Task NoticeStoppedOnLaunchAsync(CancellationToken cancellationToken) =>
        LockedAsync(
            reports =>
            {
                reports.AddRange(_operationReports.OnStoppedOnLaunch());
                return Task.CompletedTask;
            },
            cancellationToken);

    // ---- 配車のイベント ----

    /// <summary>
    /// 搬送に AGV を割り当てた。まだ積んでいない頼みなら、「AGV を割り当てた」と報告する（<see cref="HostCommand.AssignAgv"/>）。
    /// 付け替えで外されたことは報告せず、割り当て直されても、進み具合が同じなので報告を重ねない。
    /// </summary>
    internal Task OnTransportAssignedAsync(TransportAssigned assigned, CancellationToken cancellationToken) =>
        assigned.Requester != HostLinkTransports.WorkRequester
            ? Task.CompletedTask
            : OnEventAsync(assigned.Metadata, reports => AdvanceLockedAsync(assigned.Transport, command => command.AssignAgv(_timeProvider.GetUtcNow()), reports, cancellationToken), cancellationToken);

    internal Task OnTransportCompletedAsync(TransportCompleted completed, CancellationToken cancellationToken) =>
        OnProgressAsync(completed.Metadata, completed.Requester, completed.Transport, HostTransportProgress.Completed, HostWaitingReason.NotWaiting, cancellationToken);

    internal Task OnTransportCanceledAsync(TransportCanceled canceled, CancellationToken cancellationToken) =>
        OnProgressAsync(canceled.Metadata, canceled.Requester, canceled.Transport, HostTransportProgress.Canceled, HostWaitingReason.NotWaiting, cancellationToken);

    /// <summary>割り当て前の搬送を取りやめた（画面で取りやめた、など）。取りやめたと報告して終わりにする。</summary>
    internal Task OnTransportCanceledBeforeAssignmentAsync(TransportCanceledBeforeAssignment canceled, CancellationToken cancellationToken) =>
        OnProgressAsync(canceled.Metadata, canceled.Requester, canceled.Transport, HostTransportProgress.Canceled, HostWaitingReason.NotWaiting, cancellationToken);

    internal Task OnTransportInterruptedAsync(TransportInterrupted interrupted, CancellationToken cancellationToken) =>
        OnProgressAsync(interrupted.Metadata, interrupted.Requester, interrupted.Transport, HostTransportProgress.Interrupted, HostWaitingReason.NotWaiting, cancellationToken);

    internal Task OnTransportUnassignableAsync(TransportUnassignable unassignable, CancellationToken cancellationToken) =>
        OnProgressAsync(unassignable.Metadata, unassignable.Requester, unassignable.Transport, HostTransportProgress.Waiting, HostEventReports.WaitingOf(unassignable.Reason), cancellationToken);

    internal Task OnTransferOverdueAsync(TransferOverdue overdue, CancellationToken cancellationToken) =>
        overdue.Requester != HostLinkTransports.WorkRequester
            ? Task.CompletedTask
            : OnEventAsync(
                overdue.Metadata,
                reports =>
                {
                    if (CommandOf(overdue.Transport) is { } command)
                    {
                        var side = overdue.Side == TransferSide.Load ? "積み込み" : "降ろし";
                        reports.Add(new HostAlarmReport(
                            HostAlarm.TransferOverdue,
                            string.Create(CultureInfo.InvariantCulture, $"コマンド {command.Request.Command}：{TransferPartnerReference.DisplayName(overdue.Endpoint)} との受け渡し（{side}）が、{overdue.Waited.TotalSeconds:0} 秒を過ぎても終わりません。")));
                    }

                    return Task.CompletedTask;
                },
                cancellationToken);

    internal Task OnOperationStartedAsync(OperationStarted started, CancellationToken cancellationToken) =>
        OnEventAsync(
            started.Metadata,
            reports =>
            {
                reports.AddRange(_operationReports.OnStarted()); // 先に報告してあるスタートなら、重ねない
                return Task.CompletedTask;
            },
            cancellationToken);

    /// <summary>
    /// 配車の寄せておく頼みが、配車の側のわけで終わった（搬送に譲った、充電、AGV を使えなくなった、運転の停止、どかされた）。先回りの予定に合わせる。
    /// </summary>
    internal Task OnApproachEndedAsync(ApproachEnded ended, CancellationToken cancellationToken) =>
        ended.Requester != HostLinkTransports.WorkRequester || !_watching
            ? Task.CompletedTask
            : OnEventAsync(ended.Metadata, _ => _prepositioning.OnApproachEndedAsync(ended, cancellationToken), cancellationToken);

    // ---- 交通整理のイベント（AGV の警報。上位の頼みの搬送に関わっていない AGV も報告する。消えたことは報告しない） ----

    internal Task OnAgvFaultedAsync(AgvFaulted faulted, CancellationToken cancellationToken) =>
        OnAlarmAsync(faulted.Metadata, HostEventReports.AgvError(faulted.Agv), cancellationToken);

    internal Task OnAgvStoppedAsync(AgvStopped stopped, CancellationToken cancellationToken) =>
        OnAlarmAsync(stopped.Metadata, HostEventReports.AgvEmergencyStopped(stopped.Agv), cancellationToken);

    internal Task OnAgvContactLostAsync(AgvContactLost lost, CancellationToken cancellationToken) =>
        OnAlarmAsync(lost.Metadata, HostEventReports.AgvContactLost(lost.Agv, lost.LastContactAt), cancellationToken);

    private Task OnAlarmAsync(EventMetadata metadata, HostAlarmReport alarm, CancellationToken cancellationToken) =>
        OnEventAsync(
            metadata,
            reports =>
            {
                reports.Add(alarm);
                return Task.CompletedTask;
            },
            cancellationToken);

    // ---- ワークの管理のイベント ----

    /// <summary>ワークの所在が変わった。上位の頼みの搬送で積んだ・降ろしたなら、進み具合を先に報告し、続けて所在の変化を報告する。</summary>
    internal Task OnWorkLocationChangedAsync(WorkLocationChanged changed, CancellationToken cancellationToken) =>
        OnEventAsync(
            changed.Metadata,
            async reports =>
            {
                if (HostEventReports.ProgressOf(changed.Before, changed.After) is var (transport, progress))
                {
                    await AdvanceLockedAsync(transport, progress, HostWaitingReason.NotWaiting, reports, cancellationToken).ConfigureAwait(false);
                }

                if (HostEventReports.LocationChange(changed.Work, changed.Before, changed.After) is { } report)
                {
                    reports.Add(report);
                }

                if (_watching)
                {
                    await NoteMovedAsync(changed, cancellationToken).ConfigureAwait(false);
                }
            },
            cancellationToken);

    /// <summary>
    /// ワークが動いたことを、装置とローダーの知らせの覚えに合わせる（コネクテッド。ロックの中で）。
    /// 装置かローダーを離れたワークは、そこの知らせ（加工が終わった、入庫した）から外す。AGV が装置かローダーに降ろし終えたら、
    /// 「受け入れできる」の知らせを使い切る（その搬送が押さえていた知らせ。押さえていなければ、まだだれも押さえていない知らせ）。
    /// </summary>
    private async Task NoteMovedAsync(WorkLocationChanged changed, CancellationToken cancellationToken)
    {
        var (left, arrived) = (AcceptorOf(changed.Before), AcceptorOf(changed.After));
        if (left is not null && left != arrived)
        {
            await ApplyAsync(_book.ForgetWork(left, changed.Work), cancellationToken).ConfigureAwait(false);
            if (left is DeviceAcceptor { SerialNumber: var leftDevice })
            {
                // 装置を離れた：AGV が積み終えたのなら、「加工が終わった」からの待ち時間を実績に数える
                await _prepositioning.OnLeftAsync(leftDevice, changed.Work, changed.Metadata.OccurredAt, loadedByAgv: changed.After is InAgv, cancellationToken).ConfigureAwait(false);
            }
        }

        if (changed.Before is not InAgv { LoadedBy: var transport } || arrived is null)
        {
            return;
        }

        // 着いたワークの、前の知らせが残っていれば外す（これから加工する）
        await ApplyAsync(_book.ForgetWork(arrived, changed.Work), cancellationToken).ConfigureAwait(false);
        if (arrived is DeviceAcceptor { SerialNumber: var arrivedDevice })
        {
            // AGV が装置に降ろし終えた：加工の始まり（実績が足りていれば、終わる時刻を見積もって、先回りを予定する）
            await _prepositioning.OnUnloadedAsync(arrivedDevice, changed.Work, changed.Metadata.OccurredAt).ConfigureAwait(false);
        }

        if (CommandOf(transport) is { Dispatch: HostDispatch.Requested { HoldsAcceptance: true } } holder)
        {
            Remember(holder.WithoutAcceptance());
            await ApplyAsync(_book.UseAcceptance(arrived), cancellationToken).ConfigureAwait(false);
        }
        else if (!PromisedPlaces().Contains(arrived))
        {
            await ApplyAsync(_book.UseAcceptance(arrived), cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// ワークが記録から外れた（上位が「外へ出た」と知らせた、人が画面で取り除いた、など）。所在の変化（外へ出た）を報告し、
    /// そのワークを運ぶ上位の頼みの搬送が、まだ積んでいなければ取りやめる（画面の「取り除いた」と同じ。積んだあとは取りやめない）。
    /// </summary>
    internal async Task OnWorkRemovedAsync(WorkRemoved removed, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(removed);
        TransportId? transport = null;
        await OnEventAsync(
            removed.Metadata,
            async reports =>
            {
                reports.Add(new HostWorkLocationReport(removed.Work, HostWorkPlace.Of(removed.LastLocation), HostWorkPlace.Outside));
                if (_watching && AcceptorOf(removed.LastLocation) is { } left)
                {
                    await ApplyAsync(_book.ForgetWork(left, removed.Work), cancellationToken).ConfigureAwait(false);
                    if (left is DeviceAcceptor { SerialNumber: var leftDevice })
                    {
                        // AGV が積んだのではないので、時間の実績には数えない。先回りが残っていれば、やめる
                        await _prepositioning.OnLeftAsync(leftDevice, removed.Work, removed.Metadata.OccurredAt, loadedByAgv: false, cancellationToken).ConfigureAwait(false);
                    }
                }

                if (removed.LastLocation is InAgv || _activeSnapshot.FirstOrDefault(c => c.Work == removed.Number) is not { } command)
                {
                    return;
                }

                switch (command.Dispatch)
                {
                    case HostDispatch.Requested { Transport: var requested }:
                        transport = requested;
                        break;
                    case HostDispatch.Held:
                        // 待たせている頼みは、配車へ頼んでいないので、ここで取りやめて報告する
                        await EndHeldAsync(command, reports, cancellationToken).ConfigureAwait(false);
                        break;
                    default:
                        throw new InvalidOperationException($"まだ終わっていない頼みの、知らない頼み方です（{command.Dispatch}）。");
                }
            },
            cancellationToken).ConfigureAwait(false);
        if (transport is null)
        {
            return;
        }

        // 取りやめは、ロックの外で頼む。取りやめられたら、ここで終わりにして報告する（受け渡しの途中などは、配車の知らせを待つ）
        if (await _dispatching.CancelAsync(transport, TransportCancelScope.AnyStage, cancellationToken).ConfigureAwait(false) == TransportCancelResult.Canceled)
        {
            await AdvanceAsync(transport, HostTransportProgress.Canceled, HostWaitingReason.NotWaiting, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>人が、仮の ID を本当の ID に直した。直す前と直したあとの ID を報告する（同じ知らせが重なっても、1回だけ。2026-12-16）。</summary>
    internal Task OnWorkTemporaryIdReplacedAsync(WorkTemporaryIdReplaced replaced, CancellationToken cancellationToken) =>
        OnEventAsync(
            replaced.Metadata,
            reports =>
            {
                reports.Add(new HostWorkRenamedReport(replaced.Temporary, replaced.Actual));
                return Task.CompletedTask;
            },
            cancellationToken);

    internal Task OnWorkTransferMismatchedAsync(WorkTransferMismatched mismatched, CancellationToken cancellationToken) =>
        OnEventAsync(
            mismatched.Metadata,
            reports =>
            {
                if (CommandOf(mismatched.Transport) is { } command)
                {
                    reports.Add(new HostIdMismatchReport(command.Request.Command, mismatched.Expected, mismatched.Reported));
                }

                return Task.CompletedTask;
            },
            cancellationToken);

    internal Task OnWorkTransferNotGrantedAsync(WorkTransferNotGranted notGranted, CancellationToken cancellationToken) =>
        OnEventAsync(
            notGranted.Metadata,
            reports =>
            {
                if (CommandOf(notGranted.Transport) is { } command)
                {
                    reports.Add(new HostAlarmReport(
                        HostAlarm.TransferNotGranted,
                        $"コマンド {command.Request.Command}：ワーク {notGranted.Cargo} の、{TransferPartnerReference.DisplayName(notGranted.Partner)} との受け渡しの許可を出しませんでした（{RefusalText(notGranted.Reason)}）。"));
                }

                return Task.CompletedTask;
            },
            cancellationToken);

    internal Task OnWorkTransferGrantFailedAsync(WorkTransferGrantFailed failed, CancellationToken cancellationToken) =>
        OnEventAsync(
            failed.Metadata,
            reports =>
            {
                if (CommandOf(failed.Transport) is { } command)
                {
                    reports.Add(new HostAlarmReport(
                        HostAlarm.TransferGrantFailed,
                        $"コマンド {command.Request.Command}：ワーク {failed.Work} の受け渡しの許可を、{failed.Partner} へ送れませんでした（{failed.Error}）。"));
                }

                return Task.CompletedTask;
            },
            cancellationToken);

    private static string RefusalText(WorkTransferRefusal reason) => reason switch
    {
        WorkTransferRefusal.RequestUnreadable => "頼みを読めない",
        WorkTransferRefusal.WorkNotFound => "ワークが記録にない",
        WorkTransferRefusal.WorkNotThere => "ワークが、受け渡しの相手のところにない",
        _ => throw new ArgumentOutOfRangeException(nameof(reason), reason, "知らない、許可を出さなかったわけです。"),
    };

    // ---- ここから下は、ロックと後始末 ----

    /// <summary>搬送の進み具合のイベント。上位の頼みの搬送だけを扱う。</summary>
    private Task OnProgressAsync(EventMetadata metadata, string requester, TransportId transport, HostTransportProgress progress, HostWaitingReason waiting, CancellationToken cancellationToken) =>
        requester != HostLinkTransports.WorkRequester
            ? Task.CompletedTask
            : OnEventAsync(metadata, reports => AdvanceLockedAsync(transport, progress, waiting, reports, cancellationToken), cancellationToken);

    /// <summary>イベントを扱う。同じイベント（同じ EventId）がもう一度届いたら、何もしない。</summary>
    private Task OnEventAsync(EventMetadata metadata, Func<List<HostReportContent>, Task> handle, CancellationToken cancellationToken) =>
        _lock.OnEventAsync(metadata, handle, cancellationToken);

    private Task AdvanceAsync(TransportId transport, HostTransportProgress progress, HostWaitingReason waiting, CancellationToken cancellationToken) =>
        LockedAsync(reports => AdvanceLockedAsync(transport, progress, waiting, reports, cancellationToken), cancellationToken);

    /// <summary>
    /// その搬送の頼みの進み具合を進める（ロックの中で）。変わったら、残してから、報告に足す。
    /// 上位の頼みでない搬送、もう終わった頼み、同じ進み具合なら、何もしない（<see cref="HostCommand.Advance"/>）。
    /// </summary>
    private Task AdvanceLockedAsync(TransportId transport, HostTransportProgress progress, HostWaitingReason waiting, List<HostReportContent> reports, CancellationToken cancellationToken) =>
        AdvanceLockedAsync(transport, command => command.Advance(progress, waiting, _timeProvider.GetUtcNow()), reports, cancellationToken);

    /// <summary>
    /// その搬送の頼みを、Domain の決まり（<paramref name="advance"/>）で進める（ロックの中で）。変わったら、残してから、報告に足す。変わらなければ、何もしない。
    /// </summary>
    private async Task AdvanceLockedAsync(TransportId transport, Func<HostCommand, HostCommand> advance, List<HostReportContent> reports, CancellationToken cancellationToken)
    {
        if (CommandOf(transport) is not { } command)
        {
            return;
        }

        var advanced = advance(command);
        if (ReferenceEquals(advanced, command))
        {
            return;
        }

        await _repository.SaveAsync(advanced, cancellationToken).ConfigureAwait(false);
        Remember(advanced);
        reports.Add(new HostTransportProgressReport(advanced.Request.Command, advanced.Progress, advanced.Waiting));

        // 搬送先の装置の「受け入れできる」の知らせを押さえたまま、搬送が止まった：終わったなら使い切り（降ろした知らせが先に来なかったとき）、
        // 運ばずに終わった（取りやめた、中断した）なら手放して、次に待っている頼みが使えるようにする
        if (advanced.Dispatch is HostDispatch.Requested { HoldsAcceptance: true }
            && advanced.Progress is HostTransportProgress.Completed or HostTransportProgress.Canceled or HostTransportProgress.Interrupted)
        {
            Remember(advanced.WithoutAcceptance());
            if (advanced.Progress == HostTransportProgress.Completed)
            {
                await ApplyAsync(_book.UseAcceptance(advanced.Request.Destination), cancellationToken).ConfigureAwait(false);
            }

            await ReviewHeldAsync(reports, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>待たせている頼みを、取りやめて終わりにする（ロックの中で）。残してから、取りやめたと報告する。</summary>
    private async Task EndHeldAsync(HostCommand held, List<HostReportContent> reports, CancellationToken cancellationToken)
    {
        var canceled = held.Advance(HostTransportProgress.Canceled, HostWaitingReason.NotWaiting, _timeProvider.GetUtcNow());
        await _repository.SaveAsync(canceled, cancellationToken).ConfigureAwait(false);
        Remember(canceled);
        reports.Add(new HostTransportProgressReport(canceled.Request.Command, HostTransportProgress.Canceled));
    }

    /// <summary>その搬送の、まだ終わっていない頼み（ロックの中で）。</summary>
    private HostCommand? CommandOf(TransportId transport) => _active.TryGetValue(transport, out var id) ? _commands[id] : null;

    /// <summary>頼みを覚える（ロックの中で）。終わった頼みは、今ある搬送からも、待たせている頼みからも外す。</summary>
    private void Remember(HostCommand command)
    {
        var id = command.Request.Command;
        if (_commands.TryGetValue(id, out var previous) && previous.Dispatch is HostDispatch.Requested { Transport: var before })
        {
            _active.Remove(before);
        }

        _held.Remove(id);
        _commands[id] = command;
        if (!command.Ended)
        {
            switch (command.Dispatch)
            {
                case HostDispatch.Requested { Transport: var transport }:
                    _active[transport] = id;
                    break;
                case HostDispatch.Held:
                    _held.Add(id);
                    break;
                default:
                    throw new InvalidOperationException($"まだ終わっていない頼みの、知らない頼み方です（{command.Dispatch}）。");
            }
        }

        _activeSnapshot = [.. _active.Values.Concat(_held).Select(active => _commands[active]).OrderBy(c => c.AcceptedAt).ThenBy(c => c.Request.Command.Value, StringComparer.Ordinal)];
    }

    /// <summary>ロックを取る、ただ1つの包み（<see cref="HostLinkLock"/>。中で決めた報告を、ロックを持ったまま帳面に足す）。</summary>
    private Task LockedAsync(Func<List<HostReportContent>, Task> action, CancellationToken cancellationToken) => _lock.LockedAsync(action, cancellationToken);

    /// <summary>
    /// 先回りの予定を、変わったことに合わせて見直す（コネクテッド。ロックを取る入り口は、すべてここを通る。ロックの中で）。
    /// タイマーは、先回りを次に見直す時刻と、待たせている頼みの次の期限の、早いほうに掛ける。
    /// </summary>
    private async Task ReviewPrepositionAsync()
    {
        var prepositionWakeAt = await _prepositioning.ReviewAsync(CancellationToken.None).ConfigureAwait(false);
        SchedulePreposition(Earlier(prepositionWakeAt, HostHoldRules.NextDeadline(HeldCommands(), _holdLimit, _timeProvider.GetUtcNow())));
    }

    /// <summary>2つの時刻の早いほう（片方がなければ、もう片方。どちらもなければ null）。</summary>
    private static DateTimeOffset? Earlier(DateTimeOffset? first, DateTimeOffset? second) =>
        first is { } a && second is { } b ? (a <= b ? a : b) : first ?? second;

    // ---- 先回りと、待たせる期限のタイマー（コネクテッド） ----

    /// <summary>
    /// その装置から積む上位の頼みが、もうあるか（待たせているものも。あれば、先回りしない）。もう積み終えた頼み（運んでいる途中）は、数えない。
    /// </summary>
    private bool PickupRequested(DeviceSerialNumber device) =>
        _activeSnapshot.Any(c => c.Source == WorkAcceptor.Device(device) && c.Progress is not (HostTransportProgress.Loaded or HostTransportProgress.Unloaded));

    /// <summary>
    /// その装置の受け渡しパネルの近くへ寄せる、配車への頼み。寄せるのは、装置の出す形のワークを運ぶキャリアを付けた AGV。
    /// 装置が登録にない、ワークの設定がない、キャリアの種類を決めていないなら、頼めない（null）。
    /// </summary>
    private ApproachOrder? ApproachOrderFor(DeviceSerialNumber device) =>
        PlaceOf(WorkAcceptor.Device(device)) is { Panel: var panel }
        && _settings.DeviceSettings().FirstOrDefault(d => d.Device == device) is { Output: var form }
        && _settings.CarrierFor(form) is WorkCarrierSet { Carrier: var carrier }
            ? new ApproachOrder(HostLinkTransports.WorkRequester, panel, carrier)
            : null;

    /// <summary>
    /// 先回りを、次に見直す時刻にタイマーを掛ける（ロックの中で呼ぶ）。同じ時刻に掛けてあれば、そのまま。掛け直すたびに番号を進める。
    /// </summary>
    private void SchedulePreposition(DateTimeOffset? wakeAt)
    {
        lock (_prepositionSync)
        {
            if (wakeAt == _prepositionWakeAt && (_prepositionTimer is not null || wakeAt is null))
            {
                return;
            }

            _prepositionTimer?.Dispose();
            _prepositionTimer = null;
            _prepositionWakeAt = wakeAt;
            var number = ++_prepositionTimerNumber;
            if (wakeAt is not { } at || _disposed)
            {
                return;
            }

            var due = at - _timeProvider.GetUtcNow();
            _prepositionTimer = _timeProvider.CreateTimer(_ => TrackPreposition(OnPrepositionDueAsync(number)), null, due > TimeSpan.Zero ? due : TimeSpan.Zero, Timeout.InfiniteTimeSpan);
        }
    }

    private void TrackPreposition(Task work)
    {
        lock (_prepositionSync)
        {
            _prepositionWork.RemoveWhere(task => task.IsCompletedSuccessfully);
            _prepositionWork.Add(work);
        }
    }

    /// <summary>
    /// 見直す時刻が来た。掛け直したあとに遅れて鳴った古いタイマーなら、何もしない。そうでなければ、ロックを取って見直し（後始末が見直す）、
    /// ロックを外してから、組み立てがつないだ後始末（イベントを届ける）を呼ぶ。
    /// </summary>
    private async Task OnPrepositionDueAsync(long number)
    {
        try
        {
            var current = false;
            await LockedAsync(
                reports =>
                {
                    lock (_prepositionSync)
                    {
                        current = number == _prepositionTimerNumber && !_disposed;
                        if (current)
                        {
                            // 鳴り終えたタイマーを片づける（このあとの見直しが、次の時刻に掛け直す）
                            _prepositionTimer?.Dispose();
                            _prepositionTimer = null;
                            _prepositionWakeAt = null;
                        }
                    }

                    // 待たせる期限を過ぎた頼みを、配車へ頼む（先回りは、ロックの後始末が見直す）
                    return current ? ReviewHeldAsync(reports, CancellationToken.None) : Task.CompletedTask;
                },
                CancellationToken.None).ConfigureAwait(false);
            if (current)
            {
                await _afterBackgroundWork(CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch (ObjectDisposedException) when (_disposed)
        {
            // 窓口を閉じたあとに鳴った。何もしない（先回りの予定は、窓口と一緒になくなる）
        }
        catch (Exception exception) when (exception is not OutOfMemoryException && _onTimerFailure is { } onFailure)
        {
            // 自動ではやり直さない。組み立てが、ログと画面で知らせる。それまでにためたイベントは届ける
            await onFailure("上位との連携の、先回りの見直し", exception).ConfigureAwait(false);
            await _afterBackgroundWork(CancellationToken.None).ConfigureAwait(false);
        }
    }

    /// <summary>登録にある、受け渡しをする場所（登録になければ null）。</summary>
    private HostTransferPlace? PlaceOf(WorkAcceptor place) => place switch
    {
        DeviceAcceptor { SerialNumber: var device } =>
            _equipment.Find(device) is RegisteredDevice { Registration.TransferPanel: var panel } ? new HostTransferPlace(panel, TransferPartnerReference.Of(device)) : null,
        LoaderAcceptor { SerialNumber: var loader } =>
            _equipment.Find(loader) is RegisteredLoader { Registration.TransferPanel: var panel } ? new HostTransferPlace(panel, TransferPartnerReference.Of(loader)) : null,
        _ => throw new ArgumentOutOfRangeException(nameof(place), place, "知らない、受け入れる相手です。"),
    };
}
