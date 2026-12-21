using System.Globalization;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.HostLink.Contracts;
using FlowHub.HostLink.Domain;
using FlowHub.Traffic.Contracts;
using FlowHub.Works.Contracts;

namespace FlowHub.HostLink.Application;

/// <summary>受けた指定（コマンド ID ごとの覚え）を残す先。</summary>
internal interface IHostDesignationRepository
{
    Task<IReadOnlyList<HostDesignation>> LoadAsync(CancellationToken cancellationToken);

    /// <summary>加えるか、同じコマンド ID の覚えを書き換える。</summary>
    Task SaveAsync(HostDesignation designation, CancellationToken cancellationToken);

    /// <summary>覚えを消す（使い終えてから決めた期間がたった指定。2026-12-21）。</summary>
    Task DeleteAsync(IReadOnlyCollection<HostCommandId> commands, CancellationToken cancellationToken);
}

/// <summary>
/// セルとしての窓口（上位とつなぐインテグレーテッド）。このシステムを製造セル（1台の大きな装置）に見立て、上位からの入庫の指定
/// （ワークごとのレシピ・サイズ・優先度）、指定の取り消し、優先度の変更、運転のスタートと停止、問い合わせを受け、ワークの入りと出、工程の進み具合、
/// セルの中の搬送の様子、警報、全体の状態を、報告の帳面（<see cref="HostReportBook"/>）へ書く。
/// docs/domain/host-link.md「インテグレーテッドで上位と通信する（1台の装置として）」。
/// </summary>
/// <remarks>
/// <para>
/// セルの中（何をどこへ運ぶか、加工のリクエスト）は、ワークの管理とワークの搬送計画が、今までどおり回す。この窓口は、搬送を頼まず、装置に指示を出さない。
/// 指定・優先度の変更・取り消しは、ワークの記録の窓口（画面が使っているもの）を呼ぶ。ワークの管理と配車は、モードも上位も知らない。
/// </para>
/// <para>判断は Domain（<see cref="HostDesignationRules"/>、<see cref="HostOperationRules"/>、<see cref="HostCellReports"/>）。この窓口は、ロックを取って今の様子を読み、決めたことを実行する。</para>
/// <para>
/// ロックの順は、この窓口 → ワークの管理 → 配車（下のコンテキストは、この窓口を呼ばない。イベントは、ロックの外で届く）。
/// 上位へ送るのは、報告の帳面が、裏で行う（このロックを持ったまま、上位との通信を待たない）。
/// </para>
/// <para>
/// 受けた指定（入庫を待って覚えたものも）は、DB に残す（再起動で失わない）。だれが運転を止めたかは、運転状態と同じく、メモリーにだけ持つ
/// （起動のときは、いつも停止から始まり、人が止めたものとして扱う）。
/// </para>
/// </remarks>
public sealed class HostCellLinkService : IHostCellLink, IDisposable
{
    private readonly IHostDesignationRepository _repository;
    private readonly HostReportBook _reports;
    private readonly IWorkLedger _ledger;
    private readonly IWorkSettings _settings;
    private readonly IHostOperationSwitch _operation;
    private readonly IAgvDirectory _agvs;
    private readonly IEventPublisher _publisher;
    private readonly TimeProvider _timeProvider;

    /// <summary>ロックの包み（ロックを取る入り口は、すべてここを通す。上位との連携の窓口で共通）。</summary>
    private readonly HostLinkLock _lock;

    /// <summary>受けた指定（使い終えたものも。同じコマンド ID の指定に、前の答えを返すため）。</summary>
    private readonly Dictionary<HostCommandId, HostDesignation> _designations = [];

    /// <summary>積んだと報告した搬送と、運んでいるワーク（終わった・中断した・取りやめたを、同じ搬送の番号とワークの ID で報告するため。メモリーにだけ持つ）。</summary>
    private readonly Dictionary<TransportId, WorkId> _trips = [];

    /// <summary>入庫を待って覚えている指定の写し（問い合わせは、ロックを取らずにこれを読む）。受けた順。</summary>
    private volatile IReadOnlyList<HostDesignation> _pendingSnapshot = [];

    /// <summary>最後に停止にしたときに覚えた、だれが止めたか（<see cref="HostOperationHold"/> の値。起動のときは、人）。</summary>
    private volatile int _lastStop = (int)HostOperationHold.StoppedByPerson;

    /// <summary>運転状態の報告を、起きた順に、1回ずつにする覚え（ロックの中で使う）。</summary>
    private readonly HostOperationReportOrder _operationReports = new();

    internal HostCellLinkService(
        IHostDesignationRepository repository,
        HostReportBook reports,
        IWorkLedger ledger,
        IWorkSettings settings,
        IHostOperationSwitch operation,
        IAgvDirectory agvs,
        IEventPublisher publisher,
        TimeProvider timeProvider)
    {
        _repository = repository;
        _reports = reports;
        _ledger = ledger;
        _settings = settings;
        _operation = operation;
        _agvs = agvs;
        _publisher = publisher;
        _timeProvider = timeProvider;
        _lock = new HostLinkLock(reports);
    }

