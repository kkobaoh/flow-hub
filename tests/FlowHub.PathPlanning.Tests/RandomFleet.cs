using System.Globalization;
using System.Text;
using FlowHub.PathPlanning.Contracts;

namespace FlowHub.PathPlanning.Tests;

/// <summary>
/// 種から決まる、ランダムなマップの上の AGV と、全台の計画の頼み。同じ種なら、いつも同じになる。
/// </summary>
/// <remarks>
/// 交通整理が渡しうる頼みだけを作る：AGV と障害物は重ならない、行き止まりの AGV は入ってきた向きを向く、
/// すでに渡した動作は、AGV ごとに別のパネルだけを使う（交通整理が、予約できたときだけ渡すため）。
/// 行き先の重なり、塞がれて行けない行き先、たどり着けない向きは、混ざる。
/// </remarks>
internal sealed class RandomFleet
{
    private const int FleetsPerMap = 5;

    private static readonly AgentMotion[] Motions = [PlanningKit.Motion, new(500, 500, 90), new(730, 410, 37)];

    private readonly HashSet<string> _standbys;

    private RandomFleet(RandomMap map, HashSet<string> standbys, IReadOnlyList<PlanningAgent> agents, IReadOnlyList<PlanningObstacle> obstacles)
    {
        Map = map;
        _standbys = standbys;
        Agents = agents;
        Obstacles = obstacles;
    }

    public RandomMap Map { get; }

    public IReadOnlyList<PlanningAgent> Agents { get; }

    public IReadOnlyList<PlanningObstacle> Obstacles { get; }

    public bool IsStandby(string panel) => _standbys.Contains(panel);

    /// <summary>その種のマップの上の、いくつかの場面。</summary>
    public static IEnumerable<RandomFleet> CreateAll(int seed)
    {
        var map = RandomMap.Create(seed);
        var random = new Random(seed);
        return Enumerable.Range(0, FleetsPerMap).Select(_ => Create(map, random)).ToArray();
    }

    private static RandomFleet Create(RandomMap map, Random random)
    {
        HashSet<string> standbys = [.. map.Panels.Where(p => p.Kind == RandomPanelKind.DeadEnd && random.Next(2) == 0).Select(p => p.Id)];

        var free = Shuffled(map, random);
        var most = random.Next(2) == 0 ? 3 : 10; // 空いた場面と、混んだ場面
        var agentCount = random.Next(1, Math.Max(2, Math.Min(free.Length / 2, most) + 1));
        string[] starts = free[..agentCount];
        HashSet<string> used = [.. starts];
        var obstacles = ChooseObstacles(map, free[agentCount..], used, random);

        string[] targets = random.Next(3) switch
        {
            0 => [.. starts.Select(_ => map.Panels[random.Next(map.Panels.Count)].Id)], // 重なることもある
            1 => [.. starts.Skip(1), starts[0]], // 互いのいるところへ行く（互いを塞ぎやすい）
            _ => Shuffled(map, random),
        };
        PlanningAgent[] agents = [.. starts.Select((start, index) => ChooseAgent(map, $"AG{index + 1:D4}", start, targets[index], used, random))];
        return new RandomFleet(map, standbys, agents, obstacles);
    }

    public PlanningRequest Request(TimeSpan improvementBudget) => new(
        new PlanningMap(Map.Panels.Select(ToNode), Map.Lines.Select(ToEdge)),
        Agents,
        Obstacles,
        improvementBudget,
        Horizon: TimeSpan.FromHours(1));

    public PlanningNode ToNode(RandomPanel panel)
    {
        var deadEnd = panel.Kind == RandomPanelKind.DeadEnd;
        return new PlanningNode(panel.Id, CanRotate: !deadEnd, ForwardEntryOnly: deadEnd, BackwardExitOnly: deadEnd, IsStandby: IsStandby(panel.Id));
    }

    public static PlanningEdge ToEdge(RandomLine line) => new(line.From, line.To, line.DistanceMm, line.Heading, line.OneWay);

    /// <summary>この姿勢から、行き先へ行くときの頼み（答え合わせの総当たりに渡す形）。入れないパネルは避けるが、今いるところからは出られる。</summary>
    public static Trip TripOf(PlanningAgent agent, AgentPose from) => new(
        from.NodeId,
        from.Heading,
        agent.Goal is AgentGoal goal ? goal.NodeId : "",
        agent.Goal is AgentGoal { Heading: ExactArrivalHeading { Degrees: var degrees } } ? [degrees] : [],
        agent.ForbiddenNodes.Where(node => node != from.NodeId).ToHashSet());

    public static ExhaustiveRouter RouterOf(RandomMap map, AgentMotion motion) =>
        new(map, motion.ForwardSpeedMmPerSecond, motion.BackwardSpeedMmPerSecond, motion.RotationSpeedDegreesPerSecond);

