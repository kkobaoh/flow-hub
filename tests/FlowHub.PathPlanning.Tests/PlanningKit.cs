using FlowHub.PathPlanning.Contracts;

namespace FlowHub.PathPlanning.Tests;

/// <summary>
/// 全台の経路の計画のテストで使う、マップと計画の小道具（速さ、ノードとつながりの作り方、計画の立て方と読み方）。
/// 速さは、前進 500mm/秒、後退 250mm/秒、回転 90度/秒。800mm 進むのに 1.6秒かかる。
/// </summary>
internal static class PlanningKit
{
    /// <summary>前進 500mm/秒、後退 250mm/秒、回転 90度/秒。</summary>
    public static readonly AgentMotion Motion = new(ForwardSpeedMmPerSecond: 500, BackwardSpeedMmPerSecond: 250, RotationSpeedDegreesPerSecond: 90);

    /// <summary>計画する時間の長さ（指定しないとき）。</summary>
    public static readonly TimeSpan Horizon = TimeSpan.FromMinutes(10);

    /// <summary>ふつうのノード（回転できる。前進でも後退でも出入りできる）。</summary>
    public static PlanningNode Normal(string id) => new(id, CanRotate: true, ForwardEntryOnly: false, BackwardExitOnly: false);

    /// <summary>行き止まりのノード（回転できない。前進で入り、後退で出る）。</summary>
    public static PlanningNode DeadEnd(string id) => new(id, CanRotate: false, ForwardEntryOnly: true, BackwardExitOnly: true);

    /// <summary>受け渡しパネル（行き止まり）。</summary>
    public static PlanningNode Transfer(string id) => DeadEnd(id);

    /// <summary>待機パネル（行き止まり）。</summary>
    public static PlanningNode Standby(string id) => new(id, CanRotate: false, ForwardEntryOnly: true, BackwardExitOnly: true, IsStandby: true);

    /// <summary>つながり（指定しなければ、800mm で両方向）。</summary>
    public static PlanningEdge Edge(string from, string to, int heading, int distance = 800, bool oneWay = false) =>
        new(from, to, distance, heading, oneWay);

    /// <summary>計画を立てる。改善にかける時間は、指定しなければ 0（順番を入れ替えない）。</summary>
    public static PlanningResult Plan(
        PlanningMap map,
        IReadOnlyList<PlanningAgent> agents,
        IReadOnlyList<PlanningObstacle>? obstacles = null,
        TimeSpan? budget = null,
        TimeSpan? horizon = null,
        TimeProvider? clock = null) =>
        new PrioritizedPlanner(clock).Plan(new PlanningRequest(map, agents, obstacles ?? [], ImprovementBudget: budget ?? TimeSpan.Zero, horizon ?? Horizon));

    /// <summary>障害物なし、改善なしで計画を立てる。</summary>
    public static PlanningResult Plan(PlanningMap map, params PlanningAgent[] agents) => Plan(map, agents, obstacles: null);

    /// <summary>その AGV の計画。</summary>
    public static AgentPlan PlanOf(PlanningResult result, string agent) => result.Plans.Single(p => p.AgentId == agent);

    /// <summary>計画の中の移動の、行き先のノード（動く順）。</summary>
    public static string[] MovesTo(AgentPlan plan) => [.. plan.Actions.Select(a => a.Action).OfType<MoveAction>().Select(m => m.To)];

    /// <summary>秒を、計画の時刻（tick に丸めた経過時間）にする。</summary>
    public static TimeSpan Seconds(double seconds) => TimeSpan.FromTicks((long)Math.Round(seconds * TimeSpan.TicksPerSecond));
}