    /// <summary>
    /// 報告の帳面を、ほかの窓口（消耗品の搬送の頼みの窓口）と分け合っているか（分け合っていれば、帳面を読むのも閉じるのも、持ち主の組み立てが行う）。
    /// </summary>
    internal bool SharesReports { get; init; }

    /// <summary>まだ上位へ届いていない報告（連番の順）。</summary>
    public IReadOnlyList<HostReport> PendingReports => _reports.Pending;

    /// <summary>上位へ報告が届いているか（最後に送ろうとしたとき）。届かなかったら「切れている」、届いたら戻す。</summary>
    /// <summary>上位へ報告か確かめが届いているか（起動してから、最初の結果が出るまでは、まだわからない）。</summary>
    public HostReach Reach => _reports.Reach;

    /// <summary>報告を裏で送り終えたあとに呼ぶ、組み立ての後始末（たまったイベントを届ける）をつなぐ。</summary>
    public void AttachAfterBackgroundWork(Func<CancellationToken, Task> afterBackgroundWork) => _reports.AttachAfterBackgroundWork(afterBackgroundWork);

    /// <summary>裏で送っている報告を、送り終えるまで待つ（テストと、時刻を手で進めるとき）。</summary>
    public Task WhenReportsIdleAsync() => _reports.WhenIdleAsync();

    public void Dispose()
    {
        if (!SharesReports)
        {
            _reports.Dispose();
        }

        _lock.Dispose();
    }

    /// <summary>残してある指定と報告を読む（起動のとき）。入庫を待って覚えた指定は、そのまま待つ。</summary>
    internal async Task LoadAsync(CancellationToken cancellationToken)
    {
        if (!SharesReports)
        {
            await _reports.LoadAsync(cancellationToken).ConfigureAwait(false); // 分け合う帳面は、持ち主が先に読んである
        }

        await LockedAsync(
            async _ =>
            {
                foreach (var designation in await _repository.LoadAsync(cancellationToken).ConfigureAwait(false))
                {
                    _designations[designation.Request.Command] = designation;
                }

                await ForgetUsedAsync(_timeProvider.GetUtcNow(), cancellationToken).ConfigureAwait(false);
                RefreshPending();
            },
            cancellationToken).ConfigureAwait(false);
    }

    // ---- 上位からの頼み ----

    public async Task<HostDesignationAnswer> DesignateAsync(HostDesignationRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        HostDesignationAnswer? answer = null;
        var why = string.Empty;
        await LockedAsync(
            async reports =>
            {
                await ForgetUsedAsync(_timeProvider.GetUtcNow(), cancellationToken).ConfigureAwait(false);
                var decision = HostDesignationRules.Decide(request, FactsFor(request));
                why = decision.Why;
                switch (decision)
                {
                    case HostDesignationDecision.Replay { Answer: var previous }:
                        answer = previous;
                        break;
                    case HostDesignationDecision.Refuse { Reason: var reason }:
                        answer = new HostDesignationRefused(reason);
                        break;
                    case HostDesignationDecision.Remember:
                        answer = await RememberAsync(request, cancellationToken).ConfigureAwait(false);
                        break;
                    case HostDesignationDecision.Apply:
                        var result = await _ledger.DesignateAsUpstreamAsync(request.Work, request.Recipe, request.Size, request.Priority, cancellationToken).ConfigureAwait(false);
                        switch (result)
                        {
                            case DesignationResult.Designated:
                                await SaveAsync(new HostDesignation(request, HostDesignationState.Designated, HostDesignationStatus.Applied, _timeProvider.GetUtcNow()), cancellationToken).ConfigureAwait(false);
                                reports.Add(new HostWorkDesignatedReport(request.Work, request.Recipe, HostDesignator.Host));
                                answer = new HostDesignationAccepted(HostDesignationState.Designated);
                                break;
                            case DesignationResult.WorkNotFound:
                                // 判断のあとに、記録から外れた（取り出された、など）。まだ入庫していない ID と同じに、覚える
                                why = $"ワーク {request.Work} が記録から外れたので、指定を覚えます（入庫したら当てます）。";
                                answer = await RememberAsync(request, cancellationToken).ConfigureAwait(false);
                                break;
                            default:
                                var refusal = HostDesignationRules.RefusalOf(result);
                                why = $"ワークの記録が、ワーク {request.Work} への指定を断りました（{refusal}）。";
                                answer = new HostDesignationRefused(refusal);
                                break;
                        }

                        break;
                    default:
                        throw new InvalidOperationException($"知らない、指定の判断です（{decision}）。");
                }
            },
            cancellationToken).ConfigureAwait(false);
        var decided = answer ?? throw new InvalidOperationException("指定への答えが決まっていません。");
        await NoticeAsync(HostCellDecisionKind.Designation, $"コマンド {request.Command}（ワーク {request.Work}、レシピ {request.Recipe.Value}）", $"{AnswerText(decided)}：{why}").ConfigureAwait(false);
        return decided;
    }