    /// <summary>失敗の文に出す、頼みの中身。</summary>
    public override string ToString()
    {
        var text = new StringBuilder();
        foreach (var agent in Agents)
        {
            text.AppendLine(CultureInfo.InvariantCulture, $"  {agent.Id}：{agent.Pose} → {agent.Goal}、{agent.Motion}、渡した動作 [{string.Join("、", agent.Committed)}]、どかせる={agent.Movable}、順番を保つ={agent.KeepOrder}、{agent.Due}、入れない [{string.Join("、", agent.ForbiddenNodes)}]");
        }

        foreach (var obstacle in Obstacles)
        {
            text.AppendLine(CultureInfo.InvariantCulture, $"  障害物 {obstacle.AgentId}：{string.Join("、", obstacle.OccupiedNodes)}");
        }

        return text.Append(CultureInfo.InvariantCulture, $"  待機パネル：{string.Join("、", _standbys)}").AppendLine().Append(Map).ToString();
    }

    private static string[] Shuffled(RandomMap map, Random random)
    {
        string[] ids = [.. map.Panels.Select(p => p.Id)];
        random.Shuffle(ids);
        return ids;
    }

    /// <summary>止まっている AGV を、3つに1つの場面で 1〜2 台。半分ほどは、パネルとパネルの間で止まっている（両側を塞ぐ）。</summary>
    private static List<PlanningObstacle> ChooseObstacles(RandomMap map, string[] free, HashSet<string> used, Random random)
    {
        var obstacles = new List<PlanningObstacle>();
        foreach (var node in free.Take(random.Next(3) == 0 ? random.Next(1, 3) : 0))
        {
            if (!used.Add(node))
            {
                continue;
            }

            string[] between =
            [
                .. map.Lines.Where(l => l.From == node || l.To == node).Select(l => l.From == node ? l.To : l.From)
                    .Where(neighbor => random.Next(2) == 0 && !used.Contains(neighbor)).Take(1),
            ];
            used.UnionWith(between);
            obstacles.Add(new PlanningObstacle($"OB{obstacles.Count + 1:D4}", [node, .. between]));
        }

        return obstacles;
    }

    private static PlanningAgent ChooseAgent(RandomMap map, string id, string start, string target, HashSet<string> used, Random random)
    {
        var motion = Motions[random.Next(Motions.Length)];
        var pose = new AgentPose(start, HeadingAt(map, start, random));
        HashSet<string> forbidden = random.Next(2) == 0 ? [.. map.Panels.Where(p => p.Kind == RandomPanelKind.SpecialTransfer).Select(p => p.Id)] : [];
        PlanningGoal goal = random.Next(4) == 0
            ? PlanningGoal.None
            : new AgentGoal(target, random.Next(3) == 0 ? ArrivalHeading.Exactly(HeadingAt(map, target, random)) : ArrivalHeading.Any);
        return new PlanningAgent(id, pose, motion, goal, ChooseCommitted(map, pose, forbidden, used, random), Movable: random.Next(4) != 0)
        {
            Due = random.Next(3) == 0 ? DueTime.None : DueTime.In(TimeSpan.FromSeconds(random.Next(-60, 300))),
            KeepOrder = random.Next(5) == 0,
            ForbiddenNodes = forbidden,
        };
    }

    /// <summary>すでに渡した動作を 0〜3 個。ほかの AGV や障害物が使っていないパネルへだけ進む。</summary>
    private static List<AgentAction> ChooseCommitted(RandomMap map, AgentPose pose, HashSet<string> forbidden, HashSet<string> used, Random random)
    {
        var router = RouterOf(map, PlanningKit.Motion);
        var actions = new List<AgentAction>();
        for (var count = random.Next(4); count > 0; count--)
        {
            var moves = router.MovesFrom(pose.NodeId, pose.Heading, new Trip(pose.NodeId, pose.Heading, "", [], forbidden.Where(f => f != pose.NodeId).ToHashSet()))
                .Where(m => m.To == pose.NodeId || !used.Contains(m.To))
                .ToArray();
            if (moves.Length == 0)
            {
                break;
            }

            var move = moves[random.Next(moves.Length)];
            actions.Add(move.To == pose.NodeId
                ? new RotateAction(pose.NodeId, move.Heading)
                : new MoveAction(
                    move.Score.Backwards == 1 ? AgentDirection.Backward : AgentDirection.Forward,
                    pose.NodeId,
                    move.To,
                    map.Lines.Single(l => (l.From, l.To) == (pose.NodeId, move.To) || (l.To, l.From) == (pose.NodeId, move.To)).DistanceMm));
            used.Add(move.To);
            pose = new AgentPose(move.To, move.Heading);
        }

        return actions;
    }

    /// <summary>行き止まりなら、前進で入ってきた向き。ほかは、たいていラインに沿った向きで、ときどき、どのラインにも沿わない向き。</summary>
    private static int HeadingAt(RandomMap map, string panel, Random random)
    {
        RandomLine[] lines = [.. map.Lines.Where(l => l.From == panel || l.To == panel)];
        var line = lines[random.Next(lines.Length)];
        if (map.Panels.Single(p => p.Id == panel).Kind == RandomPanelKind.DeadEnd)
        {
            return line.To == panel ? line.Heading : (line.Heading + 180) % 360;
        }

        return random.Next(10) == 0 ? random.Next(360) : (line.Heading + (random.Next(2) * 180)) % 360;
    }
}
