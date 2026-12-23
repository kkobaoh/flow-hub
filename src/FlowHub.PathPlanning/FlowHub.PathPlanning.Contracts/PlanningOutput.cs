namespace FlowHub.PathPlanning.Contracts;

/// <summary>
/// 進む向き。
/// </summary>
public enum AgentDirection
{
    Forward,
    Backward,
}

/// <summary>
/// AGV の1つの動作。
/// </summary>
public abstract record AgentAction;

/// <summary>隣のノードへ前進または後退する。</summary>
public sealed record MoveAction(AgentDirection Direction, string From, string To, int DistanceMm) : AgentAction;

/// <summary>その場で、絶対角度へ回転する。</summary>
public sealed record RotateAction(string NodeId, int ToHeading) : AgentAction;

/// <summary>
/// 計画の時刻つきの動作。時刻は、計画を立てた時点からの経過時間。
/// </summary>
public sealed record TimedAction(AgentAction Action, TimeSpan Start, TimeSpan End);

/// <summary>
/// AGV ごとの計画の結果の種類。
/// </summary>
public enum PlanStatus
{
    /// <summary>行き先までの計画ができた（または、邪魔なので待機パネルへ動かす計画ができた）。</summary>
    Planned,

    /// <summary>行き先がなく、動かさない。</summary>
    Stays,

    /// <summary>マップの上に、そもそも経路がない（別の島にいる、一方通行で行けないなど）。</summary>
    NoRoute,

    /// <summary>
    /// 今は、ほかの AGV（障害物）に塞がれていて行けない。計画を立て直すたびに、また試す。
    /// ほかの AGV を塞いでいるので待機パネルへ退かせるときは、そこまでの動作がある（<see cref="DetourVia"/>）。
    /// </summary>
    Blocked,
}

/// <summary>計画で、待機パネルに寄り道させたか。</summary>
public abstract record PlanDetour;

/// <summary>寄り道させていない。</summary>
public sealed record NoDetour : PlanDetour;

/// <summary>
/// 互いを塞いで行けない AGV を解くために、この AGV を待機パネルに寄り道させてから、行き先へ向かわせる。
/// 行き先へ行けないまま（<see cref="PlanStatus.Blocked"/>）なら、ほかの AGV を通すために退かせるだけで、待機パネルで待つ。
/// </summary>
/// <param name="Standby">寄り道する待機パネル。</param>
/// <param name="Reason">この AGV と待機パネルを選んだ理由（ログに出す）。</param>
public sealed record DetourVia(string Standby, string Reason) : PlanDetour;

/// <summary>
/// AGV ごとの計画。
/// </summary>
/// <param name="Actions">時刻つきの動作の並び（すでに渡した動作も含む）。</param>
public sealed record AgentPlan(string AgentId, PlanStatus Status, IReadOnlyList<TimedAction> Actions)
{
    /// <summary>
    /// 塞がれていて行けない（<see cref="PlanStatus.Blocked"/>）ときの、塞いでいる AGV。ほかの AGV をすべて無視したときの、
    /// 行き先までの一番近い経路の上（行き先を含む）に、計画で止まり続けることになっている AGV（ID の順）。それ以外のときは空。
    /// </summary>
    public IReadOnlyList<string> BlockedBy { get; init; } = [];

    /// <summary>待機パネルに寄り道させたか（寄り道の動作は <see cref="Actions"/> に入っている）。</summary>
    public PlanDetour Detour { get; init; } = new NoDetour();
}

/// <summary>
/// 全台の経路の計画の結果。
/// </summary>
/// <param name="Plans">AGV ごとの計画（頼みの並び順）。</param>
/// <param name="PassingOrder">ノードごとの、通る AGV の順番（交通整理が守らせる）。</param>
public sealed record PlanningResult(IReadOnlyList<AgentPlan> Plans, IReadOnlyDictionary<string, IReadOnlyList<string>> PassingOrder)
{
    /// <summary>互いを塞いで行けない AGV の、寄り道の候補を試し切ったか。</summary>
    public DetourTrials DetourTrials { get; init; } = DetourTrials.Completed;
}

/// <summary>寄り道の候補の試しが、どこまで進んだか。</summary>
/// <param name="IsCutOff">時間の上限（<see cref="PlanningRequest.DetourBudget"/>）で打ち切ったか。</param>
/// <param name="Next">打ち切ったときの、次に試す候補の位置（<see cref="PlanningRequest.FirstDetourCandidate"/> に渡す）。打ち切っていなければ 0。</param>
public sealed record DetourTrials(bool IsCutOff, int Next)
{
    /// <summary>試し切った（候補がなかったときも）。</summary>
    public static DetourTrials Completed { get; } = new(IsCutOff: false, Next: 0);

    /// <summary>時間の上限で打ち切った。</summary>
    public static DetourTrials CutOff(int next) => new(IsCutOff: true, next);
}

/// <summary>
/// 全台の経路を計画する。状態を持たない計算。
/// </summary>
public interface IPathPlanner
{
    PlanningResult Plan(PlanningRequest request);
}
