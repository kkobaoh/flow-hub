using System.Globalization;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Consumables.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.HostLink.Contracts;
using FlowHub.HostLink.Domain;
using FlowHub.Traffic.Contracts;

namespace FlowHub.HostLink.Application;

/// <summary>受けた入れ物の頼み（コマンド ID ごとの覚え）を残す先。</summary>
internal interface IHostContainerCommandRepository
{
    Task<IReadOnlyList<HostContainerCommand>> LoadAsync(CancellationToken cancellationToken);

    /// <summary>加えるか、同じコマンド ID の覚えを書き換える。</summary>
    Task SaveAsync(HostContainerCommand command, CancellationToken cancellationToken);

    /// <summary>覚えを消す（終わってから決めた期間がたった頼み。2026-12-21）。</summary>
    Task DeleteAsync(IReadOnlyCollection<HostCommandId> commands, CancellationToken cancellationToken);
}

/// <summary>
/// 上位との連携の窓口（消耗品のスタンダード。docs/domain/host-link.md「消耗品のスタンダード」）。上位からの入れ物（プレート）の搬送の頼みを受けて配車へ頼み、
/// 取りやめと「物が外へ出た」の知らせを受け、配車と消耗品の管理（入れ物の記録）のイベントから、進み具合と所在の変化を、報告の帳面へ書く。
/// ワークのスタンダードの窓口（<see cref="HostWorkLinkService"/>）と同じ役割の、消耗品のぶん。
/// </summary>
/// <remarks>
/// <para>受けるか断るかの判断は Domain（<see cref="HostContainerTransportRules"/>）。進み具合の進め方（<see cref="HostProgressRules"/>）、ロックの包み（<see cref="HostLinkLock"/>）、
/// 報告の帳面（<see cref="HostReportChannel"/>）は、ワークの窓口と同じものを使う。</para>
/// <para>
/// ロックの順は、この窓口 → 入れ物の記録（→ 消耗品の管理） → 配車。取りやめを配車に頼むのは、ロックの外で行う。上位へ送るのは、報告の帳面が、裏で行う。
/// 受けた頼みは DB に残す。配車の搬送は再起動で残らないので、再起動したら、終わっていなかった頼みは「中断した」と報告して終わりにする（同じコマンド ID には、前の答えを返す）。
/// </para>
/// </remarks>
public sealed class HostConsumableLinkService : IHostConsumableLink, IDisposable
{
    private readonly IHostContainerCommandRepository _repository;
    private readonly HostReportChannel _reports;
    private readonly IContainerLedger _containers;
    private readonly IDispatchingService _dispatching;
    private readonly IAgvDirectory _agvs;
    private readonly TimeProvider _timeProvider;
    private readonly HostSystemReporting _systemReporting;
    private readonly HostLinkLock _lock;

    /// <summary>運転状態の報告を、起きた順に、1回ずつにする覚え（ロックの中で使う。この窓口が報告するときだけ）。</summary>
    private readonly HostOperationReportOrder _operationReports = new();

    /// <summary>受けた頼み（終わったものも。同じコマンド ID の頼みに、前の答えを返すため）。</summary>
    private readonly Dictionary<HostCommandId, HostContainerCommand> _commands = [];

    /// <summary>まだ終わっていない頼み（搬送ごと）。</summary>
    private readonly Dictionary<TransportId, HostCommandId> _active = [];

    /// <summary>まだ終わっていない頼みの写し（問い合わせは、ロックを取らずにこれを読む）。受けた順。</summary>
    private volatile IReadOnlyList<HostContainerCommand> _activeSnapshot = [];

    /// <param name="systemReporting">AGV の警報と運転の状態を、この窓口が報告するか（ワークの窓口と帳面を分け合うときは、ワークの窓口が報告する）。</param>
    internal HostConsumableLinkService(
        IHostContainerCommandRepository repository,
        HostReportChannel reports,
        IContainerLedger containers,
        IDispatchingService dispatching,
        IAgvDirectory agvs,
        TimeProvider timeProvider,
        HostSystemReporting systemReporting)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(reports);
        ArgumentNullException.ThrowIfNull(containers);
        ArgumentNullException.ThrowIfNull(dispatching);
        ArgumentNullException.ThrowIfNull(agvs);
        ArgumentNullException.ThrowIfNull(timeProvider);
        if (!Enum.IsDefined(systemReporting))
        {
            throw new ArgumentOutOfRangeException(nameof(systemReporting), systemReporting, "決めていない値です。");
        }