    public async Task<HostDesignationCancelResult> CancelDesignationAsync(WorkId work, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(work);
        var result = HostDesignationCancelResult.NotDesignated;
        var why = string.Empty;
        await LockedAsync(
            async _ =>
            {
                var decision = HostDesignationRules.DecideCancel(_settings.DesignationSource(), PendingFor(work));
                why = decision.Why;
                switch (decision)
                {
                    case HostCancelDecision.Refuse { Result: var refused }:
                        result = refused;
                        break;
                    case HostCancelDecision.DropRemembered { Designation: var pending }:
                        await SaveAsync(pending.Close(HostDesignationStatus.Canceled, _timeProvider.GetUtcNow()), cancellationToken).ConfigureAwait(false);
                        result = HostDesignationCancelResult.Canceled;
                        break;
                    case HostCancelDecision.Withdraw:
                        result = HostDesignationRules.CancelResultOf(await _ledger.WithdrawDesignationAsync(work, cancellationToken).ConfigureAwait(false));
                        break;
                    default:
                        throw new InvalidOperationException($"知らない、指定の取り消しの判断です（{decision}）。");
                }
            },
            cancellationToken).ConfigureAwait(false);
        await NoticeAsync(HostCellDecisionKind.DesignationCancel, $"ワーク {work}", $"{result}：{why}").ConfigureAwait(false);
        return result;
    }

    public async Task<HostPriorityChangeResult> ChangePriorityAsync(WorkId work, WorkPriority priority, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(work);
        ArgumentNullException.ThrowIfNull(priority);
        return await _ledger.ChangePriorityAsync(work, priority, cancellationToken).ConfigureAwait(false) switch
        {
            WorkChangeResult.Saved => HostPriorityChangeResult.Saved,
            WorkChangeResult.NotFound => HostPriorityChangeResult.WorkNotFound,
            WorkChangeResult.NotDesignated => HostPriorityChangeResult.NotDesignated,
            var other => throw new InvalidOperationException($"優先度の変更では起きない結果です（{other}）。"),
        };
    }

    public async Task<HostStartResult> StartOperationAsync(CancellationToken cancellationToken)
    {
        var result = HostStartResult.StoppedByPerson;
        var why = string.Empty;
        await LockedAsync(
            async _ =>
            {
                var decision = HostOperationRules.DecideHostStart(Hold);
                why = decision.Why;
                result = decision switch
                {
                    HostStartDecision.Refuse { Result: var refused } => refused,
                    HostStartDecision.Accept => await _operation.StartAsync(cancellationToken).ConfigureAwait(false), // スタートしたことは、配車の知らせ（OperationStarted）で報告する
                    _ => throw new InvalidOperationException($"知らない、スタートの判断です（{decision}）。"),
                };
            },
            cancellationToken).ConfigureAwait(false);
        await NoticeAsync(HostCellDecisionKind.OperationStart, "上位からの運転のスタート", $"{result}：{why}").ConfigureAwait(false);
        return result;
    }

    public async Task StopOperationAsync(CancellationToken cancellationToken)
    {
        var hold = HostOperationHold.StoppedByPerson;
        await LockedAsync(
            async reports =>
            {
                var before = Hold;
                await _operation.StopAsync(cancellationToken).ConfigureAwait(false);
                hold = NoteStopped(before, HostStopper.Host, reports);
            },
            cancellationToken).ConfigureAwait(false);
        await NoticeAsync(HostCellDecisionKind.OperationStop, "上位からの運転の停止", $"停止にしました（{hold}）。").ConfigureAwait(false);
    }

    // ---- 問い合わせ（ロックを取らずに、写しを読む） ----

    public IReadOnlyList<HostCellWork> Works() => [.. _ledger.Works().Select(HostCellReports.WorkOf)];

    public IReadOnlyList<HostCellPendingDesignation> PendingDesignations() =>
        [.. _pendingSnapshot.Select(d => new HostCellPendingDesignation(d.Request.Command, d.Request.Work, d.Request.Recipe, d.Request.Size, d.Request.Priority))];

    public IReadOnlyList<HostCellDevice> Devices()
    {
        var works = _ledger.Works();
        var accepting = _ledger.Acceptances().Select(a => a.Acceptor).OfType<DeviceAcceptor>().Select(a => a.SerialNumber).ToHashSet();
        return
        [
            .. _settings.DeviceSettings()
                .OrderBy(d => d.Device.Value, StringComparer.Ordinal)
                .Select(d => new HostCellDevice(
                    d.Device,
                    accepting.Contains(d.Device),
                    [.. works.Where(w => w.Location is OnDevice { Device: var at } && at == d.Device).Select(w => w.Id)])),
        ];
    }

