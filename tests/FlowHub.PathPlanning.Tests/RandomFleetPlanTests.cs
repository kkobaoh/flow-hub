using FlowHub.PathPlanning.Contracts;
using FlowHub.PathPlanning.Domain;
using Microsoft.Extensions.Time.Testing;

namespace FlowHub.PathPlanning.Tests;

/// <summary>
/// ランダムなマップと AGV（<see cref="RandomFleet"/>）で、全台の計画が決まりを守ることを、返った動作を1つずつたどって確かめるテスト。
/// 失敗したら、文に出る種と中身を、<see cref="PrioritizedPlannerTests"/> などに固定のテストとして書き写す。
/// </summary>
public class RandomFleetPlanTests
{
    /// <summary>AGV がパネルを使う時間帯。最後にいるパネルは、ずっと使う（<see cref="long.MaxValue"/> まで）。</summary>
    private sealed record Visit(string Owner, string Panel, long Start, long End);

    public static TheoryData<int> Seeds() => [.. RandomMap.Seeds()];

    [Theory]
    [MemberData(nameof(Seeds))]
    public void 決めた順番の計画はどれも決まりを守る(int seed)
    {
        foreach (var fleet in RandomFleet.CreateAll(seed))
        {
            Verify(fleet, new PrioritizedPlanner().Plan(fleet.Request(TimeSpan.Zero)));
        }
    }

    [Theory]
    [MemberData(nameof(Seeds))]
    public void 改善した計画も決まりを守り改善の前より悪くならない(int seed)
    {
        foreach (var fleet in RandomFleet.CreateAll(seed))
        {
            var before = new PrioritizedPlanner().Plan(fleet.Request(TimeSpan.Zero));

            // 時計を止めて、時間切れにせず、よくならなくなるまで改善する（毎回同じ結果になる）
            var after = new PrioritizedPlanner(new FakeTimeProvider()).Plan(fleet.Request(TimeSpan.FromSeconds(1)));

            Verify(fleet, after);
            Assert.True(PlanScore.Of(after, fleet.Agents).CompareTo(PlanScore.Of(before, fleet.Agents)) <= 0, $"改善で悪くなりました。{Environment.NewLine}{fleet}");
        }
    }

    [Theory]
    [MemberData(nameof(Seeds))]
    public void ほかのAGVがいなければ総当たりと同じよさで着く(int seed)
    {
        foreach (var (fleet, agent) in RandomFleet.CreateAll(seed).SelectMany(fleet => fleet.Agents.Where(a => a.Goal is AgentGoal).Select(agent => (fleet, agent))))
        {
            var alone = agent with { Committed = [] };
            var plan = PlanningKit.Plan(fleet.Request(TimeSpan.Zero).Map, [alone], horizon: TimeSpan.FromHours(1)).Plans.Single();
            var best = RandomFleet.RouterOf(fleet.Map, agent.Motion).Best(RandomFleet.TripOf(alone, alone.Pose));

            RouteScore[] actual = plan.Status == PlanStatus.Planned
                ? [new RouteScore(plan.Actions.Count == 0 ? 0 : plan.Actions[^1].End.Ticks, plan.Actions.Count(a => a.Action is RotateAction), plan.Actions.Count(a => a.Action is MoveAction { Direction: AgentDirection.Backward }))]
                : [];
            Assert.True(actual.SequenceEqual(best), $"{agent.Id}：総当たりは [{string.Join("、", best)}]、計画は {plan.Status} [{string.Join("、", actual)}] でした。{Environment.NewLine}{fleet}");
        }
    }

    [Theory]
    [MemberData(nameof(Seeds))]
    public void 同じ頼みならいつも同じ計画になる(int seed)
    {
        Assert.Equal(DescribeAll(), DescribeAll());

        string[] DescribeAll() => [.. RandomFleet.CreateAll(seed).Select(fleet => Describe(new PrioritizedPlanner().Plan(fleet.Request(TimeSpan.Zero))))];
    }

