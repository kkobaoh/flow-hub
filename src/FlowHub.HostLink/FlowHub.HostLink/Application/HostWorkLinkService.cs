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
}

/// <summary>
/// 上位との連携の窓口（ワークの段階1）。上位からの搬送の頼みを受けて配車へ頼み、取りやめと「物が外へ出た」の知らせを受け、
/// 配車とワークの管理のイベントから、進み具合と所在の変化を、報告の帳面（<see cref="HostReportBook"/>）へ書く。
/// docs/domain.md「上位システムとの連携のモード（MCS とスタンドアロン）」。
/// </summary>
/// <remarks>
/// <para>受けるか断るかの判断は Domain（<see cref="HostTransportRules"/>）。この窓口は、ロックを取って今の様子を読み、決めたことを実行する。</para>
/// <para>
/// ロックの順は、この窓口 → ワークの管理 → 配車（下のコンテキストは、この窓口を呼ばない。イベントは、ロックの外で届く）。
/// 取りやめを配車に頼むのは、ロックの外で行う。上位へ送るのは、報告の帳面が、裏で行う（このロックを持ったまま、上位との通信を待たない）。
/// </para>
/// <para>
/// 受けた頼みは DB に残す。配車の搬送は再起動で残らないので、再起動したら、終わっていなかった頼みは「中断した」と報告して終わりにする
/// （同じコマンド ID には、前の答えを返す。2度運ばない）。
/// </para>
/// </remarks>
public sealed class HostWorkLinkService : IHostWorkLink, IDisposable
{
    /// <summary>扱ったイベントを、新しいほうから覚えておく件数（同じイベントが2回届いても、報告を重ねない）。</summary>
    private const int HandledEventsKept = 1000;

    private readonly IHostCommandRepository _repository;
    private readonly HostReportBook _reports;
    private readonly IWorkLedger _ledger;
    private readonly IWorkSettings _settings;
    private readonly IEquipmentDirectory _equipment;
    private readonly IDispatchingService _dispatching;
    private readonly IAgvDirectory _agvs;
    private readonly TimeProvider _timeProvider;
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>受けた頼み（終わったものも。同じコマンド ID の頼みに、前の答えを返すため）。</summary>
    private readonly Dictionary<HostCommandId, HostCommand> _commands = [];

    /// <summary>まだ終わっていない頼み（搬送ごと）。</summary>
    private readonly Dictionary<TransportId, HostCommandId> _active = [];

    private readonly HashSet<Guid> _handled = [];
    private readonly Queue<Guid> _handledOrder = new();

    /// <summary>まだ終わっていない頼みの写し（問い合わせは、ロックを取らずにこれを読む）。受けた順。</summary>
    private volatile IReadOnlyList<HostCommand> _activeSnapshot = [];

    internal HostWorkLinkService(
        IHostCommandRepository repository,
        HostReportBook reports,
        IWorkLedger ledger,
        IWorkSettings settings,
        IEquipmentDirectory equipment,
        IDispatchingService dispatching,
        IAgvDirectory agvs,
        TimeProvider timeProvider)
    {
        _repository = repository;
        _reports = reports;
        _ledger = ledger;
        _settings = settings;
        _equipment = equipment;
        _dispatching = dispatching;
        _agvs = agvs;
        _timeProvider = timeProvider;
    }

    /// <summary>まだ上位へ届いていない報告（連番の順）。</summary>
    public IReadOnlyList<HostReport> PendingReports => _reports.Pending;

    /// <summary>上位へ報告を送れているか（最後に送ろうとしたとき）。</summary>
    public bool Connected => _reports.Connected;

    /// <summary>報告を裏で送り終えたあとの、組み立ての後始末（知らせたイベントを届ける）をつなぐ。</summary>
    public void AttachAfterBackgroundWork(Func<CancellationToken, Task> afterBackgroundWork) => _reports.AttachAfterBackgroundWork(afterBackgroundWork);