    public IReadOnlyList<HostAgvStatus> Agvs() => [.. _agvs.ListAgvs().Select(HostEventReports.AgvStatusOf)];

    public HostCellStatus Status() => new(Hold);

    /// <summary>今の運転状態と、だれが止めたか。</summary>
    public HostOperationHold Hold => HostOperationRules.HoldOf(_operation.IsRunning, (HostOperationHold)_lastStop);

    // ---- 画面の操作（組み立てが呼ぶ） ----

    /// <summary>画面からの入庫の指定を、どう扱うか（今の、入庫の指定をするもとと、上位との通信の様子から）。</summary>
    public HostScreenDesignation ScreenDesignation() =>
        HostScreenDesignationRules.Decide(_settings.DesignationSource(), Reach switch
        {
            HostReach.Unconfirmed => HostCellConnection.Unconfirmed,
            HostReach.Reachable => HostCellConnection.Connected,
            HostReach.Unreachable => HostCellConnection.Disconnected,
            var unknown => throw new InvalidOperationException($"知らない、上位との通信の様子です（{unknown}）。"),
        });

    /// <summary>
    /// 画面から、入庫の指定をする。上位が指定する現場では、上位とつながっているあいだは断り（<see cref="DesignationResult.DesignatedByUpstream"/>）、
    /// 上位との通信が切れているあいだだけ、上位の代わりに受ける。指定したことは、上位へ報告する（切れているあいだは、帳面にたまる）。
    /// </summary>
    public async Task<DesignationResult> DesignateOnScreenAsync(WorkId work, RecipeId recipe, WorkSizeId size, WorkPriority priority, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(work);
        ArgumentNullException.ThrowIfNull(recipe);
        ArgumentNullException.ThrowIfNull(size);
        ArgumentNullException.ThrowIfNull(priority);
        var result = DesignationResult.DesignatedByUpstream;
        var how = HostScreenDesignation.ByHost;
        await LockedAsync(
            async reports =>
            {
                how = ScreenDesignation();
                result = how switch
                {
                    HostScreenDesignation.OnScreen => await _ledger.DesignateAsync(work, recipe, size, priority, cancellationToken).ConfigureAwait(false),
                    HostScreenDesignation.StandingIn => await _ledger.DesignateAsUpstreamAsync(work, recipe, size, priority, cancellationToken).ConfigureAwait(false),
                    HostScreenDesignation.ByHost => DesignationResult.DesignatedByUpstream,
                    _ => throw new InvalidOperationException($"知らない、画面からの指定の扱いです（{how}）。"),
                };
                if (result == DesignationResult.DesignatedOnScreen)
                {
                    // 判断のあとに、入庫の指定をするもとが「画面」に変わっていた：画面からの指定として頼み直す
                    result = await _ledger.DesignateAsync(work, recipe, size, priority, cancellationToken).ConfigureAwait(false);
                }

                if (result == DesignationResult.Designated)
                {
                    reports.Add(new HostWorkDesignatedReport(work, recipe, HostDesignator.Screen));
                }
            },
            cancellationToken).ConfigureAwait(false);
        await NoticeAsync(HostCellDecisionKind.ScreenDesignation, $"ワーク {work}（レシピ {recipe.Value}）", $"{result}：画面からの指定の扱いは {how} です。").ConfigureAwait(false);
        return result;
    }

    /// <summary>
    /// 運転状態を、画面で停止にした（配車は、停止を知らせてこないので、停止を受けた組み立てが伝える）。人が止めたものとして覚える
    /// （上位が止めたあとでも）。スタートから停止に変わったのなら、全体の状態として報告する。
    /// </summary>
    /// <param name="wasRunning">停止にする前に、スタートしていたか。</param>
    public async Task NoticeStoppedOnScreenAsync(bool wasRunning, CancellationToken cancellationToken)
    {
        var hold = HostOperationHold.StoppedByPerson;
        await LockedAsync(
            reports =>
            {
                var before = wasRunning ? HostOperationHold.Running : HostOperationRules.HoldOf(running: false, (HostOperationHold)_lastStop);
                hold = NoteStopped(before, HostStopper.Person, reports);
                return Task.CompletedTask;
            },
            cancellationToken).ConfigureAwait(false);
        await NoticeAsync(HostCellDecisionKind.OperationStop, "画面からの運転の停止", $"停止にしました（{hold}）。").ConfigureAwait(false);
    }