    [Fact]
    public void ふだん試す頼みの中に確かめたい結果がそれぞれいくつもある()
    {
        var results = Enumerable.Range(1, 60).SelectMany(RandomFleet.CreateAll).Select(fleet => (fleet, result: new PrioritizedPlanner().Plan(fleet.Request(TimeSpan.Zero)))).ToArray();
        var plans = results.SelectMany(r => r.result.Plans.Zip(r.fleet.Agents, (plan, agent) => (plan, agent))).ToArray();

        Assert.All(
            new Dictionary<string, (int Count, int AtLeast)>
            {
                ["行き先に着く"] = (plans.Count(p => p.plan.Status == PlanStatus.Planned && p.agent.Goal is AgentGoal), 100),
                ["待機パネルへどかす"] = (plans.Count(p => p.plan.Status == PlanStatus.Planned && p.agent.Goal is NoGoal), 4),
                ["待機パネルに寄り道する"] = (plans.Count(p => p.plan.Detour is DetourVia), 2),
                ["その場に止まる"] = (plans.Count(p => p.plan.Status == PlanStatus.Stays), 100),
                ["塞がれていて行けない"] = (plans.Count(p => p.plan.Status == PlanStatus.Blocked), 100),
                ["経路がない"] = (plans.Count(p => p.plan.Status == PlanStatus.NoRoute), 20),
                ["渡した動作がある"] = (plans.Count(p => p.agent.Committed.Count > 0), 200),
                ["途中で待つ"] = (plans.Count(p => p.plan.Actions.Zip(p.plan.Actions.Skip(1)).Any(pair => pair.First.End < pair.Second.Start)), 20),
            },
            shape => Assert.True(shape.Value.Count >= shape.Value.AtLeast, $"「{shape.Key}」が {shape.Value.Count} 台しかありません。"));
    }

    private static string Describe(PlanningResult result) => string.Join(
        Environment.NewLine,
        [
            .. result.Plans.Select(p => $"{p.AgentId} {p.Status} {p.Detour} [{string.Join("、", p.BlockedBy)}] {string.Join("、", p.Actions)}"),
            .. result.PassingOrder.OrderBy(o => o.Key, StringComparer.Ordinal).Select(o => $"{o.Key}：{string.Join("、", o.Value)}"),
        ]);

    /// <summary>計画の部品を使わずに、返った動作だけから決まりを確かめる。</summary>
    private static void Verify(RandomFleet fleet, PlanningResult result)
    {
        void Require(bool condition, string message) =>
            Assert.True(condition, $"{message}{Environment.NewLine}計画：{Environment.NewLine}{Describe(result)}{Environment.NewLine}頼み：{Environment.NewLine}{fleet}");

        Require(result.Plans.Select(p => p.AgentId).SequenceEqual(fleet.Agents.Select(a => a.Id)), "計画が、頼みの並び順ではありません。");

        var visits = fleet.Obstacles.SelectMany(o => o.OccupiedNodes.Select(node => new Visit(o.AgentId, node, 0, long.MaxValue))).ToList();
        foreach (var (agent, plan) in fleet.Agents.Zip(result.Plans))
        {
            var (own, committedEnd, last) = Follow(fleet, agent, plan, Require);
            visits.AddRange(own);
            VerifyStatus(fleet, agent, plan, committedEnd, last, Require);
        }

        // 同じパネルを、同じ時刻に2台が使わない。通る順番は、使い始めの順
        var byPanel = visits.GroupBy(v => v.Panel).ToDictionary(g => g.Key, g => g.OrderBy(v => v.Start).ToArray());
        foreach (var (panel, sorted) in byPanel)
        {
            foreach (var (earlier, later) in sorted.Zip(sorted.Skip(1)))
            {
                Require(earlier.End <= later.Start, $"{panel} を、{earlier} と {later} が同時に使います。");
            }

            Require(result.PassingOrder.TryGetValue(panel, out var order) && order.SequenceEqual(sorted.Select(v => v.Owner)), $"{panel} の通る順番が、使う順（{string.Join("、", sorted.Select(v => v.Owner))}）と違います。");
        }

        Require(result.PassingOrder.Count == byPanel.Count, "使わないパネルに、通る順番があります。");
    }

