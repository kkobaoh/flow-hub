using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Map.Contracts;
using FlowHub.Routing.Contracts;
using FlowHub.Traffic.Contracts;
using FlowHub.Traffic.Domain;

namespace FlowHub.Traffic.Application;

/// <summary>
/// 待ちの輪の見張り（docs/domain/traffic.md「保険：デッドロックを検出して解消する」）。後始末のたびに待ちの輪を探し、決まった時間続いたら、
/// 知らせて計画を立て直し、それでも残っていたら1台を待機パネルへ逃がす。
/// </summary>
/// <remarks>
/// 交通整理の窓口（<see cref="TrafficService"/>）の協力者で、窓口のロックの中でだけ呼ぶ。輪の見つけ方と、どの AGV をどこへ逃がすかの判断は、
/// Domain の <see cref="WaitCycles"/> と <see cref="Escapes"/> が受け持つ。特定の AGV のものではない知らせ（待ちの輪、逃がせない）は、
/// ここで覚えておき、窓口の後始末が <see cref="PendingEvents"/> を公開してから <see cref="ClearEvents"/> で忘れさせる。
/// </remarks>
internal sealed class WaitCycleWatch(
    IReadOnlyDictionary<AgvSerialNumber, AgvEntry> agvs,
    PanelReservations reservations,
    TrafficMap map,
    FleetPlanning fleet,
    IRoutePlanner routePlanner,
    TrafficPlanningOptions options,
    TimeProvider timeProvider,
    TrafficTimers timers) : IDisposable
{
    /// <summary>待ちの輪を見張っている段階。</summary>
    private WaitCycleStage _stage = WaitCycleStage.None;

    /// <summary>待ちの輪が続いたかを確かめるタイマー。</summary>
    private ITimer? _timer;

    /// <summary>最後にかけたタイマーの番号（失敗した処理が、次のタイマーをかけたかを見分ける）。</summary>
    private long _timerNumber;

    /// <summary>特定の AGV のものではないイベント（待ちの輪など）。後始末で公開する。</summary>
    private readonly List<IIntegrationEvent> _pendingEvents = [];

    public void Dispose() => _timer?.Dispose();

    /// <summary>覚えている知らせ（後始末で公開する）。</summary>
    public IReadOnlyList<IIntegrationEvent> PendingEvents => _pendingEvents.AsReadOnly();

    /// <summary>覚えている知らせを忘れる（後始末で、すべて公開したあとに呼ぶ）。</summary>
    public void ClearEvents() => _pendingEvents.Clear();

    /// <summary>
    /// 後始末のたびに、待ちの輪を探す。輪を見つけたら見張りを始め、なくなったら見張りをやめる（ロックの中で呼ぶ）。
    /// </summary>
    public void Watch()
    {
        if (WaitCycles.Find(WaitGraph()).Count == 0)
        {
            _stage = WaitCycleStage.None;
            StopTimer();
            return;
        }

        if (_stage == WaitCycleStage.None)
        {
            _stage = WaitCycleStage.Watching;
            StartTimer();
        }
    }

    /// <summary>待ちのグラフ（ロックの中で呼ぶ）。</summary>
    private Dictionary<AgvSerialNumber, IReadOnlyCollection<AgvSerialNumber>> WaitGraph() => WaitGraphs.Of(agvs.Values, reservations, fleet.PassingGate);

    private void StartTimer() => Arm("待ちの輪が続いたときの見張り", OnTimer);

    /// <summary>
    /// 決まった間隔（<see cref="TrafficPlanningOptions.WaitCycleDelay"/>）のあとに <paramref name="work"/> を行うタイマーをかける（前のタイマーは捨てる）。
    /// その処理（後始末を含む）が失敗して、見張りのタイマーがかかっていなければ（見張りが止まったら）、決まった間隔のあとにもう一度確かめる。
    /// </summary>
    /// <remarks>
    /// 捨てる前に動き始めていた古いタイマー（ロックを待っていたもの）は、番号で見分けて何もしない（2026-12-10 に決定。配車の受け渡しのタイマーと同じ扱い）。
    /// </remarks>
    private void Arm(string name, Func<TimerFollowUp> work)
    {
        _timer?.Dispose();
        var number = ++_timerNumber;
        _timer = timers.Start(name, options.WaitCycleDelay, () => number == _timerNumber ? work() : TimerFollowUp.Nothing, afterFailure: () => RecheckIfStopped(number));
    }

    /// <summary>見張りのタイマーを捨てる。番号も進め、捨てる前に動き始めていたタイマーが来ても何もしないようにする。</summary>
    private void StopTimer()
    {
        _timer?.Dispose();
        _timer = null;
        _timerNumber++;
    }

    /// <summary>
    /// 番号 <paramref name="number"/> のタイマーの処理が失敗した（ロックの中で）。その処理が次のタイマーをかけていない（見張りが止まった）か、
    /// 見張りのタイマーがないなら、決まった間隔のあとにもう一度確かめる。失敗した処理そのものは、やり直さない。
    /// </summary>
    private void RecheckIfStopped(long number)
    {
        if (_timer is null || _timerNumber == number)
        {
            Arm("待ちの輪の見張りの確かめ直し", Recheck);
        }
    }

    /// <summary>
    /// 失敗で止まった見張りを、もう一度確かめる（タイマーから、ロックの中で）。輪が続いていれば、今の段階のまま見張りを続け（次の段階へは、決まった間隔のあとに進む）、
    /// 輪が解けていれば見張りをやめる。見張りの段階が「輪はない」なら、輪を探すところから始める。
    /// </summary>
    private TimerFollowUp Recheck()
    {
        if (_stage != WaitCycleStage.None && WaitCycles.Find(WaitGraph()).Count > 0)
        {
            StartTimer();
        }
        else
        {
            Watch();
        }

        return TimerFollowUp.Complete;
    }

    /// <summary>
    /// 待ちの輪が決まった時間続いた（タイマーから、ロックの中で）。初めは知らせて計画を立て直し、立て直しても残っていたら1台を待機パネルへ逃がす。
    /// 逃がせなければ、最初の1回だけ知らせ、決まった時間ごとに立て直しと逃がすことを試し直す。
    /// </summary>
    private TimerFollowUp OnTimer()
    {
        var cycle = WaitCycles.Find(WaitGraph());
        switch (_stage)
        {
            case WaitCycleStage.None:
                break; // 見張りをやめたあとに、タイマーが来た
            case WaitCycleStage.Watching when cycle.Count > 0:
                _pendingEvents.Add(new WaitCycleDetected(EventMetadata.CreateRoot("wait-cycle", timeProvider), cycle));
                fleet.ReplanAll();
                _stage = WaitCycleStage.Replanned;
                StartTimer();
                break;
            case WaitCycleStage.Replanned or WaitCycleStage.Stuck when cycle.Count > 0 && !fleet.EvacuationEnabled:
                StartTimer(); // 運転状態が停止のあいだは逃がさない。スタートのあとに試し直す
                break;
            case WaitCycleStage.Replanned or WaitCycleStage.Stuck when cycle.Count > 0:
                if (_stage == WaitCycleStage.Stuck)
                {
                    fleet.ReplanAll(); // 試し直すたびに、まず立て直す
                    cycle = WaitCycles.Find(WaitGraph());
                }

                if (cycle.Count > 0)
                {
                    TryEscape(cycle);
                }

                break;
            case WaitCycleStage.Watching or WaitCycleStage.Replanned or WaitCycleStage.Stuck:
                break; // 輪が解けていた（後始末で見張りをやめる）
            default:
                throw new InvalidOperationException($"想定していない見張りの段階です：{_stage}");
        }

        return TimerFollowUp.CompleteAndDispatch;
    }

    /// <summary>
    /// 輪の中の1台を、逃がす先までのパネルをすべて予約できる、一番近い空きの待機パネルへ逃がす（ロックの中で呼ぶ）。
    /// 逃がせたら見張りを始めからにし、逃がせなければ最初の1回だけ知らせて、決まった時間ごとに試し直す。
    /// </summary>
    private void TryEscape(IReadOnlyList<AgvSerialNumber> cycle)
    {
        var routes = new Dictionary<(AgvSerialNumber, PanelId), IReadOnlyList<TravelSection>>();
        var candidates = cycle.Select(id =>
        {
            var entry = Entry(id);
            var escapeOptions = new List<EscapeOption>();
            foreach (var standby in FreeStandbyPanels())
            {
                if (EscapeRoute(entry, standby) is { } route)
                {
                    routes[(id, standby)] = route.Sections;
                    escapeOptions.Add(new EscapeOption(standby, route.Cost));
                }
            }

            return new EscapeCandidate(id, entry.NeededBy, escapeOptions) { Escapes = entry.Escapes };
        }).ToArray();

        switch (Escapes.Choose(candidates))
        {
            case Escape escape:
                var entry = Entry(escape.Agv);
                var sections = routes[(escape.Agv, escape.Standby)];
                if (!reservations.TryReserve(escape.Agv, sections.SelectMany(s => s.Panels)).Succeeded)
                {
                    throw new InvalidOperationException($"{escape.Agv} の逃がす先までの予約が、確かめたのに取れませんでした。");
                }

                entry.StartEscape(escape.Standby);
                entry.Travel.SetRoute(sections);
                entry.PendingEvents.Add(metadata => new AgvEscaped(metadata, escape.Agv, escape.Standby, escape.Reason));
                _stage = WaitCycleStage.None;
                StopTimer();
                break;
            case NoEscape:
                if (_stage != WaitCycleStage.Stuck)
                {
                    _pendingEvents.Add(new EscapeImpossible(EventMetadata.CreateRoot("wait-cycle", timeProvider), cycle)
                    {
                        GaveUp = [.. candidates.Where(c => c.Escapes >= Escapes.MaxEscapes).Select(c => c.Agv)],
                    });
                }

                _stage = WaitCycleStage.Stuck;
                StartTimer();
                break;
            default:
                throw new InvalidOperationException("想定していない逃がし方の判断です。");
        }
    }

    /// <summary>だれもいなくて、予約もされていない待機パネル。</summary>
    private IEnumerable<PanelId> FreeStandbyPanels()
    {
        var occupied = agvs.Values.Select(e => e.Travel.Position?.NodeId).OfType<string>().ToHashSet();
        return map.Current.Panels
            .Where(panel => panel.Type == PanelType.Standby && !occupied.Contains(panel.Id.Value) && reservations.OwnerOf(panel.Id) is null)
            .Select(panel => panel.Id);
    }

    /// <summary>
    /// 渡した区間（取り消せない）を終えた姿勢から、待機パネルまでの区間と移動コスト。走っている途中の姿勢から求めると、向きやパネルの合わない指示になる。
    /// 経路がないか、待機パネルから行き先へ戻れないか、途中のパネルにほかの AGV の予約があれば null。
    /// </summary>
    private (IReadOnlyList<TravelSection> Sections, TimeSpan Cost)? EscapeRoute(AgvEntry entry, PanelId standby)
    {
        var travel = entry.Travel;
        var graph = map.RouteGraphFor(entry.CanTravelSpecialTransfer);
        var route = routePlanner.Plan(new RouteRequest(graph, travel.PlanningStart, standby.Value, GoalHeading.Any, entry.Motion));
        if (!route.Found)
        {
            return null;
        }

        // 逃がしたあと、もとの行き先へ戻れないなら逃がさない（待機パネルから先へ動けなくなる。全台の計画の寄り道と同じ決まり）
        if (entry.Destination is { } destination
            && !routePlanner.Plan(new RouteRequest(graph, route.Steps is [.., var last] ? last.After : travel.PlanningStart, destination.Value, GoalHeading.Any, entry.Motion)).Found)
        {
            return null;
        }

        var sections = TravelSectionBuilder.Build(travel.PlanningStart, route.Steps, map.SpecialPanelHeadings());
        var id = travel.Id;
        return sections.SelectMany(s => s.Panels).All(panel => reservations.OwnerOf(panel) is not { } owner || owner == id)
            ? (sections, route.Cost)
            : null;
    }

    private AgvEntry Entry(AgvSerialNumber id) =>
        agvs.TryGetValue(id, out var entry) ? entry : throw new InvalidOperationException($"{id} は登録されていません。");
}

/// <summary>待ちの輪を見張っている段階。</summary>
internal enum WaitCycleStage
{
    /// <summary>輪はない。</summary>
    None,

    /// <summary>輪を見つけた。決まった時間続いたら、知らせて計画を立て直す。</summary>
    Watching,

    /// <summary>計画を立て直した。決まった時間たっても輪が残っていたら、1台を逃がす。</summary>
    Replanned,

    /// <summary>どの AGV も逃がせなかった（知らせ済み）。決まった時間ごとに、立て直しと逃がすことを試し直す。</summary>
    Stuck,
}