    /// <summary>裏で送っている報告を、送り終える（届くか、届かずに送り直しを待つ）まで待つ（テストと、時刻を手で進めるとき）。</summary>
    public Task WhenReportsIdleAsync() => _reports.WhenIdleAsync();

    public void Dispose()
    {
        _reports.Dispose();
        _gate.Dispose();
    }

    /// <summary>
    /// 残してある頼みと報告を読む（起動のとき）。配車の搬送は再起動で残らないので、終わっていなかった頼みは「中断した」と報告して終わりにする。
    /// </summary>
    internal async Task LoadAsync(CancellationToken cancellationToken)
    {
        await _reports.LoadAsync(cancellationToken).ConfigureAwait(false);
        await LockedAsync(
            async reports =>
            {
                foreach (var command in await _repository.LoadAsync(cancellationToken).ConfigureAwait(false))
                {
                    var loaded = command;
                    if (!command.Ended)
                    {
                        loaded = command with { Progress = HostTransportProgress.Interrupted, Waiting = HostWaitingReason.NotWaiting, Ended = true };
                        await _repository.SaveAsync(loaded, cancellationToken).ConfigureAwait(false);
                        reports.Add(new HostTransportProgressReport(loaded.Request.Command, HostTransportProgress.Interrupted));
                    }

                    _commands[loaded.Request.Command] = loaded;
                }
            },
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<HostRequestAnswer> RequestTransportAsync(HostWorkTransportRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        HostRequestAnswer? answer = null;
        await LockedAsync(
            async reports =>
            {
                var now = _timeProvider.GetUtcNow();
                var record = _ledger.Works().FirstOrDefault(w => w.Id == request.Work);
                var facts = new HostTransportFacts(
                    _commands.GetValueOrDefault(request.Command),
                    record,
                    record is not null && _active.Values.Any(active => _commands[active].Work == record.Number),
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

    /// <summary>受けて運ぶ（ロックの中で）：知らない ID なら記録を作り、配車へ頼み、受けた頼みを残す。</summary>
    private async Task<HostRequestAccepted> CarryAsync(
        HostWorkTransportRequest request, HostTransportPlan plan, WorkRecord? record, DateTimeOffset now, List<HostReportContent> reports, CancellationToken cancellationToken)
    {
        if (plan.RegisterAtSource)
        {
            record = await RegisterAsync(request.Work, plan.Source, cancellationToken).ConfigureAwait(false);
            reports.Add(new HostWorkLocationReport(record.Id, HostWorkPlace.Outside, HostWorkPlace.Of(record.Location)));
        }

        var number = (record ?? throw new InvalidOperationException($"ワーク {request.Work} の記録がありません。")).Number;

        // 配車への頼みの運ぶものの参照は、ワークの変わらない内部の番号（ワークの受け渡しが、この番号でワークを探す）
        var transport = await _dispatching.RequestTransportAsync(
            new TransportOrder(HostLinkTransports.WorkRequester, [number.CargoRef], plan.From.Panel, plan.From.Endpoint, plan.To.Panel, plan.To.Endpoint, plan.Carrier, plan.Priority, plan.NeededBy),
            cancellationToken).ConfigureAwait(false);
        var accepted = new HostRequestAccepted(plan.Waiting);
        var waiting = plan.Waiting != HostWaitingReason.NotWaiting;
        var command = new HostCommand(request, number, plan.Source, transport, accepted, now)
        {
            Progress = waiting ? HostTransportProgress.Waiting : HostTransportProgress.Accepted,
            Waiting = plan.Waiting,
        };
        try
        {
            await _repository.SaveAsync(command, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // 受けた頼みを残せなかった：覚えのない搬送を残さないよう、頼んだ搬送を取りやめてから、失敗をそのまま伝える（上位は、同じコマンド ID で送り直せる）
            await _dispatching.CancelAsync(transport, CancellationToken.None).ConfigureAwait(false);
            throw;
        }

        Remember(command);
        reports.Add(new HostTransportProgressReport(request.Command, HostTransportProgress.Accepted));
        if (waiting)
        {
            reports.Add(new HostTransportProgressReport(request.Command, HostTransportProgress.Waiting, plan.Waiting));
        }

        return accepted;
    }

    /// <summary>
    /// 知らない ID のワークを、添えた搬送元にあるものとして記録する。ローダーなら、ワークの管理の「入庫した」と同じ記録（形は、ローダーの入庫する形）。
    /// 装置なら、上位が知らせた装置の上のワークの記録（形は、装置の出す形。入庫のもとは、その装置）。
    /// </summary>
    private async Task<WorkRecord> RegisterAsync(WorkId work, WorkAcceptor source, CancellationToken cancellationToken)
    {
        var recorded = source switch
        {
            LoaderAcceptor { SerialNumber: var loader } =>
                await _ledger.ReportEnteredAsync(loader, ReadWorkId.Of(work), cancellationToken).ConfigureAwait(false) is WorkEntered { Work: var entered } && entered == work,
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
        HostCancelResult? refused = null;
        await LockedAsync(
            _ =>
            {
                if (!_commands.TryGetValue(command, out var found))
                {
                    refused = HostCancelResult.UnknownCommand;
                }
                else if (found.Ended)
                {
                    refused = HostCancelResult.NotCancelable;
                }
                else
                {
                    transport = found.Transport;
                }

                return Task.CompletedTask;
            },
            cancellationToken).ConfigureAwait(false);
        if (transport is null)
        {
            return refused ?? throw new InvalidOperationException("取りやめる搬送が決まっていません。");
        }

        // 取りやめは、ロックの外で頼む。取りやめたら、答えを返す前に、ここで終わりにして報告する。
        // 配車も取りやめを知らせてくるが（割り当て前でも、あとでも）、もう終わりにしてあるので、報告は重ならない
        var canceled = await _dispatching.CancelAsync(transport, cancellationToken).ConfigureAwait(false);
        if (canceled == TransportCancelResult.Canceled)
        {
            await AdvanceAsync(transport, HostTransportProgress.Canceled, HostWaitingReason.NotWaiting, cancellationToken).ConfigureAwait(false);
        }

        return HostEventReports.CancelResultOf(canceled);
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

    public IReadOnlyList<HostTransportStatus> Transports() =>
        [.. _activeSnapshot.Select(c => new HostTransportStatus(c.Request.Command, c.Request.Work, HostWorkPlace.Of(c.Source), HostWorkPlace.Of(c.Request.Destination), c.Progress, c.Waiting))];

    public IReadOnlyList<HostWorkLocation> WorkLocations() => [.. _ledger.Works().Select(w => new HostWorkLocation(w.Id, HostWorkPlace.Of(w.Location)))];

    public IReadOnlyList<HostAgvStatus> Agvs() => [.. _agvs.ListAgvs().Select(HostEventReports.AgvStatusOf)];

    public HostSystemStatus SystemStatus() =>new(_dispatching.IsRunning ? HostOperationState.Started : HostOperationState.Stopped);

    /// <summary>まだ終わっていない頼みの搬送と、運んでいるワーク（変わらない内部の番号。画面の AGV と搬送の一覧に出す）。</summary>
    public IReadOnlyDictionary<TransportId, WorkNumber> ActiveTrips() => _activeSnapshot.ToDictionary(c => c.Transport, c => c.Work);

    /// <summary>
    /// 運転状態を、停止にした（配車は、停止を知らせてこないので、停止を受けた組み立てが伝える）。全体の状態として報告する。
    /// </summary>
    public Task NoticeOperationStoppedAsync(CancellationToken cancellationToken) =>
        LockedAsync(
            reports =>
            {
                reports.Add(new HostOperationReport(HostOperationState.Stopped));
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
            : OnEventAsync(assigned.Metadata, reports => AdvanceLockedAsync(assigned.Transport, command => command.AssignAgv(), reports, cancellationToken), cancellationToken);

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
                reports.Add(new HostOperationReport(HostOperationState.Started));
                return Task.CompletedTask;
            },
            cancellationToken);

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
            },
            cancellationToken);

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
            reports =>
            {
                reports.Add(new HostWorkLocationReport(removed.Work, HostWorkPlace.Of(removed.LastLocation), HostWorkPlace.Outside));
                if (removed.LastLocation is not InAgv)
                {
                    transport = _activeSnapshot.FirstOrDefault(c => c.Work == removed.Number)?.Transport;
                }

                return Task.CompletedTask;
            },
            cancellationToken).ConfigureAwait(false);
        if (transport is null)
        {
            return;
        }

        // 取りやめは、ロックの外で頼む。取りやめられたら、ここで終わりにして報告する（受け渡しの途中などは、配車の知らせを待つ）
        if (await _dispatching.CancelAsync(transport, cancellationToken).ConfigureAwait(false) == TransportCancelResult.Canceled)
        {
            await AdvanceAsync(transport, HostTransportProgress.Canceled, HostWaitingReason.NotWaiting, cancellationToken).ConfigureAwait(false);
        }
    }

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
        LockedAsync(
            reports =>
            {
                if (!_handled.Add(metadata.EventId))
                {
                    return Task.CompletedTask;
                }

                _handledOrder.Enqueue(metadata.EventId);
                if (_handledOrder.Count > HandledEventsKept)
                {
                    _handled.Remove(_handledOrder.Dequeue());
                }

                return handle(reports);
            },
            cancellationToken);

    private Task AdvanceAsync(TransportId transport, HostTransportProgress progress, HostWaitingReason waiting, CancellationToken cancellationToken) =>
        LockedAsync(reports => AdvanceLockedAsync(transport, progress, waiting, reports, cancellationToken), cancellationToken);

    /// <summary>
    /// その搬送の頼みの進み具合を進める（ロックの中で）。変わったら、残してから、報告に足す。
    /// 上位の頼みでない搬送、もう終わった頼み、同じ進み具合なら、何もしない（<see cref="HostCommand.Advance"/>）。
    /// </summary>
    private Task AdvanceLockedAsync(TransportId transport, HostTransportProgress progress, HostWaitingReason waiting, List<HostReportContent> reports, CancellationToken cancellationToken) =>
        AdvanceLockedAsync(transport, command => command.Advance(progress, waiting), reports, cancellationToken);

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
    }

    /// <summary>その搬送の、まだ終わっていない頼み（ロックの中で）。</summary>
    private HostCommand? CommandOf(TransportId transport) => _active.TryGetValue(transport, out var id) ? _commands[id] : null;

    /// <summary>頼みを覚える（ロックの中で）。終わった頼みは、今ある搬送から外す。</summary>
    private void Remember(HostCommand command)
    {
        _commands[command.Request.Command] = command;
        if (command.Ended)
        {
            _active.Remove(command.Transport);
        }
        else
        {
            _active[command.Transport] = command.Request.Command;
        }

        _activeSnapshot = [.. _active.Values.Select(id => _commands[id]).OrderBy(c => c.AcceptedAt).ThenBy(c => c.Transport.Value)];
    }

    /// <summary>
    /// ロックを取る、ただ1つの包み。中で決めた報告を、ロックを持ったまま帳面に足す（進み具合と所在の変化の順番を、起きた順のまま残すため）。
    /// 途中で失敗しても、そこまでに決めた報告は足す（起きたことは、報告する）。上位へ送るのは、帳面が裏で行う。
    /// </summary>
    private async Task LockedAsync(Func<List<HostReportContent>, Task> action, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            List<HostReportContent> reports = [];
            try
            {
                await action(reports).ConfigureAwait(false);
            }
            finally
            {
                await _reports.AppendAsync(reports, CancellationToken.None).ConfigureAwait(false);
            }
        }
        finally
        {
            _gate.Release();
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