    /// <summary>動作を今の姿勢から1つずつたどり、どれもできる動作で、時刻が合うことを確かめる。</summary>
    /// <returns>使うパネルの時間帯、渡した動作を終えた姿勢、最後の姿勢。</returns>
    private static (List<Visit> Visits, AgentPose CommittedEnd, AgentPose Last) Follow(RandomFleet fleet, PlanningAgent agent, AgentPlan plan, Action<bool, string> require)
    {
        var router = RandomFleet.RouterOf(fleet.Map, agent.Motion);
        require(plan.Actions.Take(agent.Committed.Count).Select(a => a.Action).SequenceEqual(agent.Committed), $"{agent.Id} の計画が、すでに渡した動作から始まっていません。");

        var visits = new List<Visit>();
        var (pose, committedEnd, since, time) = (agent.Pose, agent.Pose, 0L, 0L);
        foreach (var (index, timed) in plan.Actions.Index())
        {
            var after = timed.Action switch
            {
                MoveAction move => new AgentPose(move.To, pose.Heading),
                RotateAction rotate => new AgentPose(rotate.NodeId, rotate.ToHeading),
                _ => throw new InvalidOperationException($"知らない動作です（{timed.Action}）。"),
            };
            var backwards = timed.Action is MoveAction { Direction: AgentDirection.Backward } ? 1 : 0;
            var allowed = router.MovesFrom(pose.NodeId, pose.Heading, RandomFleet.TripOf(agent, pose))
                .Where(m => m.To == after.NodeId && m.Heading == after.Heading && m.Score.Backwards == backwards)
                .ToArray();
            require(allowed.Length == 1, $"{agent.Id} は、{pose} から {timed.Action} ができません。");
            require(timed.End.Ticks - timed.Start.Ticks == allowed[0].Score.Ticks, $"{agent.Id} の {timed} の所要時間が、{allowed[0].Score.Ticks} ではありません。");
            require(index < agent.Committed.Count ? timed.Start.Ticks == time : timed.Start.Ticks >= time, $"{agent.Id} の {timed} の始まりが、前の動作の終わり（{time}）と合いません。");

            if (timed.Action is MoveAction)
            {
                visits.Add(new Visit(agent.Id, pose.NodeId, since, timed.End.Ticks));
                since = timed.Start.Ticks;
            }

            (pose, time) = (after, timed.End.Ticks);
            if (index < agent.Committed.Count)
            {
                committedEnd = pose;
            }
        }

        visits.Add(new Visit(agent.Id, pose.NodeId, since, long.MaxValue));
        return (visits, committedEnd, pose);
    }

    /// <summary>結果の種類と、最後の姿勢が合っていること。</summary>
    private static void VerifyStatus(RandomFleet fleet, PlanningAgent agent, AgentPlan plan, AgentPose committedEnd, AgentPose last, Action<bool, string> require)
    {
        var moves = plan.Actions.Count > agent.Committed.Count;
        if (agent.Goal is not AgentGoal goal)
        {
            // 行き先がなければ、止まり続けるか、空いている（誰の行き先でもなく、今も誰も使っていない）待機パネルへどく
            var taken = fleet.Agents.Where(a => a.Id != agent.Id)
                .SelectMany(a => a.Committed.OfType<MoveAction>().Select(m => m.To).Append(a.Pose.NodeId))
                .Concat(fleet.Obstacles.SelectMany(o => o.OccupiedNodes))
                .Concat(fleet.Agents.Select(a => a.Goal).OfType<AgentGoal>().Select(g => g.NodeId));
            require(
                plan.Status == PlanStatus.Stays && !moves
                || plan.Status == PlanStatus.Planned && agent.Movable && fleet.IsStandby(last.NodeId) && !taken.Contains(last.NodeId),
                $"行き先のない {agent.Id} の計画（{plan.Status}、最後は {last}）が、決まりと合いません。");
            return;
        }

        var hasRoute = RandomFleet.RouterOf(fleet.Map, agent.Motion).Best(RandomFleet.TripOf(agent, committedEnd)).Count > 0;
        require(plan.Status switch
        {
            PlanStatus.Planned => last.NodeId == goal.NodeId && goal.Heading.Accepts(last.Heading),
            PlanStatus.Blocked => !moves && hasRoute,
            PlanStatus.NoRoute => !moves && !hasRoute,
            _ => false,
        }, $"{agent.Id} の計画（{plan.Status}、最後は {last}）が、マップの上の経路（{(hasRoute ? "ある" : "ない")}）や行き先と合いません。");
        require(plan.Detour is not DetourVia detour || plan.Actions.Any(a => a.Action is MoveAction move && move.To == detour.Standby), $"{agent.Id} が、寄り道するはずの待機パネルを通りません。");
        require(!plan.BlockedBy.Contains(agent.Id), $"{agent.Id} を、自分が塞いでいることになっています。");
    }
}
