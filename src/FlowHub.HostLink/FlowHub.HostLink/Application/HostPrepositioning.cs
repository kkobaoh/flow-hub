using System.Globalization;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.HostLink.Contracts;
using FlowHub.HostLink.Domain;
using FlowHub.Works.Contracts;

namespace FlowHub.HostLink.Application;

/// <summary>加工の時間と、取りに来るまで待った時間の実績を残す先（コネクテッド）。</summary>
internal interface IHostProcessRepository
{
    /// <summary>残してある実績を読む。待った時間は、<paramref name="waitsSince"/> からあとに積み終えたものと、装置ごとの直近の1件。</summary>
    Task<HostProcessRecords> LoadAsync(DateTimeOffset waitsSince, CancellationToken cancellationToken);

    /// <summary>その装置の、加工の時間の実績を、丸ごと入れ替える（直近の数回だけを残す）。</summary>
    Task SaveRunsAsync(DeviceSerialNumber device, IReadOnlyList<HostProcessRun> runs, CancellationToken cancellationToken);

    /// <summary>待った時間の実績を足し、<paramref name="purgeBefore"/> より前に積み終えた記録を消す。</summary>
    Task AddWaitAsync(HostPickupWait wait, DateTimeOffset purgeBefore, CancellationToken cancellationToken);
}

/// <summary>上位との連携の窓口（ワーク）の保存先の組（受けた頼み、装置とローダーの知らせの覚え、時間の実績。報告の帳面は、窓口で分け合うので、ここには入れない）。</summary>
internal sealed record HostLinkStores(IHostCommandRepository Commands, IHostEquipmentRepository Heard, IHostProcessRepository Processes);

/// <summary>残してあった実績。</summary>
internal sealed record HostProcessRecords(IReadOnlyList<HostProcessRun> Runs, IReadOnlyList<HostPickupWait> Waits)
{
    public static HostProcessRecords Empty { get; } = new([], []);
}

