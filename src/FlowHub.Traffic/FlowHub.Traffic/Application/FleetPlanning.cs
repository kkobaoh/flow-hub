using FlowHub.Map.Contracts;
using FlowHub.PathPlanning.Contracts;
using FlowHub.Routing.Contracts;
using FlowHub.Traffic.Contracts;
using FlowHub.Traffic.Domain;

namespace FlowHub.Traffic.Application;

/// <summary>
/// 全台の経路の計画（docs/domain/traffic.md「全台の経路の計画」）。全台の様子を全台の経路の計画（PathPlanning）の入力に写して計画させ、
/// 結果を各 AGV のまだ渡していない区間と、パネルごとの通る順番に入れ替える。
/// </summary>
/// <remarks>
/// 交通整理の窓口（<see cref="TrafficService"/>）の協力者で、窓口のロックの中でだけ呼ぶ。後始末（イベントの公開、番号の保存、
/// 待っている要求を起こす）はしない。起きたことは、AGV ごとの公開するイベントの覚え（<see cref="AgvEntry.PendingEvents"/>）に足す。
/// どの AGV を動かすかと計画する順番の判断は、Domain の <see cref="FleetPlanOrder"/> が受け持つ。
/// </remarks>
internal sealed class FleetPlanning(
    IReadOnlyDictionary<AgvSerialNumber, AgvEntry> agvs,
    PanelReservations reservations,
    TrafficMap map,
    IPathPlanner fleetPlanner,
    TrafficPlanningOptions options,
    TimeProvider timeProvider)
{
    /// <summary>
    /// 急がない計算（改善、塞がれた AGV の試し直し）をしたら、かけた時間のこの倍だけ、次は休む（それぞれ、使う時間を全体の2割までにする。
    /// 計画を立てているあいだは、どの AGV にも指示を出せないため）。
    /// </summary>
    private const int RestFactor = 4;

    /// <summary>前に改善を試した計画のあと、改善を休む時間。</summary>
    private Rest _improvementRest = Rest.None;

    /// <summary>前に全台を立て直したあと、塞がれた AGV の試し直しを休む時間。</summary>
    private Rest _retryRest = Rest.None;

    /// <summary>何番目の寄り道の候補から試すか（前の計画を時間の上限で打ち切ったら、その続きから）。</summary>
    private int _firstDetourCandidate;

    private PassingOrderGate? _passingGate;
    private DelegateTurnGate? _turnGate;

    /// <summary>全台の計画を、一度でも立てたか（立てるまでは、1台だけ足せない）。</summary>
    private bool _planned;

    /// <summary>通り道を塞いでいる行き先のない AGV を、待機パネルへどかしてよいか。</summary>
    public bool EvacuationEnabled { get; set; } = true;

    /// <summary>
    /// 塞がれて待っている AGV を、試し直す必要があるか（道が空いたかもしれないとき、寄り道の候補を試し切れなかったとき）。全台を立て直したら消える。
    /// </summary>
    public bool RetryRequested { get; set; }

    /// <summary>塞がれた AGV の試し直しを、あとどれだけ休むか（もう休まなくてよければ 0）。</summary>
    public TimeSpan RetryRestLeft => _retryRest.Left(timeProvider);

    /// <summary>パネルごとの通る順番。初めて AGV を登録するまでは null。</summary>
    public PassingOrderGate? PassingGate => _passingGate;

    /// <summary>
    /// 区間を渡すときに、通る順番が来ているかを確かめるもの（AGV を登録するときに渡す）。初めて呼んだときに、パネルごとの通る順番を作る。
    /// </summary>
    /// <remarks>
    /// マニュアルの1つずつの動作は、全台の計画の通る順番には従わず、予約だけで守る。
    /// 待ちの輪を解くために逃がしている AGV も、逃がす先までの予約を先に押さえているので、通る順番を待たない。
    /// </remarks>
    public ITurnGate TurnGate()
    {
        _passingGate ??= new PassingOrderGate(agv => agvs.TryGetValue(agv, out var entry) ? entry.Travel.RemainingRoutePanels : null);
        var passingGate = _passingGate;
        _turnGate ??= new DelegateTurnGate((agv, panels) =>
            (agvs.TryGetValue(agv, out var entry) && (entry.IsManualStepping || entry.EscapingTo is not null)) || passingGate.IsMyTurn(agv, panels));
        return _turnGate;
    }

    /// <summary>
    /// 全台の経路を計画し直し、各 AGV のまだ渡していない区間と、パネルごとの通る順番を入れ替える。
    /// </summary>
    /// <remarks>
    /// 計画の順番は、搬送の必要時刻が早い AGV から（同じなら頼まれた順）。搬送のない移動はそのあと、行き先のない AGV は最後。
    /// 位置リセットを待っている AGV は、動かせない障害物にする。キャリアが下がっている AGV は、行き先がない（止まり続ける）ものとする。
    /// 続けて何度も立て直すとき（AGV が多く、混んでいるとき）は、改善に時間を使いすぎて指示が遅れないように、改善を休む。
    /// </remarks>
    public void ReplanAll()
    {
        // 初めて AGV を登録するまでは、経路もパネルを通る順番もない。
        if (_passingGate is null) return;

        var planningMap = map.PlanningMap();
        var specialPanels = map.SpecialPanelHeadings();
        var obstacles = new List<PlanningObstacle>();
        var participants = new List<AgvEntry>();
        foreach (var entry in agvs.Values.Where(e => e.Travel.Position is not null && !e.IsDetachedForGood))
        {
            var role = FleetPlanOrder.RoleOf(entry);
            entry.WasObstacle = role == PlanningRole.Stopped;
            if (FleetPlanOrder.IsObstacle(role))
            {
                obstacles.Add(new PlanningObstacle(entry.Travel.Id.Value, OccupiedPanels(entry)));
            }
            else
            {
                participants.Add(entry);
            }
        }

        var ordered = FleetPlanOrder.Order(participants);
        var improves = _improvementRest.Left(timeProvider) == TimeSpan.Zero;
        var request = new PlanningRequest(planningMap, ordered.Select(ToPlanningAgent).ToArray(), obstacles, improves ? options.ImprovementBudget : TimeSpan.Zero, options.Horizon)
        {
            DetourBudget = options.DetourBudget,
            FirstDetourCandidate = _firstDetourCandidate,
        };
        var started = timeProvider.GetTimestamp();
        var result = fleetPlanner.Plan(request);
        _planned = true;
        _retryRest = Rest.After(started, timeProvider);
        _improvementRest = improves ? _retryRest : _improvementRest;
        RetryRequested = result.DetourTrials.IsCutOff; // 試し切れなかったら、休んでから続きを試す
        _firstDetourCandidate = result.DetourTrials.Next;

        // 全台の経路を入れ替えてから、まとめて区間を渡す（途中で渡すと、ほかの AGV の古い経路で順番を判断してしまうため）
        _passingGate.Update(result.PassingOrder);
        foreach (var (entry, plan) in ordered.Zip(result.Plans))
        {
            entry.SetPlanResult(entry.Destination is null ? null : plan.Status, [.. plan.BlockedBy.Select(id => new AgvSerialNumber(id))]);
            if (entry.ChangeDetour(plan.Detour) && plan.Detour is DetourVia detour)
            {
                var agv = entry.Travel.Id;
                entry.PendingEvents.Add(metadata => new AgvDetoured(metadata, agv, new PanelId(detour.Standby), detour.Reason));
            }

            var travel = entry.Travel;
            // 塞がれていて行けないままでも、ほかの AGV を塞いでいて退かせるときは、待機パネルまでの動作がある
            IReadOnlyList<TravelSection> sections = plan.Status is PlanStatus.Planned or PlanStatus.Blocked
                ? TravelSectionBuilder.Build(travel.PlanningStart, ToRouteSteps(travel.PlanningStart, plan.Actions.Skip(travel.CommittedCommands.Count)), specialPanels)
                : [];
            travel.SetRoute(sections);
            if (plan.Status == PlanStatus.Planned && entry.NeedsRoute && travel.Position!.NodeId == entry.Destination!.Value)
            {
                entry.Arrive(); // もう行き先にいて、走ることがない（行き先のパネルへ位置リセットした、順番待ちの間に今いるパネルへ頼み直した）
            }
        }

        DispatchAll();
    }

    /// <summary>
    /// 動かす頼みの AGV を、今の計画（ほかの AGV の残りの経路とパネルを通る順番）を変えずに、一番あとに1台だけ足す。
    /// </summary>
    /// <remarks>
    /// ほかの AGV は、残りの経路を取り消せない動作として固定し、足す AGV だけを、それを避けて計画する。
    /// 足した AGV は、通るパネルごとに、今の順番の一番あとに通る（ほかの AGV は、足した AGV を待たない）。
    /// </remarks>
    /// <returns>足せたら true。足せない（<see cref="PlanAdditionCheck"/>）か、足しても行けなければ false（全台を立て直す）。</returns>
    public bool TryAddToPlan(AgvEntry entry)
    {
        var travel = entry.Travel;
        if (_passingGate is null || travel.Position is null || entry.IsFixedInPlan)
        {
            return false; // 計画で動かす AGV でなければ、全台の計画のほうで扱う
        }

        var others = agvs.Values.Where(e => e != entry && e.Travel.Position is not null && !e.IsDetachedForGood).ToArray();
        var check = PlanAddition.Check(
            _planned,
            moving: travel.CommittedCommands.Count > 0 || travel.RemainingSections.Count > 0,
            new PanelId(travel.Position.NodeId),
            others.Select(e => e.Travel.RemainingRoutePanels).OfType<IReadOnlyList<PanelId>>());
        var agent = ToPlanningAgent(entry);
        if (check != PlanAdditionCheck.CanAdd || agent.Goal is NoGoal)
        {
            return false;
        }

        var obstacles = others.Where(e => e.IsFixedInPlan).Select(e => new PlanningObstacle(e.Travel.Id.Value, OccupiedPanels(e))).ToArray();
        var fixedAgents = others.Where(e => !e.IsFixedInPlan).OrderBy(e => e.Travel.Id.Value, StringComparer.Ordinal).Select(ToFixedPlanningAgent);
        var request = new PlanningRequest(map.PlanningMap(), [.. fixedAgents, agent], obstacles, TimeSpan.Zero, options.Horizon);
        var result = fleetPlanner.Plan(request);
        var plan = result.Plans.Single(p => p.AgentId == agent.Id);
        if (plan.Status != PlanStatus.Planned)
        {
            return false;
        }

        _passingGate.Append(travel.Id, result.PassingOrder);
        entry.SetPlanResult(plan.Status, []);
        entry.ChangeDetour(plan.Detour);
        var sections = TravelSectionBuilder.Build(travel.PlanningStart, ToRouteSteps(travel.PlanningStart, plan.Actions), map.SpecialPanelHeadings());
        if (sections.Count > 0)
        {
            travel.SetRoute(sections);
        }

        DispatchAll();
        return true;
    }

    /// <summary>区間を渡せる AGV に、次の区間を渡す。</summary>
    public void DispatchAll()
    {
        foreach (var entry in agvs.Values)
        {
            entry.Travel.TryDispatchNext();
        }
    }

    /// <summary>
    /// 行き先で向く角度。マニュアルの行き先で着いたときの向きが指定されていれば、その向き。
    /// 特殊消耗品受け渡しパネルなら、キャリアを下ろす角度（着いたら回ってから止まる。マニュアルの行き先も同じ）。
    /// ほかは、向きを決めない。
    /// </summary>
    public int? GoalHeadingOf(AgvEntry entry, PanelId destination) =>
        entry.ArrivalHeading ?? (map.SpecialPanelHeadings().TryGetValue(destination.Value, out var heading) ? heading : null);

    /// <summary>1台だけ足すときの、ほかの AGV：渡した指示と残りの経路を、取り消せない動作として固定し、終えたらそこに止まり続ける。</summary>
    private static PlanningAgent ToFixedPlanningAgent(AgvEntry entry)
    {
        var travel = entry.Travel;
        var pose = travel.Position!;
        var motion = entry.Motion;
        return new PlanningAgent(
            travel.Id.Value,
            new AgentPose(pose.NodeId, pose.Heading),
            new AgentMotion(motion.ForwardSpeedMmPerSecond, motion.BackwardSpeedMmPerSecond, motion.RotationSpeedDegreesPerSecond),
            PlanningGoal.None,
            ToActions(pose.NodeId, travel.CommittedCommands.Concat(travel.RemainingSections.SelectMany(section => section.Commands))),
            Movable: false)
        {
            KeepOrder = true,
        };
    }

    private PlanningAgent ToPlanningAgent(AgvEntry entry)
    {
        var travel = entry.Travel;
        var pose = travel.Position!;
        var committed = ToActions(pose.NodeId, travel.CommittedCommands);

        PlanningGoal goal = entry.Destination is { } destination && travel.Carrier == CarrierState.Raised
            ? new AgentGoal(destination.Value, GoalHeadingOf(entry, destination) is { } heading ? ArrivalHeading.Exactly(heading) : ArrivalHeading.Any)
            : PlanningGoal.None;
        var motion = entry.Motion;
        return new PlanningAgent(
            travel.Id.Value,
            new AgentPose(pose.NodeId, pose.Heading),
            new AgentMotion(motion.ForwardSpeedMmPerSecond, motion.BackwardSpeedMmPerSecond, motion.RotationSpeedDegreesPerSecond),
            goal,
            committed,
            Movable: IsMovable(entry))
        {
            Due = goal is AgentGoal && entry.NeededBy is { } neededBy ? DueTime.In(neededBy - timeProvider.GetUtcNow()) : DueTime.None,
            KeepOrder = entry.IsManualMoving, // マニュアルの行き先は、改善でも一番先のまま
            MayYield = EvacuationEnabled && entry.IsSystemControlled, // マニュアルの行き先は、人が動かしているので退かせない
            ForbiddenNodes = entry.CanTravelSpecialTransfer ? new HashSet<string>() : map.SpecialTransferPanels(),
        };
    }

    /// <summary>
    /// 行き先がなく、通り道を塞いでいたら待機パネルへ動かしてよいか（動かせる状況か）。どかす動きを止めている間は動かさない。
    /// 待機中で、キャリアが上がっていて、充電ピンのあるパネル（充電中）にいないこと。
    /// </summary>
    private bool IsMovable(AgvEntry entry)
    {
        var travel = entry.Travel;
        return EvacuationEnabled
            && entry.CanBeMovedAside(onChargingPin: map.Current.Panels.Any(panel => panel.Id.Value == travel.Position!.NodeId && panel.HasChargingPin));
    }

    /// <summary>障害物が塞ぐパネル：予約しているパネル（なければ、今いるパネル）。</summary>
    private string[] OccupiedPanels(AgvEntry entry) =>
        reservations.ReservedBy(entry.Travel.Id).Select(p => p.Value).DefaultIfEmpty(entry.Travel.Position!.NodeId).ToArray();

    /// <summary>走行のコマンドを、全台の計画の動作に変える。</summary>
    private static List<AgentAction> ToActions(string startNode, IEnumerable<TravelCommand> commands)
    {
        var actions = new List<AgentAction>();
        var node = startNode;
        foreach (var step in commands)
        {
            switch (step)
            {
                case ForwardCommand forward:
                    actions.Add(new MoveAction(AgentDirection.Forward, node, forward.To.Value, forward.DistanceMm));
                    node = forward.To.Value;
                    break;
                case BackwardCommand backward:
                    actions.Add(new MoveAction(AgentDirection.Backward, node, backward.To.Value, backward.DistanceMm));
                    node = backward.To.Value;
                    break;
                case FreeRotateCommand free:
                    actions.Add(new RotateAction(node, free.Heading));
                    break;
                case RotateSpecialCommand special:
                    actions.Add(new RotateAction(node, special.Heading));
                    break;
                case RotateCommand rotate:
                    actions.Add(new RotateAction(node, rotate.Heading));
                    break;
                default:
                    throw new InvalidOperationException($"想定していない走行のコマンドです：{step}");
            }
        }

        return actions;
    }

    /// <summary>前の計算を終えてから、休む時間。</summary>
    private readonly record struct Rest(long Since, TimeSpan For)
    {
        public static Rest None { get; } = new(0, TimeSpan.Zero);

        /// <summary>今終えた計算（<paramref name="started"/> に始めた）にかけた時間から決める。</summary>
        public static Rest After(long started, TimeProvider clock) => new(clock.GetTimestamp(), RestFactor * clock.GetElapsedTime(started));

        /// <summary>休む時間の残り（なければ 0）。</summary>
        public TimeSpan Left(TimeProvider clock)
        {
            var left = For == TimeSpan.Zero ? TimeSpan.Zero : For - clock.GetElapsedTime(Since);
            return left > TimeSpan.Zero ? left : TimeSpan.Zero;
        }
    }

    /// <summary>計画の動作を、区間を組み立てるための経路の動作に変える。</summary>
    private static List<RouteStep> ToRouteSteps(Pose start, IEnumerable<TimedAction> actions)
    {
        var steps = new List<RouteStep>();
        var pose = start;
        foreach (var action in actions.Select(a => a.Action))
        {
            switch (action)
            {
                case MoveAction move:
                    pose = new Pose(move.To, pose.Heading);
                    steps.Add(new MoveStep(move.Direction == AgentDirection.Forward ? MoveDirection.Forward : MoveDirection.Backward, move.From, move.To, move.DistanceMm, pose));
                    break;
                case RotateAction rotate:
                    pose = new Pose(rotate.NodeId, rotate.ToHeading);
                    steps.Add(new RotateStep(rotate.NodeId, rotate.ToHeading, pose));
                    break;
                default:
                    throw new InvalidOperationException($"想定していない計画の動作です：{action}");
            }
        }

        return steps;
    }
}