        _repository = repository;
        _reports = reports;
        _containers = containers;
        _dispatching = dispatching;
        _agvs = agvs;
        _timeProvider = timeProvider;
        _systemReporting = systemReporting;
        _lock = new HostLinkLock(reports.Book);
    }

    /// <summary>上位へ報告か確かめが届いているか（帳面を分け合う窓口で共通）。</summary>
    public HostReach Reach => _reports.Reach;

    /// <summary>裏で送っている報告を、送り終えるまで待つ（テストと、時刻を手で進めるとき）。</summary>
    public Task WhenReportsIdleAsync() => _reports.WhenIdleAsync();

    /// <summary>帳面は、持ち主（組み立て）が閉じる。</summary>
    public void Dispose() => _lock.Dispose();

    /// <summary>
    /// 残してある頼みを読む（起動のとき。帳面は、持ち主が先に読んである）。配車の搬送は再起動で残らないので、終わっていなかった頼みは「中断した」と報告して終わりにする。
    /// </summary>
    internal Task LoadAsync(CancellationToken cancellationToken) =>
        LockedAsync(
            async reports =>
            {
                foreach (var command in await _repository.LoadAsync(cancellationToken).ConfigureAwait(false))
                {
                    var loaded = command;
                    if (!command.Ended)
                    {
                        loaded = command with { Progress = HostTransportProgress.Interrupted, Waiting = HostWaitingReason.NotWaiting, Ended = true, ProgressAt = _timeProvider.GetUtcNow() };
                        await _repository.SaveAsync(loaded, cancellationToken).ConfigureAwait(false);
                        reports.Add(new HostContainerProgressReport(loaded.Request.Command, loaded.Request.Container, HostTransportProgress.Interrupted));
                    }

                    _commands[loaded.Request.Command] = loaded;
                }

                await ForgetEndedAsync(_timeProvider.GetUtcNow(), cancellationToken).ConfigureAwait(false);
            },
            cancellationToken);

    /// <summary>
    /// 終わってから決めた期間（<see cref="HostProgressRules.EndedRetention"/>）がたった頼みの覚えを消す（ロックの中で）。DB から消してから、手元から消す。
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

    public async Task<HostRequestAnswer> RequestTransportAsync(HostContainerTransportRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        HostRequestAnswer? answer = null;
        await LockedAsync(
            async reports =>
            {
                var now = _timeProvider.GetUtcNow();
                await ForgetEndedAsync(now, cancellationToken).ConfigureAwait(false);
                var record = _containers.Containers().FirstOrDefault(c => c.Id == request.Container);
                var facts = new HostContainerTransportFacts(
                    _commands.GetValueOrDefault(request.Command),
                    record,
                    _activeSnapshot.Any(active => active.Request.Container == request.Container),
                    _containers.Setup(),
                    _dispatching.IsRunning,
                    now);
                answer = HostContainerTransportRules.Decide(request, facts) switch
                {
                    HostContainerDecision.Replay { Answer: var previous } => previous,
                    HostContainerDecision.Refuse { Reason: var reason } => new HostRequestRefused(reason),
                    HostContainerDecision.Carry { Plan: var plan } => await CarryAsync(request, plan, now, reports, cancellationToken).ConfigureAwait(false),
                    var unknown => throw new InvalidOperationException($"知らない、頼みの判断です（{unknown}）。"),
                };
            },
            cancellationToken).ConfigureAwait(false);
        return answer ?? throw new InvalidOperationException("頼みへの答えが決まっていません。");
    }

    /// <summary>受けて運ぶ（ロックの中で）：知らない ID なら記録を作り、配車へ頼み、受けた頼みを残す。</summary>
    private async Task<HostRequestAccepted> CarryAsync(
        HostContainerTransportRequest request, HostContainerPlan plan, DateTimeOffset now, List<HostReportContent> reports, CancellationToken cancellationToken)
    {
        if (plan.RegisterAtSource)
        {
            if (await _containers.RegisterFoundAsync(request.Container, request.Kind, plan.Source, cancellationToken).ConfigureAwait(false) != ContainerRegisterResult.Registered)
            {
                throw new InvalidOperationException($"入れ物 {request.Container} を、{plan.Source.Name} にあるものとして記録できませんでした。");
            }

            reports.Add(new HostContainerLocationReport(request.Container, HostWorkPlace.Outside, HostWorkPlace.Of(plan.Source)));
        }

        var transport = await _dispatching.RequestTransportAsync(
            new TransportOrder(HostLinkTransports.ConsumableRequester, [request.Container.CargoRef], plan.From.Panel, plan.From.Endpoint, plan.To.Panel, plan.To.Endpoint, plan.Carrier, plan.Priority, plan.NeededBy),
            cancellationToken).ConfigureAwait(false);
        var waiting = plan.Waiting != HostWaitingReason.NotWaiting;
        var command = new HostContainerCommand(request, plan.Source, transport, new HostRequestAccepted(plan.Waiting), now)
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
            // 覚えのない搬送を残さないよう、頼んだ搬送を取りやめてから、失敗をそのまま伝える（上位は、同じコマンド ID で送り直せる）
            await _dispatching.CancelAsync(transport, TransportCancelScope.AnyStage, CancellationToken.None).ConfigureAwait(false);
            throw;
        }

        Remember(command);
        reports.Add(new HostContainerProgressReport(request.Command, request.Container, HostTransportProgress.Accepted));
        if (waiting)
        {
            reports.Add(new HostContainerProgressReport(request.Command, request.Container, HostTransportProgress.Waiting, plan.Waiting));
        }

        return command.Answer;
    }

    public async Task<HostCancelResult> CancelAsync(HostCommandId command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        TransportId? transport = null;
        HostCancelResult? decided = null;
        await LockedAsync(
            _ =>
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
                    transport = found.Transport;
                }

                return Task.CompletedTask;
            },
            cancellationToken).ConfigureAwait(false);
        if (transport is null)
        {
            return decided ?? throw new InvalidOperationException("取りやめる搬送が決まっていません。");
        }

        // 取りやめは、ロックの外で頼む。取りやめたら、答えを返す前に、ここで終わりにして報告する（配車の知らせとは重ならない）
        var canceled = await _dispatching.CancelAsync(transport, TransportCancelScope.AnyStage, cancellationToken).ConfigureAwait(false);
        if (canceled == TransportCancelResult.Canceled)
        {
            await LockedAsync(reports => AdvanceLockedAsync(transport, c => c.Advance(HostTransportProgress.Canceled, HostWaitingReason.NotWaiting, _timeProvider.GetUtcNow()), reports, cancellationToken), cancellationToken).ConfigureAwait(false);
        }

        return HostEventReports.CancelResultOf(canceled);
    }

    public async Task<HostTakenOutResult> ReportTakenOutAsync(ContainerId container, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(container);

        // 記録から外す決まりは、画面の「取り除いた」と同じ（入れ物の記録）。外したことの報告と、積む前の搬送の取りやめは、外したことのイベントで行う
        return await _containers.RemoveAsync(container, cancellationToken).ConfigureAwait(false) switch
        {
            ContainerChangeResult.Saved => HostTakenOutResult.Removed,
            ContainerChangeResult.NotFound => HostTakenOutResult.UnknownWork,
            var other => throw new InvalidOperationException($"知らない、記録から外した結果です（{other}）。"),
        };
    }

    public IReadOnlyList<HostContainerTransportStatus> Transports() =>
        [.. _activeSnapshot.Select(c => new HostContainerTransportStatus(
            c.Request.Command, c.Request.Container, c.Request.Kind, HostWorkPlace.Of(c.Source), HostWorkPlace.Of(c.Request.Destination), c.Progress, c.Waiting))];

    public IReadOnlyList<HostContainerLocation> ContainerLocations() =>
        [.. _containers.Containers().Select(c => new HostContainerLocation(c.Id, c.Kind, HostWorkPlace.Of(c.Location)))];

    public IReadOnlyList<HostAgvStatus> Agvs() => [.. _agvs.ListAgvs().Select(HostEventReports.AgvStatusOf)];

    public HostSystemStatus SystemStatus() => new(_dispatching.IsRunning ? HostOperationState.Started : HostOperationState.Stopped);

    /// <summary>まだ終わっていない頼みの搬送と、運んでいる入れ物（画面の AGV と搬送の一覧に出す）。</summary>
    public IReadOnlyDictionary<TransportId, ContainerId> ActiveTrips() => _activeSnapshot.ToDictionary(c => c.Transport, c => c.Request.Container);

    /// <summary>
    /// 運転状態を、画面で停止にした（配車は、停止を知らせてこないので、停止を受けた組み立てが伝える）。スタートから停止に変わったときだけ、全体の状態として報告する
    /// （この窓口が報告するときだけ。スタートの知らせがまだ届いていなければ、スタート → 停止の順に。<see cref="HostOperationReportOrder"/>）。
    /// </summary>
    /// <param name="wasRunning">停止にする前に、スタートしていたか。</param>
    public Task NoticeStoppedOnScreenAsync(bool wasRunning, CancellationToken cancellationToken) =>
        NoticeStoppedAsync(() => _operationReports.OnStopped(wasRunning), cancellationToken);

    /// <summary>起動したときに、運転状態を停止にした（いつも停止から始める）。全体の状態として報告する（この窓口が報告するときだけ）。</summary>
    public Task NoticeStoppedOnLaunchAsync(CancellationToken cancellationToken) =>
        NoticeStoppedAsync(_operationReports.OnStoppedOnLaunch, cancellationToken);

    // ---- 配車のイベント ----

    internal Task OnTransportAssignedAsync(TransportAssigned assigned, CancellationToken cancellationToken) =>
        OnProgressAsync(assigned.Metadata, assigned.Requester, assigned.Transport, c => c.AssignAgv(_timeProvider.GetUtcNow()), cancellationToken);

    internal Task OnTransportCompletedAsync(TransportCompleted completed, CancellationToken cancellationToken) =>
        OnProgressAsync(completed.Metadata, completed.Requester, completed.Transport, c => c.Advance(HostTransportProgress.Completed, HostWaitingReason.NotWaiting, _timeProvider.GetUtcNow()), cancellationToken);

    internal Task OnTransportCanceledAsync(TransportCanceled canceled, CancellationToken cancellationToken) =>
        OnProgressAsync(canceled.Metadata, canceled.Requester, canceled.Transport, c => c.Advance(HostTransportProgress.Canceled, HostWaitingReason.NotWaiting, _timeProvider.GetUtcNow()), cancellationToken);

    internal Task OnTransportCanceledBeforeAssignmentAsync(TransportCanceledBeforeAssignment canceled, CancellationToken cancellationToken) =>
        OnProgressAsync(canceled.Metadata, canceled.Requester, canceled.Transport, c => c.Advance(HostTransportProgress.Canceled, HostWaitingReason.NotWaiting, _timeProvider.GetUtcNow()), cancellationToken);

    internal Task OnTransportInterruptedAsync(TransportInterrupted interrupted, CancellationToken cancellationToken) =>
        OnProgressAsync(interrupted.Metadata, interrupted.Requester, interrupted.Transport, c => c.Advance(HostTransportProgress.Interrupted, HostWaitingReason.NotWaiting, _timeProvider.GetUtcNow()), cancellationToken);

    internal Task OnTransportUnassignableAsync(TransportUnassignable unassignable, CancellationToken cancellationToken) =>
        OnProgressAsync(
            unassignable.Metadata, unassignable.Requester, unassignable.Transport, c => c.Advance(HostTransportProgress.Waiting, HostEventReports.WaitingOf(unassignable.Reason), _timeProvider.GetUtcNow()), cancellationToken);

    internal Task OnTransferOverdueAsync(TransferOverdue overdue, CancellationToken cancellationToken) =>
        overdue.Requester != HostLinkTransports.ConsumableRequester
            ? Task.CompletedTask
            : _lock.OnEventAsync(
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
        OnSystemReportAsync(started.Metadata, _operationReports.OnStarted, cancellationToken); // 先に報告してあるスタートなら、重ねない

    // ---- 交通整理のイベント（AGV の警報。この窓口が報告するときだけ） ----

    internal Task OnAgvFaultedAsync(AgvFaulted faulted, CancellationToken cancellationToken) =>
        OnSystemReportAsync(faulted.Metadata, HostEventReports.AgvError(faulted.Agv), cancellationToken);

    internal Task OnAgvStoppedAsync(AgvStopped stopped, CancellationToken cancellationToken) =>
        OnSystemReportAsync(stopped.Metadata, HostEventReports.AgvEmergencyStopped(stopped.Agv), cancellationToken);

    internal Task OnAgvContactLostAsync(AgvContactLost lost, CancellationToken cancellationToken) =>
        OnSystemReportAsync(lost.Metadata, HostEventReports.AgvContactLost(lost.Agv, lost.LastContactAt), cancellationToken);

    // ---- 消耗品の管理（入れ物の記録）のイベント ----

    /// <summary>入れ物の所在が変わった。上位の頼みの搬送で積んだ・降ろしたなら、進み具合を先に報告し、続けて所在の変化を報告する。</summary>
    internal Task OnContainerLocationChangedAsync(ContainerLocationChanged changed, CancellationToken cancellationToken) =>
        _lock.OnEventAsync(
            changed.Metadata,
            async reports =>
            {
                if (HostEventReports.ProgressOf(changed.Before, changed.After) is var (transport, progress))
                {
                    await AdvanceLockedAsync(transport, c => c.Advance(progress, HostWaitingReason.NotWaiting, _timeProvider.GetUtcNow()), reports, cancellationToken).ConfigureAwait(false);
                }

                if (HostEventReports.LocationChange(changed.Container, changed.Before, changed.After) is { } report)
                {
                    reports.Add(report);
                }
            },
            cancellationToken);

    /// <summary>
    /// 入れ物が記録から外れた（上位が「外へ出た」と知らせた、人が画面で取り除いた）。所在の変化（外へ出た）を報告し、その入れ物を運ぶ上位の頼みの搬送が、
    /// まだ積んでいなければ取りやめる（画面の「取り除いた」と同じ。積んだあとは取りやめない）。
    /// </summary>
    internal async Task OnContainerRemovedAsync(ContainerRemoved removed, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(removed);
        TransportId? transport = null;
        await _lock.OnEventAsync(
            removed.Metadata,
            reports =>
            {
                reports.Add(new HostContainerLocationReport(removed.Container, HostWorkPlace.Of(removed.LastLocation), HostWorkPlace.Outside));
                if (removed.LastLocation is not ContainerInAgv && _activeSnapshot.FirstOrDefault(c => c.Request.Container == removed.Container) is { } command)
                {
                    transport = command.Transport;
                }

                return Task.CompletedTask;
            },
            cancellationToken).ConfigureAwait(false);
        if (transport is null)
        {
            return;
        }

        // 取りやめは、ロックの外で頼む。取りやめられたら、ここで終わりにして報告する（受け渡しの途中などは、配車の知らせを待つ）
        if (await _dispatching.CancelAsync(transport, TransportCancelScope.AnyStage, cancellationToken).ConfigureAwait(false) == TransportCancelResult.Canceled)
        {
            await LockedAsync(reports => AdvanceLockedAsync(transport, c => c.Advance(HostTransportProgress.Canceled, HostWaitingReason.NotWaiting, _timeProvider.GetUtcNow()), reports, cancellationToken), cancellationToken).ConfigureAwait(false);
        }
    }

    internal Task OnContainerTransferMismatchedAsync(ContainerTransferMismatched mismatched, CancellationToken cancellationToken) =>
        OnCommandReportAsync(mismatched.Metadata, mismatched.Transport, command => new HostContainerIdMismatchReport(command.Request.Command, mismatched.Expected, mismatched.Reported), cancellationToken);

    internal Task OnContainerTransferNotGrantedAsync(ContainerTransferNotGranted notGranted, CancellationToken cancellationToken) =>
        OnCommandReportAsync(
            notGranted.Metadata,
            notGranted.Transport,
            command => new HostAlarmReport(
                HostAlarm.TransferNotGranted,
                $"コマンド {command.Request.Command}：入れ物 {notGranted.Cargo} の、{TransferPartnerReference.DisplayName(notGranted.Partner)} との受け渡しの許可を出しませんでした（{RefusalText(notGranted.Reason)}）。"),
            cancellationToken);

    internal Task OnContainerTransferGrantFailedAsync(ContainerTransferGrantFailed failed, CancellationToken cancellationToken) =>
        OnCommandReportAsync(
            failed.Metadata,
            failed.Transport,
            command => new HostAlarmReport(HostAlarm.TransferGrantFailed, $"コマンド {command.Request.Command}：入れ物 {failed.Container} の受け渡しの許可を、{failed.Partner} へ送れませんでした（{failed.Error}）。"),
            cancellationToken);

    private static string RefusalText(ContainerTransferRefusal reason) => reason switch
    {
        ContainerTransferRefusal.RequestUnreadable => "頼みを読めない",
        ContainerTransferRefusal.ContainerNotFound => "入れ物が記録にない",
        ContainerTransferRefusal.ContainerNotThere => "入れ物が、受け渡しの相手のところにない",
        _ => throw new ArgumentOutOfRangeException(nameof(reason), reason, "知らない、許可を出さなかったわけです。"),
    };

    // ---- ここから下は、ロックと後始末 ----

    /// <summary>その搬送の頼みについての報告（上位の頼みの搬送でなければ、何もしない）。</summary>
    private Task OnCommandReportAsync(EventMetadata metadata, TransportId transport, Func<HostContainerCommand, HostReportContent> report, CancellationToken cancellationToken) =>
        _lock.OnEventAsync(
            metadata,
            reports =>
            {
                if (CommandOf(transport) is { } command)
                {
                    reports.Add(report(command));
                }

                return Task.CompletedTask;
            },
            cancellationToken);

    /// <summary>AGV の警報と全体の状態（この窓口が報告するときだけ）。</summary>
    private Task OnSystemReportAsync(EventMetadata metadata, HostReportContent report, CancellationToken cancellationToken) =>
        OnSystemReportAsync(metadata, () => [report], cancellationToken);

    /// <summary>AGV の警報と全体の状態（この窓口が報告するときだけ）。報告は、ロックの中で決める。</summary>
    private Task OnSystemReportAsync(EventMetadata metadata, Func<IEnumerable<HostReportContent>> decide, CancellationToken cancellationToken) =>
        _systemReporting == HostSystemReporting.Reports
            ? _lock.OnEventAsync(
                metadata,
                reports =>
                {
                    reports.AddRange(decide());
                    return Task.CompletedTask;
                },
                cancellationToken)
            : Task.CompletedTask;

    /// <summary>全体の状態（停止）を、ロックの中で決めて報告する（この窓口が報告するときだけ）。</summary>
    private Task NoticeStoppedAsync(Func<IEnumerable<HostReportContent>> decide, CancellationToken cancellationToken) =>
        _systemReporting == HostSystemReporting.Reports
            ? LockedAsync(
                reports =>
                {
                    reports.AddRange(decide());
                    return Task.CompletedTask;
                },
                cancellationToken)
            : Task.CompletedTask;

    /// <summary>搬送の進み具合のイベント。上位の頼み（入れ物）の搬送だけを扱う。</summary>
    private Task OnProgressAsync(EventMetadata metadata, string requester, TransportId transport, Func<HostContainerCommand, HostContainerCommand> advance, CancellationToken cancellationToken) =>
        requester != HostLinkTransports.ConsumableRequester
            ? Task.CompletedTask
            : _lock.OnEventAsync(metadata, reports => AdvanceLockedAsync(transport, advance, reports, cancellationToken), cancellationToken);

    /// <summary>
    /// その搬送の頼みを、Domain の決まり（<paramref name="advance"/>）で進める（ロックの中で）。変わったら、残してから、報告に足す。変わらなければ、何もしない。
    /// </summary>
    private async Task AdvanceLockedAsync(TransportId transport, Func<HostContainerCommand, HostContainerCommand> advance, List<HostReportContent> reports, CancellationToken cancellationToken)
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
        reports.Add(new HostContainerProgressReport(advanced.Request.Command, advanced.Request.Container, advanced.Progress, advanced.Waiting));
    }

    /// <summary>その搬送の、まだ終わっていない頼み（ロックの中で）。</summary>
    private HostContainerCommand? CommandOf(TransportId transport) => _active.TryGetValue(transport, out var id) ? _commands[id] : null;

    /// <summary>頼みを覚える（ロックの中で）。終わった頼みは、今ある搬送から外す。</summary>
    private void Remember(HostContainerCommand command)
    {
        var id = command.Request.Command;
        _commands[id] = command;
        if (command.Ended)
        {
            _active.Remove(command.Transport);
        }
        else
        {
            _active[command.Transport] = id;
        }

        _activeSnapshot = [.. _active.Values.Select(active => _commands[active]).OrderBy(c => c.AcceptedAt).ThenBy(c => c.Request.Command.Value, StringComparer.Ordinal)];
    }

    /// <summary>ロックを取る、ただ1つの包み（<see cref="HostLinkLock"/>。中で決めた報告を、ロックを持ったまま帳面に足す）。</summary>
    private Task LockedAsync(Func<List<HostReportContent>, Task> action, CancellationToken cancellationToken) => _lock.LockedAsync(action, cancellationToken);
}