/// <summary>
/// コネクテッドの先回り（docs/domain/host-link.md「コネクテッドの中身」の「先回り」）と、時間の実績。装置ごとの加工の時間の実績から、加工が終わる時刻を見積もり、
/// 見込みの時刻から AGV が動く時間ぶん前に、配車へ「寄せておいて」と頼む。その装置から積む頼みが来たら役目を終え、見込みの時刻を決まった時間過ぎても
/// 来なければ、やめる。判断は Domain（<see cref="HostPrepositionRules"/>、<see cref="HostProcessBook"/>）。ここは、覚えを進めて、決めたことを実行する。
/// </summary>
/// <remarks>
/// <para>ロックは持たない。上位との連携の窓口（<see cref="HostWorkLinkService"/>）のロックの中から呼ぶ。配車を呼ぶ（この窓口 → 配車の順）。</para>
/// <para>
/// 先回りで動かすのは空の AGV だけ（配車の寄せておく頼み）。積み込みは、上位の頼みが来てから。装置には指示を出さない。
/// 先回りの予定はメモリーにだけ持ち、再起動したら残らない（やり直さない）。実績は、残してから覚える。
/// </para>
/// </remarks>
/// <param name="isRunning">運転状態がスタートか。</param>
/// <param name="pickupRequested">その装置から積む上位の頼みが、もうあるか（待たせているものも）。</param>
/// <param name="orderFor">その装置の受け渡しパネルの近くへ寄せる、配車への頼み（受け渡しパネルか、積むキャリアの種類が決まらなければ null）。</param>
internal sealed class HostPrepositioning(
    IHostProcessRepository repository,
    IAgvApproaches approaches,
    IEventPublisher publisher,
    TimeProvider timeProvider,
    HostPrepositionSettings settings,
    Func<bool> isRunning,
    Func<DeviceSerialNumber, bool> pickupRequested,
    Func<DeviceSerialNumber, ApproachOrder?> orderFor)
{
    /// <summary>まとめに要る、待った時間の実績をメモリーに持つ長さ（今日のぶんに足りればよい）。</summary>
    private static readonly TimeSpan WaitsInMemory = TimeSpan.FromDays(2);

    private readonly Dictionary<DeviceSerialNumber, HostPrepositionPlan> _plans = [];

    /// <summary>もう先回りを予定した（終えた）加工。同じ加工に、2度は先回りしない。</summary>
    private readonly HashSet<(DeviceSerialNumber Device, WorkId Work)> _planned = [];

    /// <summary>
    /// 先回りを、やり直さないわけでやめた加工（運転の停止、どかされた、寄せる先を選べない、寄せておく頼みに失敗した。停止のあいだに始まった加工も）。
    /// 「加工が終わった」の知らせが来ても、寄せない。
    /// </summary>
    private readonly HashSet<(DeviceSerialNumber Device, WorkId Work)> _barred = [];

    /// <summary>寄せられる AGV がいないと、もう知らせた装置（同じわけを、見直すたびにログへ出さない）。</summary>
    private readonly HashSet<DeviceSerialNumber> _waitingNoticed = [];

    private HostProcessBook _book = new([], []);

    /// <summary>見える化に出す形の写し（ロックを取らずに読む）。</summary>
    private volatile TimingSnapshot _snapshot = new([], new Dictionary<DeviceSerialNumber, IReadOnlyList<HostPickupWait>>(), []);

    /// <summary>残してある実績を読む（起動のとき）。先回りの予定と、加工の様子は、残っていない。</summary>
    public async Task LoadAsync(CancellationToken cancellationToken)
    {
        var records = await repository.LoadAsync(timeProvider.GetUtcNow() - WaitsInMemory, cancellationToken).ConfigureAwait(false);
        _book = new HostProcessBook(records.Runs, records.Waits);
        Refresh();
    }

    /// <summary>見える化に出す、装置ごとの加工が終わる見込みと待ち時間の実績、先回りで寄せている AGV（ロックを取らずに読める）。</summary>
    public HostTimingWatch Watch(IReadOnlyList<DeviceSerialNumber> devices)
    {
        var snapshot = _snapshot;
        var dayStart = HostProcessRules.DayStart(timeProvider.GetUtcNow(), timeProvider.LocalTimeZone);
        return new HostTimingWatch(
            devices.Select(device => new HostDeviceTiming(
                device,
                snapshot.Forecasts.FirstOrDefault(f => f.Device == device) is { } forecast ? HostFinishForecast.Expected(forecast.Work, forecast.ExpectedAt) : HostFinishForecast.None,
                HostProcessRules.Summarize(snapshot.Waits.GetValueOrDefault(device, []), dayStart))),
            snapshot.Prepositions);
    }

    /// <summary>
    /// AGV が、装置にワークを降ろし終えた（加工の始まり）。実績が足りていれば、終わる時刻を見積もって、先回りを予定する（1つの装置に1つ）。
    /// </summary>
    public async Task OnUnloadedAsync(DeviceSerialNumber device, WorkId work, DateTimeOffset at)
    {
        _planned.Remove((device, work));
        _barred.Remove((device, work));
        if (!isRunning())
        {
            _barred.Add((device, work)); // 停止のあいだに始まった加工には、先回りしない（「加工が終わった」が来ても）
        }

        switch (_book.Begin(device, work, at))
        {
            case HostProcessEstimate.NotEnough { Runs: var runs }:
                await NoticeAsync(
                    device,
                    work,
                    HostPrepositionStep.NotPlanned,
                    $"加工の時間の実績が {runs} 回で、{HostProcessRules.RunsNeeded} 回に足りないので、終わる時刻を見積もりません（「加工が終わった」の知らせが来たら、寄せます）。").ConfigureAwait(false);
                break;
            case HostProcessEstimate.Typical:
                await PlanNextAsync(device).ConfigureAwait(false);
                break;
            case var unknown:
                throw new InvalidOperationException($"知らない、加工の時間の見積もりです（{unknown}）。");
        }
    }

    /// <summary>
    /// 「加工が終わった」を、初めて受けた。始まりを知っていれば、実績に数えて残す。
    /// その装置から積む上位の頼みがまだなく、先回りの AGV もいなければ、その場で寄せることにする（見込みより早く終わって、まだ寄せていなかったとき。
    /// 実績が足りなくて見積もれない装置）。そのワークのために、もう寄せていれば、先回りのもとを「加工が終わった」の知らせに替える
    /// （やめる時刻を、加工が終わった時刻から数え直す）。寄せるのは、このあとの見直し（<see cref="ReviewAsync(CancellationToken)"/>）。
    /// </summary>
    public async Task OnFinishedAsync(DeviceSerialNumber device, WorkId work, DateTimeOffset at, CancellationToken cancellationToken)
    {
        if (_book.Finish(device, work, at) is HostProcessEnd.Measured { Kept: var kept })
        {
            await repository.SaveRunsAsync(device, kept, cancellationToken).ConfigureAwait(false);
        }

        var current = _plans.GetValueOrDefault(device);
        var decision = HostPrepositionRules.DecideOnFinished(new HostFinishedFacts(
            pickupRequested(device), isRunning(), ApproachFor(current, work), _barred.Contains((device, work))));
        switch (decision)
        {
            case HostFinishedDecision.Approach { Why: var why }:
                if (current is not null && current.Work != work)
                {
                    _planned.Remove((device, current.Work)); // まだ寄せていなかった、ほかのワークの予定は、あとで立て直す
                }

                _plans[device] = new HostPrepositionPlan(device, work, HostPrepositionBasis.Finished(at), new HostPrepositionStage.Waiting(at));
                _planned.Add((device, work));
                _waitingNoticed.Remove(device);
                await NoticeAsync(device, work, HostPrepositionStep.Planned, why).ConfigureAwait(false);
                break;
            case HostFinishedDecision.Recount { Why: var why } when current is not null:
                // 寄せた AGV は、そのまま。やめる時刻は、次の見直し（このあと、ロックを取る入り口の後始末）で、加工が終わった時刻から数える
                _plans[device] = current with { Basis = HostPrepositionBasis.Finished(at) };
                await NoticeAsync(device, work, HostPrepositionStep.NotPlanned, why).ConfigureAwait(false);
                break;
            case HostFinishedDecision.Leave { Why: var why }:
                await NoticeAsync(device, work, HostPrepositionStep.NotPlanned, why).ConfigureAwait(false);
                break;
            default:
                throw new InvalidOperationException($"知らない、「加工が終わった」を受けたときの判断です（{decision}）。");
        }
    }

    /// <summary>その装置の先回りの予定が、もう寄せているか。寄せているなら、加工が終わったワークのためか。</summary>
    private static HostFinishedApproach ApproachFor(HostPrepositionPlan? current, WorkId finished) => current switch
    {
        { Stage: HostPrepositionStage.Approaching } when current.Work == finished => HostFinishedApproach.ForThisWork,
        { Stage: HostPrepositionStage.Approaching } => HostFinishedApproach.ForOtherWork,
        _ => HostFinishedApproach.None,
    };

    /// <summary>
    /// ワークが装置を離れた。AGV が積み終えたのなら、「加工が終わった」からの待ち時間を実績に数えて残す。ほかの手段（手直し、取り除いた）なら、数えない。
    /// そのワークの先回りが残っていれば、やめる。
    /// </summary>
    /// <param name="loadedByAgv">AGV が積み終えたか。</param>
    public async Task OnLeftAsync(DeviceSerialNumber device, WorkId work, DateTimeOffset at, bool loadedByAgv, CancellationToken cancellationToken)
    {
        if (loadedByAgv)
        {
            if (_book.PickUp(device, work, at) is HostPickup.Waited { Wait: var wait })
            {
                await repository.AddWaitAsync(wait, at - settings.PickupWaitRetention, cancellationToken).ConfigureAwait(false);
                _book.Prune(at - WaitsInMemory);
            }
        }
        else
        {
            _book.Forget(device, work);
        }

        _planned.Remove((device, work));
        _barred.Remove((device, work));
        if (_plans.TryGetValue(device, out var plan) && plan.Work == work)
        {
            await EndAsync(plan, HostPrepositionEndReason.WorkGone, "ワークが装置を離れたので、先回りをやめます。", cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 配車の寄せておく頼みが、配車の側のわけで終わった。搬送に譲った・充電・AGV を使えなくなったのなら、まだ寄せていない予定に戻す（見込みの時刻までは、寄せ直す）。
    /// 運転の停止と、寄せた先からどかされたときは、先回りをやめる。
    /// </summary>
    public async Task OnApproachEndedAsync(ApproachEnded ended, CancellationToken cancellationToken)
    {
        if (_plans.Values.FirstOrDefault(p => p.Stage is HostPrepositionStage.Approaching { Approach: var approach } && approach == ended.Approach) is not { } plan)
        {
            return; // もう終えた先回り
        }

        var now = timeProvider.GetUtcNow();
        switch (ended.Reason)
        {
            case ApproachEndReason.TakenByTransport:
                await BackToWaitingAsync(plan, now, $"寄せた {ended.Agv} に、搬送が割り当てられました（先回りは、搬送に譲ります）。").ConfigureAwait(false);
                break;
            case ApproachEndReason.Charging:
                await BackToWaitingAsync(plan, now, $"寄せた {ended.Agv} に、充電が要るようになりました。").ConfigureAwait(false);
                break;
            case ApproachEndReason.AgvUnavailable:
                await BackToWaitingAsync(plan, now, $"寄せた {ended.Agv} を、使えなくなりました（異常、オートでなくなった、登録から外した）。").ConfigureAwait(false);
                break;
            case ApproachEndReason.OperationStopped:
                await EndAsync(plan with { Stage = new HostPrepositionStage.Waiting(now) }, HostPrepositionEndReason.OperationStopped, "運転状態が停止になったので、先回りをやめます（スタートしても、やり直しません）。", cancellationToken).ConfigureAwait(false);
                break;
            case ApproachEndReason.Displaced:
                await EndAsync(plan with { Stage = new HostPrepositionStage.Waiting(now) }, HostPrepositionEndReason.Displaced, $"寄せた {ended.Agv} が、通り道を塞いでどかされたので、先回りをやめます（寄せ直しません）。", cancellationToken).ConfigureAwait(false);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(ended), ended.Reason, "知らない、寄せておく頼みが終わったわけです。");
        }
    }

    /// <summary>
    /// 先回りの予定を見直す（ロックを取る入り口の後始末で、毎回呼ぶ）：寄せ始める、待つ、やめる。次に見直す時刻を返す（予定がなければ null）。
    /// 見直しの途中で失敗した予定は、やめる（寄せたかどうかがわからないので、寄せ直さない。配車の寄せは、搬送が来るか運転を停止するまで残ることがある）。
    /// </summary>
    public async Task<DateTimeOffset?> ReviewAsync(CancellationToken cancellationToken)
    {
        foreach (var device in _plans.Keys.ToArray())
        {
            try
            {
                await ReviewAsync(device, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                if (_plans.Remove(device, out var failed))
                {
                    _planned.Add((failed.Device, failed.Work));
                    _barred.Add((failed.Device, failed.Work));
                    await NoticeAsync(failed.Device, failed.Work, HostPrepositionStep.Ended, $"先回りの見直しに失敗したので、先回りをやめます（{exception.Message}）。").ConfigureAwait(false);
                }
            }
        }

        Refresh();
        return _plans.Count == 0
            ? null
            : _plans.Values.Min(plan => plan.Stage switch
            {
                HostPrepositionStage.Waiting { NextCheckAt: var next } => next,
                HostPrepositionStage.Approaching => HostPrepositionRules.GiveUpAt(plan.Basis, settings.GiveUpAfter),
                var unknown => throw new InvalidOperationException($"知らない、先回りの段階です（{unknown}）。"),
            });
    }

    private async Task ReviewAsync(DeviceSerialNumber device, CancellationToken cancellationToken)
    {
        var plan = _plans[device];
        var now = timeProvider.GetUtcNow();
        var order = orderFor(device);
        var decision = Decide(plan, now, HostApproachTravel.NotAsked);
        if (decision is HostPrepositionDecision.AskTravel)
        {
            var travel = order is null
                ? HostApproachTravel.NoSpot
                : TravelOf(await approaches.EstimateApproachAsync(order, cancellationToken).ConfigureAwait(false));
            decision = Decide(plan, now, travel);
        }

        switch (decision)
        {
            case HostPrepositionDecision.End { Reason: var reason, Why: var why }:
                await EndAsync(plan, reason, why, cancellationToken).ConfigureAwait(false);
                break;
            case HostPrepositionDecision.Hold { Until: var until, Why: var why, WaitingForAgv: var waitingForAgv }:
                if (plan.Stage is HostPrepositionStage.Waiting)
                {
                    _plans[device] = plan with { Stage = new HostPrepositionStage.Waiting(until) };
                    if (waitingForAgv && _waitingNoticed.Add(device))
                    {
                        await NoticeAsync(device, plan.Work, HostPrepositionStep.Waiting, why).ConfigureAwait(false);
                    }
                }

                break;
            case HostPrepositionDecision.Approach { Why: var why }:
                await ApproachAsync(plan, order ?? throw new InvalidOperationException($"装置 {device} の近くへ寄せる頼みを作れません。"), now, why, cancellationToken).ConfigureAwait(false);
                break;
            default:
                throw new InvalidOperationException($"知らない、先回りの判断です（{decision}）。");
        }
    }

    private HostPrepositionDecision Decide(HostPrepositionPlan plan, DateTimeOffset now, HostApproachTravel travel) =>
        HostPrepositionRules.Decide(new HostPrepositionFacts(
            now,
            plan.Basis,
            settings.GiveUpAfter,
            settings.RetryInterval,
            plan.Stage is HostPrepositionStage.Approaching,
            plan.Stage is HostPrepositionStage.Waiting { NextCheckAt: var next } ? next : now,
            pickupRequested(plan.Device),
            isRunning(),
            travel));

    /// <summary>配車へ、寄せておく頼みを出す。寄せなかったら、まだ寄せていない予定のまま、次に見直す（運転が停止・寄せる先がないなら、やめる）。</summary>
    private async Task ApproachAsync(HostPrepositionPlan plan, ApproachOrder order, DateTimeOffset now, string why, CancellationToken cancellationToken)
    {
        switch (await approaches.RequestApproachAsync(order, cancellationToken).ConfigureAwait(false))
        {
            case ApproachStarted { Approach: var approach, Agv: var agv, Spot: var spot, Detail: var detail }:
                _plans[plan.Device] = plan with { Stage = new HostPrepositionStage.Approaching(approach, agv) };
                _waitingNoticed.Remove(plan.Device);
                await NoticeAsync(plan.Device, plan.Work, HostPrepositionStep.Approaching, $"{why}{agv} を {spot} へ寄せます（{detail}）").ConfigureAwait(false);
                break;
            case ApproachNotStarted { Reason: ApproachRefusal.NoFreeAgv, Detail: var detail }:
                // 寄せ始められる時刻（見込みの時刻か、やめる時刻）より先へは延ばさない
                var retryAt = now + settings.RetryInterval;
                var limit = HostPrepositionRules.ApproachLimit(plan.Basis, settings.GiveUpAfter);
                _plans[plan.Device] = plan with { Stage = new HostPrepositionStage.Waiting(retryAt <= limit ? retryAt : limit) };
                if (_waitingNoticed.Add(plan.Device))
                {
                    await NoticeAsync(plan.Device, plan.Work, HostPrepositionStep.Waiting, $"寄せられる空の AGV がいないので、寄せません（寄せ始められる時刻までは、見直します。{detail}）").ConfigureAwait(false);
                }

                break;
            case ApproachNotStarted { Reason: ApproachRefusal.OperationStopped, Detail: var detail }:
                await EndAsync(plan, HostPrepositionEndReason.OperationStopped, detail, cancellationToken).ConfigureAwait(false);
                break;
            case ApproachNotStarted { Reason: ApproachRefusal.NoSpot, Detail: var detail }:
                await EndAsync(plan, HostPrepositionEndReason.NoSpot, detail, cancellationToken).ConfigureAwait(false);
                break;
            case var unknown:
                throw new InvalidOperationException($"知らない、寄せておく頼みへの答えです（{unknown}）。");
        }
    }

    /// <summary>寄せていた AGV を使えなくなったので、まだ寄せていない予定に戻す（すぐ見直す）。</summary>
    private async Task BackToWaitingAsync(HostPrepositionPlan plan, DateTimeOffset now, string why)
    {
        _plans[plan.Device] = plan with { Stage = new HostPrepositionStage.Waiting(now) };
        _waitingNoticed.Remove(plan.Device);
        await NoticeAsync(plan.Device, plan.Work, HostPrepositionStep.Waiting, why).ConfigureAwait(false);
    }

    /// <summary>
    /// 先回りを終える：寄せていれば、配車の寄せておく頼みを取りやめる（AGV は、ふつうの空きに戻る）。同じ加工には、もう先回りしない。
    /// その装置に、ほかの加工中のワークの見込みがあれば、次の先回りを予定する。
    /// </summary>
    private async Task EndAsync(HostPrepositionPlan plan, HostPrepositionEndReason reason, string why, CancellationToken cancellationToken)
    {
        _plans.Remove(plan.Device);
        _waitingNoticed.Remove(plan.Device);
        _planned.Add((plan.Device, plan.Work));
        if (reason is HostPrepositionEndReason.OperationStopped or HostPrepositionEndReason.Displaced or HostPrepositionEndReason.NoSpot)
        {
            _barred.Add((plan.Device, plan.Work)); // 「加工が終わった」が来ても、やり直さない
        }

        if (plan.Stage is HostPrepositionStage.Approaching { Approach: var approach })
        {
            await approaches.CancelApproachAsync(approach, cancellationToken).ConfigureAwait(false);
        }

        await NoticeAsync(plan.Device, plan.Work, HostPrepositionStep.Ended, $"{why}（{reason}）").ConfigureAwait(false);
        await PlanNextAsync(plan.Device).ConfigureAwait(false);
    }

    /// <summary>その装置に先回りの予定がなければ、加工中のワークのうち、終わる見込みが一番早く、まだ先回りしていないものに、予定を立てる。</summary>
    private async Task PlanNextAsync(DeviceSerialNumber device)
    {
        if (_plans.ContainsKey(device) || _book.Forecasts().FirstOrDefault(f => f.Device == device && !_planned.Contains((f.Device, f.Work))) is not { } forecast)
        {
            return;
        }

        _plans[device] = new HostPrepositionPlan(device, forecast.Work, HostPrepositionBasis.Forecast(forecast.ExpectedAt), new HostPrepositionStage.Waiting(timeProvider.GetUtcNow()));
        _planned.Add((device, forecast.Work));
        var typical = forecast.ExpectedAt - forecast.StartedAt;
        await NoticeAsync(
            device,
            forecast.Work,
            HostPrepositionStep.Planned,
            string.Create(
                CultureInfo.InvariantCulture,
                $"加工の時間の実績（直近 {_book.RunsOf(device).Count} 回）の真ん中の値は {typical.TotalSeconds:0} 秒なので、加工が終わる見込みは {forecast.ExpectedAt.ToUniversalTime():yyyy-MM-dd HH:mm:ss} UTC です。その前に、空の AGV を寄せます。")).ConfigureAwait(false);
    }

    private static HostApproachTravel TravelOf(ApproachEstimate estimate) => estimate switch
    {
        ApproachTravelTime { Duration: var duration } => HostApproachTravel.Takes(duration),
        ApproachUnavailable { Reason: ApproachRefusal.NoSpot } => HostApproachTravel.NoSpot,

        // 運転が停止なら、判断の側が、停止を見てやめる。ここでは「寄せられる AGV がいない」と同じに、寄せない
        ApproachUnavailable { Reason: ApproachRefusal.NoFreeAgv or ApproachRefusal.OperationStopped } => HostApproachTravel.NoAgv,
        var unknown => throw new ArgumentOutOfRangeException(nameof(estimate), unknown, "知らない、寄せるのにかかる時間の見積もりです。"),
    };

    private Task NoticeAsync(DeviceSerialNumber device, WorkId work, HostPrepositionStep step, string detail) =>
        publisher.PublishAsync(
            new HostPrepositionChanged(EventMetadata.CreateRoot(CorrelationIds.Of("host-preposition", device.Value), timeProvider), device, work, step, detail), CancellationToken.None);

    /// <summary>見える化に出す形の写しを、今の覚えから作り直す。</summary>
    private void Refresh() =>
        _snapshot = new TimingSnapshot(
            _book.Forecasts(),
            _book.Waits(),
            [
                .. _plans.Values
                    .Where(plan => plan.Stage is HostPrepositionStage.Approaching)
                    .Select(plan => new HostPrepositionedAgv(plan.Device, ((HostPrepositionStage.Approaching)plan.Stage).Agv, plan.Work, plan.Basis)),
            ]);

    private sealed record TimingSnapshot(
        IReadOnlyList<HostProcessForecast> Forecasts,
        IReadOnlyDictionary<DeviceSerialNumber, IReadOnlyList<HostPickupWait>> Waits,
        IReadOnlyList<HostPrepositionedAgv> Prepositions);
}