    /// <summary>
    /// 起動したときに、運転状態を停止にした（いつも停止から始める）。画面の操作を通らない停止も、全体の状態として報告する。
    /// 起動のときの停止は、人が止めたものとして扱う（起動したときから、そう覚えている）。
    /// </summary>
    public Task NoticeStoppedOnLaunchAsync(CancellationToken cancellationToken) =>
        LockedAsync(
            reports =>
            {
                _lastStop = (int)HostOperationHold.StoppedByPerson;
                reports.AddRange(_operationReports.OnStoppedOnLaunch());
                return Task.CompletedTask;
            },
            cancellationToken);

    // ---- ローダーの知らせ（組み立てが、ワークの記録に渡したあとで伝える） ----

    /// <summary>
    /// ワークが入庫した（ローダーの「入庫した」を、ワークの記録が受けたあと）。入庫を待って覚えた指定があれば当て、入庫したことを報告する
    /// （指定済みか、指定を待っているか）。当てられなかったら、「指定を断った」と報告して、覚えた指定は使い終わりにする（ワークは、指定を待っている）。
    /// </summary>
    public async Task OnWorkEnteredAsync(LoaderSerialNumber loader, WorkEntryResult entered, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(loader);
        ArgumentNullException.ThrowIfNull(entered);
        WorkId work;
        switch (entered)
        {
            case WorkEntered { Work: var read }:
                work = read;
                break;
            case WorkEnteredTemporarily { Work: var temporary }:
                work = temporary; // 仮の ID で報告する（覚えた指定は、読んだ ID のものなので、当てない）
                break;
            case EntryLoaderUnknown:
                return; // ワークの記録が受け付けなかった（記録がない）
            default:
                throw new ArgumentOutOfRangeException(nameof(entered), entered, "知らない、入庫の結果です。");
        }

        string? why = null;
        await LockedAsync(
            async reports =>
            {
                if (PendingFor(work) is not { } pending)
                {
                    reports.Add(new HostWorkEnteredReport(work, loader, HostEntryDesignation.AwaitingDesignation));
                    return;
                }

                var request = pending.Request;
                switch (await ApplyRememberedAsync(pending, work, cancellationToken).ConfigureAwait(false))
                {
                    case RememberedApplied:
                        reports.Add(new HostWorkEnteredReport(work, loader, HostEntryDesignation.Designated));
                        reports.Add(new HostWorkDesignatedReport(work, request.Recipe, HostDesignator.Host));
                        why = $"入庫したので、覚えていた指定（コマンド {request.Command}、レシピ {request.Recipe.Value}）を当てました。";
                        break;
                    case RememberedKept:
                        why = $"入庫したワークが、もう記録にないので、覚えていた指定（コマンド {request.Command}）は、そのまま覚えておきます。";
                        break;
                    case RememberedRefused { Refusal: var refusal }:
                        reports.Add(new HostWorkEnteredReport(work, loader, HostEntryDesignation.AwaitingDesignation));
                        reports.Add(new HostDesignationRefusedReport(request.Command, work, refusal));
                        why = $"入庫したが、覚えていた指定（コマンド {request.Command}、レシピ {request.Recipe.Value}）を当てられませんでした（{refusal}）。ワークは、指定を待っています。";
                        break;
                    case var unknown:
                        throw new InvalidOperationException($"知らない、覚えた指定を当てた結果です（{unknown}）。");
                }
            },
            cancellationToken).ConfigureAwait(false);
        if (why is not null)
        {
            await NoticeAsync(HostCellDecisionKind.DesignationAtEntry, $"ワーク {work}", why).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 人が、仮の ID を本当の ID に直した（ワークの記録の知らせ）。直したことを報告し、入庫の前に覚えた新しい ID の指定があれば当てる
    /// （入庫したときと同じ扱い：当てたら「指定を受けた」、当てられなければ「指定を断った」と報告し、覚えた指定は使い終わり。2026-12-16）。
    /// 同じ知らせが重なっても、1回だけ扱う。
    /// </summary>
    internal async Task OnWorkTemporaryIdReplacedAsync(WorkTemporaryIdReplaced replaced, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(replaced);
        string? why = null;
        await OnEventAsync(
            replaced.Metadata,
            async reports =>
            {
                reports.Add(new HostWorkRenamedReport(replaced.Temporary, replaced.Actual));
                if (PendingFor(replaced.Actual) is not { } pending)
                {
                    return;
                }

                var request = pending.Request;
                switch (await ApplyRememberedAsync(pending, replaced.Actual, cancellationToken).ConfigureAwait(false))
                {
                    case RememberedApplied:
                        reports.Add(new HostWorkDesignatedReport(replaced.Actual, request.Recipe, HostDesignator.Host));
                        why = $"仮の ID {replaced.Temporary} を {replaced.Actual} に直したので、覚えていた指定（コマンド {request.Command}、レシピ {request.Recipe.Value}）を当てました。";
                        break;
                    case RememberedKept:
                        why = $"ID を直したワークが、もう記録にないので、覚えていた指定（コマンド {request.Command}）は、そのまま覚えておきます。";
                        break;
                    case RememberedRefused { Refusal: var refusal }:
                        reports.Add(new HostDesignationRefusedReport(request.Command, replaced.Actual, refusal));
                        why = $"仮の ID {replaced.Temporary} を {replaced.Actual} に直したが、覚えていた指定（コマンド {request.Command}、レシピ {request.Recipe.Value}）を当てられませんでした（{refusal}）。ワークは、指定を待っています。";
                        break;
                    case var unknown:
                        throw new InvalidOperationException($"知らない、覚えた指定を当てた結果です（{unknown}）。");
                }
            },
            cancellationToken).ConfigureAwait(false);
        if (why is not null)
        {
            await NoticeAsync(HostCellDecisionKind.DesignationAtEntry, $"ワーク {replaced.Actual}", why).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 入庫の前に覚えた指定を、ワークに当てる（ロックの中で）。当てたら「当てた」にし、当てられなければ「入庫のときに断った」にして使い終わりにする。
    /// ワークがもう記録になければ、そのまま覚えておく。
    /// </summary>
    private async Task<RememberedOutcome> ApplyRememberedAsync(HostDesignation pending, WorkId work, CancellationToken cancellationToken)
    {
        var request = pending.Request;
        var result = await _ledger.DesignateAsUpstreamAsync(work, request.Recipe, request.Size, request.Priority, cancellationToken).ConfigureAwait(false);
        switch (result)
        {
            case DesignationResult.Designated:
                await SaveAsync(pending.Close(HostDesignationStatus.Applied, _timeProvider.GetUtcNow()), cancellationToken).ConfigureAwait(false);
                return new RememberedApplied();
            case DesignationResult.WorkNotFound:
                return new RememberedKept();
            default:
                var refusal = HostDesignationRules.RefusalOf(result);
                await SaveAsync(pending.Close(HostDesignationStatus.RefusedAtEntry, _timeProvider.GetUtcNow()), cancellationToken).ConfigureAwait(false);
                return new RememberedRefused(refusal);
        }
    }

    /// <summary>覚えた指定を当てた結果。</summary>
    private abstract record RememberedOutcome;

    /// <summary>当てた。</summary>
    private sealed record RememberedApplied : RememberedOutcome;

    /// <summary>ワークが記録にないので、そのまま覚えておく。</summary>
    private sealed record RememberedKept : RememberedOutcome;

    /// <summary>当てられなかった（使い終わりにした）。</summary>
    private sealed record RememberedRefused(HostDesignationRefusal Refusal) : RememberedOutcome;

    // ---- 配車のイベント（ワークの搬送計画が頼んだ搬送だけ） ----

    internal Task OnTransportCompletedAsync(TransportCompleted completed, CancellationToken cancellationToken) =>
        OnTripEndedAsync(completed.Metadata, completed.Requester, completed.Transport, HostTransportProgress.Completed, cancellationToken);

    internal Task OnTransportCanceledAsync(TransportCanceled canceled, CancellationToken cancellationToken) =>
        OnTripEndedAsync(canceled.Metadata, canceled.Requester, canceled.Transport, HostTransportProgress.Canceled, cancellationToken);

    internal Task OnTransportInterruptedAsync(TransportInterrupted interrupted, CancellationToken cancellationToken) =>
        OnTripEndedAsync(interrupted.Metadata, interrupted.Requester, interrupted.Transport, HostTransportProgress.Interrupted, cancellationToken);

    /// <summary>
    /// 搬送が終わった（終わった、中断した、取りやめた）。積んだと報告した搬送だけを、同じ搬送の番号とワークの ID で報告する
    /// （積む前に終わった搬送は、上位へ何も報告していないので、報告しない）。
    /// </summary>
    private Task OnTripEndedAsync(EventMetadata metadata, string requester, TransportId transport, HostTransportProgress progress, CancellationToken cancellationToken) =>
        requester != WorkTransportRequests.Requester
            ? Task.CompletedTask
            : OnEventAsync(
                metadata,
                reports =>
                {
                    if (_trips.Remove(transport, out var work))
                    {
                        reports.Add(new HostCellTransportReport(transport.Value, work, progress));
                    }

                    return Task.CompletedTask;
                },
                cancellationToken);

    internal Task OnTransferOverdueAsync(TransferOverdue overdue, CancellationToken cancellationToken) =>
        overdue.Requester != WorkTransportRequests.Requester
            ? Task.CompletedTask
            : OnAlarmAsync(
                overdue.Metadata,
                new HostAlarmReport(
                    HostAlarm.TransferOverdue,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"搬送 {overdue.Transport}：{TransferPartnerReference.DisplayName(overdue.Endpoint)} との受け渡し（{(overdue.Side == TransferSide.Load ? "積み込み" : "降ろし")}）が、{overdue.Waited.TotalSeconds:0} 秒を過ぎても終わりません。")),
                cancellationToken);

    /// <summary>
    /// 配車が、運転のスタートを知らせた。スタートを報告する。知らせが届く前に停止になって、もう「スタート → 停止」と報告してあるスタートは、重ねて報告しない。
    /// </summary>
    internal Task OnOperationStartedAsync(OperationStarted started, CancellationToken cancellationToken) =>
        OnEventAsync(
            started.Metadata,
            reports =>
            {
                reports.AddRange(_operationReports.OnStarted());
                return Task.CompletedTask;
            },
            cancellationToken);

    // ---- 交通整理のイベント（AGV の警報。スタンダードと同じ） ----

    internal Task OnAgvFaultedAsync(AgvFaulted faulted, CancellationToken cancellationToken) =>
        OnAlarmAsync(faulted.Metadata, HostEventReports.AgvError(faulted.Agv), cancellationToken);

    internal Task OnAgvStoppedAsync(AgvStopped stopped, CancellationToken cancellationToken) =>
        OnAlarmAsync(stopped.Metadata, HostEventReports.AgvEmergencyStopped(stopped.Agv), cancellationToken);

    internal Task OnAgvContactLostAsync(AgvContactLost lost, CancellationToken cancellationToken) =>
        OnAlarmAsync(lost.Metadata, HostEventReports.AgvContactLost(lost.Agv, lost.LastContactAt), cancellationToken);

    // ---- ワークの管理のイベント ----

    /// <summary>
    /// ワークの所在（装置の上の加工の段階も）が変わった。搬送の様子（積んだ、降ろした）、所在の変化、工程の進み具合、出庫できる、警報を報告する
    /// （<see cref="HostCellReports.OfMove"/>）。
    /// </summary>
    internal Task OnWorkLocationChangedAsync(WorkLocationChanged changed, CancellationToken cancellationToken) =>
        OnEventAsync(
            changed.Metadata,
            reports =>
            {
                if (changed.After is InAgv { LoadedBy: var transport })
                {
                    _trips[transport] = changed.Work;
                }

                // 進み具合は、今の記録から読む（記録から外れていたら、所在の変化と搬送の様子だけを報告する）
                var recipe = _ledger.Works().FirstOrDefault(w => w.Number == changed.Number) is { Stage: var stage }
                    ? HostCellReports.RecipeOf(stage)
                    : HostCellRecipeProgress.NotDesignated;
                reports.AddRange(HostCellReports.OfMove(changed.Work, changed.Before, changed.After, recipe));
                return Task.CompletedTask;
            },
            cancellationToken);

    /// <summary>ワークを記録から外した（ローダーから取り出された、人が取り除いた）。所在の変化（外へ）と、取り出されたことを報告する。</summary>
    internal Task OnWorkRemovedAsync(WorkRemoved removed, CancellationToken cancellationToken) =>
        OnEventAsync(
            removed.Metadata,
            reports =>
            {
                reports.Add(new HostWorkLocationReport(removed.Work, HostWorkPlace.Of(removed.LastLocation), HostWorkPlace.Outside));
                reports.Add(new HostWorkTakenOutReport(removed.Work));
                return Task.CompletedTask;
            },
            cancellationToken);

    internal Task OnWorkTransferNotGrantedAsync(WorkTransferNotGranted notGranted, CancellationToken cancellationToken) =>
        OnAlarmAsync(
            notGranted.Metadata,
            new HostAlarmReport(
                HostAlarm.TransferNotGranted,
                $"搬送 {notGranted.Transport}：ワーク {notGranted.Cargo} の、{TransferPartnerReference.DisplayName(notGranted.Partner)} との受け渡しの許可を出しませんでした（{RefusalText(notGranted.Reason)}）。"),
            cancellationToken);

    internal Task OnWorkTransferGrantFailedAsync(WorkTransferGrantFailed failed, CancellationToken cancellationToken) =>
        OnAlarmAsync(
            failed.Metadata,
            new HostAlarmReport(HostAlarm.TransferGrantFailed, $"搬送 {failed.Transport}：ワーク {failed.Work} の受け渡しの許可を、{failed.Partner} へ送れませんでした（{failed.Error}）。"),
            cancellationToken);

    private static string RefusalText(WorkTransferRefusal reason) => reason switch
    {
        WorkTransferRefusal.RequestUnreadable => "頼みを読めない",
        WorkTransferRefusal.WorkNotFound => "ワークが記録にない",
        WorkTransferRefusal.WorkNotThere => "ワークが、受け渡しの相手のところにない",
        _ => throw new ArgumentOutOfRangeException(nameof(reason), reason, "知らない、許可を出さなかったわけです。"),
    };

    // ---- ここから下は、ロックと後始末 ----

    private Task OnAlarmAsync(EventMetadata metadata, HostAlarmReport alarm, CancellationToken cancellationToken) =>
        OnEventAsync(
            metadata,
            reports =>
            {
                reports.Add(alarm);
                return Task.CompletedTask;
            },
            cancellationToken);

    /// <summary>イベントを扱う。同じイベント（同じ EventId）がもう一度届いたら、何もしない。</summary>
    private Task OnEventAsync(EventMetadata metadata, Func<List<HostReportContent>, Task> handle, CancellationToken cancellationToken) =>
        _lock.OnEventAsync(metadata, handle, cancellationToken);

    /// <summary>停止にしたことを覚える（ロックの中で）。スタートから停止に変わったのなら、全体の状態として報告する。</summary>
    private HostOperationHold NoteStopped(HostOperationHold before, HostStopper by, List<HostReportContent> reports)
    {
        var after = HostOperationRules.AfterStop(before, by);
        _lastStop = (int)after;
        reports.AddRange(_operationReports.OnStopped(wasRunning: before == HostOperationHold.Running)); // 知らせが届く前なら、スタート → 停止の順に
        return after;
    }

    private HostDesignationFacts FactsFor(HostDesignationRequest request) => new(
        _designations.GetValueOrDefault(request.Command),
        _ledger.Works().FirstOrDefault(w => w.Id == request.Work),
        PendingFor(request.Work),
        _settings.DesignationSource(),
        [.. _settings.Recipes().Select(r => r.Id)],
        [.. _settings.Sizes()]);

    /// <summary>そのワークの、入庫を待って覚えている指定（ロックの中で）。</summary>
    private HostDesignation? PendingFor(WorkId work) => _designations.Values.FirstOrDefault(d => d.Pending && d.Request.Work == work);

    /// <summary>まだ入庫していない ID の指定を、覚える（ロックの中で）。</summary>
    private async Task<HostDesignationAccepted> RememberAsync(HostDesignationRequest request, CancellationToken cancellationToken)
    {
        var remembered = new HostDesignation(request, HostDesignationState.AwaitingEntry, HostDesignationStatus.AwaitingEntry, _timeProvider.GetUtcNow());
        await SaveAsync(remembered, cancellationToken).ConfigureAwait(false);
        return remembered.Answer;
    }

    /// <summary>
    /// 使い終えてから決めた期間（<see cref="HostProgressRules.EndedRetention"/>）がたった指定の覚えを消す（ロックの中で）。DB から消してから、手元から消す。
    /// 入庫を待っている指定は消さない。消したあとに同じコマンド ID が届いたら、新しい指定として判断する（docs/domain/host-link.md）。
    /// </summary>
    private async Task ForgetUsedAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var forgettable = _designations.Values.Where(d => HostProgressRules.IsForgettable(!d.Pending, d.StatusAt, now)).Select(d => d.Request.Command).ToArray();
        if (forgettable.Length == 0)
        {
            return;
        }

        await _repository.DeleteAsync(forgettable, cancellationToken).ConfigureAwait(false);
        foreach (var id in forgettable)
        {
            _designations.Remove(id);
        }
    }

    /// <summary>指定の覚えを、残してから、メモリーに入れる（ロックの中で）。</summary>
    private async Task SaveAsync(HostDesignation designation, CancellationToken cancellationToken)
    {
        await _repository.SaveAsync(designation, cancellationToken).ConfigureAwait(false);
        _designations[designation.Request.Command] = designation;
        RefreshPending();
    }

    private void RefreshPending() =>
        _pendingSnapshot = [.. _designations.Values.Where(d => d.Pending).OrderBy(d => d.ReceivedAt).ThenBy(d => d.Request.Command.Value, StringComparer.Ordinal)];

    private static string AnswerText(HostDesignationAnswer answer) => answer switch
    {
        HostDesignationAccepted { State: var state } => $"受けた（{state}）",
        HostDesignationRefused { Reason: var reason } => $"断った（{reason}）",
        _ => throw new ArgumentOutOfRangeException(nameof(answer), answer, "知らない、指定への答えです。"),
    };

    /// <summary>判断のわけを、イベントで知らせる（組み立てが、ログに残す。ロックの外で）。</summary>
    private Task NoticeAsync(HostCellDecisionKind kind, string subject, string why) =>
        _publisher.PublishAsync(new HostCellDecided(EventMetadata.CreateRoot("host-cell", _timeProvider), kind, subject, why), CancellationToken.None);

    /// <summary>ロックを取る、ただ1つの包み（<see cref="HostLinkLock"/>。中で決めた報告を、ロックを持ったまま帳面に足す）。</summary>
    private Task LockedAsync(Func<List<HostReportContent>, Task> action, CancellationToken cancellationToken) => _lock.LockedAsync(action, cancellationToken);
}
