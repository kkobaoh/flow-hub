namespace FlowHub.PathPlanning.Contracts;

/// <summary>
/// 計画のためのノード（マップのパネル）。
/// </summary>
/// <param name="CanRotate">その場で回転できるか（行き止まりのパネルでは回転できない）。</param>
/// <param name="ForwardEntryOnly">前進でしか入れないか（行き止まりのパネル）。</param>
/// <param name="BackwardExitOnly">後退でしか出られないか（行き止まりのパネル）。</param>
/// <param name="IsStandby">待機パネルか（通り道を塞いでいる、行き先のない AGV をどかす先の候補）。</param>
public sealed record PlanningNode(string Id, bool CanRotate, bool ForwardEntryOnly, bool BackwardExitOnly, bool IsStandby = false);

/// <summary>
/// 計画のためのつながり（隣り合うパネルの間のライン）。
/// </summary>
public sealed record PlanningEdge
{
    /// <param name="DistanceMm">十字と十字の間の距離（1以上）。</param>
    /// <param name="Heading">From から To へ進むときの絶対角度（0〜359）。</param>
    /// <param name="OneWay">From から To への一方通行か。</param>
    public PlanningEdge(string From, string To, int DistanceMm, int Heading, bool OneWay)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(DistanceMm);
        Degrees.ThrowIfOutOfRange(Heading);

        this.From = From;
        this.To = To;
        this.DistanceMm = DistanceMm;
        this.Heading = Heading;
        this.OneWay = OneWay;
    }

    public string From { get; }

    public string To { get; }

    public int DistanceMm { get; }

    public int Heading { get; }

    public bool OneWay { get; }
}

/// <summary>
/// 計画のためのマップ（ノードとつながり）。ルーティングには依存せず、自分専用の形で持つ。
/// </summary>
public sealed class PlanningMap
{
    private readonly HashSet<string> _ids;

    /// <summary>ノードを取り除いたマップ（そのノードにつながる辺も取り除く）。</summary>
    internal PlanningMap Without(IEnumerable<string> removed)
    {
        var remove = removed.ToHashSet();
        return new PlanningMap(
            Nodes.Where(node => !remove.Contains(node.Id)),
            Edges.Where(edge => !remove.Contains(edge.From) && !remove.Contains(edge.To)));
    }

    public PlanningMap(IEnumerable<PlanningNode> nodes, IEnumerable<PlanningEdge> edges)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        ArgumentNullException.ThrowIfNull(edges);

        Nodes = nodes.ToArray();
        Edges = edges.ToArray();
        _ids = [];
        foreach (var node in Nodes)
        {
            if (!_ids.Add(node.Id))
            {
                throw new ArgumentException($"ノード {node.Id} が重複しています。", nameof(nodes));
            }
        }

        foreach (var edge in Edges)
        {
            if (!_ids.Contains(edge.From) || !_ids.Contains(edge.To))
            {
                throw new ArgumentException($"つながり {edge.From}-{edge.To} が、ないノードを指しています。", nameof(edges));
            }
        }
    }

    public IReadOnlyList<PlanningNode> Nodes { get; }

    public IReadOnlyList<PlanningEdge> Edges { get; }

    public bool Contains(string nodeId) => _ids.Contains(nodeId);
}

/// <summary>
/// AGV の姿勢（いるノードと、向いている絶対角度）。
/// </summary>
public sealed record AgentPose
{
    public AgentPose(string NodeId, int Heading)
    {
        Degrees.ThrowIfOutOfRange(Heading);
        this.NodeId = NodeId;
        this.Heading = Heading;
    }

    public string NodeId { get; }

    public int Heading { get; }
}

/// <summary>
/// AGV の動きの速さ（所要時間の計算に使う）。
/// </summary>
public sealed record AgentMotion
{
    public AgentMotion(double ForwardSpeedMmPerSecond, double BackwardSpeedMmPerSecond, double RotationSpeedDegreesPerSecond)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(ForwardSpeedMmPerSecond);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(BackwardSpeedMmPerSecond);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(RotationSpeedDegreesPerSecond);

        this.ForwardSpeedMmPerSecond = ForwardSpeedMmPerSecond;
        this.BackwardSpeedMmPerSecond = BackwardSpeedMmPerSecond;
        this.RotationSpeedDegreesPerSecond = RotationSpeedDegreesPerSecond;
    }

    public double ForwardSpeedMmPerSecond { get; }

    public double BackwardSpeedMmPerSecond { get; }

    public double RotationSpeedDegreesPerSecond { get; }
}

/// <summary>
/// AGV の行き先があるか。
/// </summary>
public abstract record PlanningGoal
{
    /// <summary>行き先がない（搬送も移動もない）。</summary>
    public static PlanningGoal None { get; } = new NoGoal();
}

/// <summary>行き先がない（搬送も移動もない）。今いるノードに止まり続ける。</summary>
public sealed record NoGoal : PlanningGoal;

/// <summary>
/// AGV の行き先。
/// </summary>
/// <param name="Heading">着いたときの向き（どの向きでもよいか、決まった絶対角度か）。</param>
public sealed record AgentGoal(string NodeId, ArrivalHeading Heading) : PlanningGoal;

/// <summary>
/// 行き先に着いたときの向き。
/// </summary>
public abstract record ArrivalHeading
{
    /// <summary>どの向きでもよい。</summary>
    public static ArrivalHeading Any { get; } = new AnyArrivalHeading();

    /// <summary>決まった絶対角度（0〜359）。</summary>
    public static ArrivalHeading Exactly(int degrees) => new ExactArrivalHeading(degrees);

    /// <summary>その向きで着いてよいか。</summary>
    public abstract bool Accepts(int heading);
}

/// <summary>どの向きでもよい。</summary>
public sealed record AnyArrivalHeading : ArrivalHeading
{
    public override bool Accepts(int heading) => true;
}

/// <summary>決まった絶対角度で着く。</summary>
public sealed record ExactArrivalHeading : ArrivalHeading
{
    /// <param name="Degrees">絶対角度（0〜359）。</param>
    public ExactArrivalHeading(int Degrees)
    {
        Contracts.Degrees.ThrowIfOutOfRange(Degrees);
        this.Degrees = Degrees;
    }

    public int Degrees { get; }

    public override bool Accepts(int heading) => heading == Degrees;
}

/// <summary>
/// 必要時刻までの残り時間があるか。
/// </summary>
public abstract record DueTime
{
    /// <summary>必要時刻のない移動（充電に向かう、待機パネルへどくなど）。</summary>
    public static DueTime None { get; } = new NoDueTime();

    /// <summary>必要時刻までの残り時間（計画を立てる時点から。過ぎていれば負）。</summary>
    public static DueTime In(TimeSpan remaining) => new DueIn(remaining);
}

/// <summary>必要時刻のない移動。</summary>
public sealed record NoDueTime : DueTime;

/// <summary>必要時刻までの残り時間（計画を立てる時点から。過ぎていれば負）。</summary>
public sealed record DueIn(TimeSpan Remaining) : DueTime;

/// <summary>
/// 計画に入れる AGV。
/// </summary>
/// <param name="Id">AGV の ID。</param>
/// <param name="Pose">今の姿勢（渡した動作をすべて終えたあとではなく、今いるところ）。</param>
/// <param name="Goal">行き先。搬送も移動もなければ <see cref="PlanningGoal.None"/>。</param>
/// <param name="Committed">すでに AGV に渡した動作のうち、まだ終えていないもの（取り消せないので、計画で動かさない）。</param>
/// <param name="Movable">行き先がないときに、通り道を塞いでいたら待機パネルへ動かしてよいか（動かせる状況か）。</param>
public sealed record PlanningAgent(
    string Id,
    AgentPose Pose,
    AgentMotion Motion,
    PlanningGoal Goal,
    IReadOnlyList<AgentAction> Committed,
    bool Movable)
{
    /// <summary>
    /// 必要時刻までの残り時間。計画の改善で、必要時刻に対する遅れを数えるのに使う。
    /// </summary>
    public DueTime Due { get; init; } = DueTime.None;

    /// <summary>
    /// 計画の改善で、順番を入れ替えないか（頼みの並び順の位置のまま計画する）。
    /// 通り道を塞いでいる AGV の繰り上げでは、前に入られることがある。
    /// </summary>
    public bool KeepOrder { get; init; }

    /// <summary>
    /// その AGV が入れないノード（走れないパネル）。経路にも、待機パネルへどかす先にも使わない。今いるノードからは出られる。
    /// </summary>
    public IReadOnlySet<string> ForbiddenNodes { get; init; } = new HashSet<string>();

    /// <summary>
    /// 行き先へ行けないまま、ほかの AGV を塞いでいたら、待機パネルへ退かせてよいか（行き先は変えず、行けるようになったら向かわせる）。
    /// </summary>
    public bool MayYield { get; init; }
}

/// <summary>
/// 計画で動かせない AGV（止まっている、ロック中、マニュアル中など）が塞いでいるノード。
/// </summary>
public sealed record PlanningObstacle
{
    /// <param name="OccupiedNodes">塞いでいるノード（パネルとパネルの間で止まっていれば、両側の2つ）。</param>
    public PlanningObstacle(string AgentId, IReadOnlyList<string> OccupiedNodes)
    {
        ArgumentNullException.ThrowIfNull(OccupiedNodes);
        if (OccupiedNodes.Count == 0)
        {
            throw new ArgumentException("障害物は、1つ以上のノードを塞ぎます。", nameof(OccupiedNodes));
        }

        this.AgentId = AgentId;
        this.OccupiedNodes = OccupiedNodes;
    }

    public string AgentId { get; }

    public IReadOnlyList<string> OccupiedNodes { get; }
}

/// <summary>
/// 全台の経路の計画の頼み。
/// </summary>
public sealed record PlanningRequest
{
    /// <param name="Agents">計画に入れる AGV。**並び順が、計画の順番**（先の AGV から経路を決める）。</param>
    /// <param name="Obstacles">計画で動かせない AGV が塞いでいるノード。</param>
    /// <param name="ImprovementBudget">止まらない計画ができたあと、改善にかけてよい時間の上限（0以上）。</param>
    /// <param name="Horizon">計画する時間の長さの上限（0より大きい）。これまでに行き先に着けなければ、塞がれていて行けないとする。</param>
    public PlanningRequest(
        PlanningMap Map, IReadOnlyList<PlanningAgent> Agents, IReadOnlyList<PlanningObstacle> Obstacles, TimeSpan ImprovementBudget, TimeSpan Horizon)
    {
        ArgumentNullException.ThrowIfNull(Map);
        ArgumentNullException.ThrowIfNull(Agents);
        ArgumentNullException.ThrowIfNull(Obstacles);
        ArgumentOutOfRangeException.ThrowIfLessThan(ImprovementBudget, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(Horizon, TimeSpan.Zero);

        var ids = new HashSet<string>();
        foreach (var agent in Agents)
        {
            if (!ids.Add(agent.Id))
            {
                throw new ArgumentException($"AGV {agent.Id} が二度出てきます。", nameof(Agents));
            }

            EnsureNode(Map, agent.Pose.NodeId, nameof(Agents));
            if (agent.Goal is AgentGoal goal)
            {
                EnsureNode(Map, goal.NodeId, nameof(Agents));
            }
        }

        foreach (var node in Obstacles.SelectMany(o => o.OccupiedNodes))
        {
            EnsureNode(Map, node, nameof(Obstacles));
        }

        this.Map = Map;
        this.Agents = Agents;
        this.Obstacles = Obstacles;
        this.ImprovementBudget = ImprovementBudget;
        this.Horizon = Horizon;
    }

    public PlanningMap Map { get; }

    public IReadOnlyList<PlanningAgent> Agents { get; }

    public IReadOnlyList<PlanningObstacle> Obstacles { get; }

    public TimeSpan ImprovementBudget { get; }

    public TimeSpan Horizon { get; }

    /// <summary>
    /// 互いを塞いで行けない AGV の、寄り道の候補を試してよい時間の上限（計画を始めてから。0以上）。省略したら、上限なし。
    /// 過ぎていても、候補を1つは試す（いつまでも試さないままにしないため）。
    /// </summary>
    public TimeSpan DetourBudget
    {
        get;
        init
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, TimeSpan.Zero);
            field = value;
        }
    } = TimeSpan.MaxValue;

    /// <summary>何番目の寄り道の候補から試すか（0 から。候補の数を超えたら、はじめに戻って数える）。前の計画を打ち切った続きから試すのに使う。</summary>
    public int FirstDetourCandidate
    {
        get;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            field = value;
        }
    }

    private static void EnsureNode(PlanningMap map, string nodeId, string parameterName)
    {
        if (!map.Contains(nodeId))
        {
            throw new ArgumentException($"ノード {nodeId} はマップにありません。", parameterName);
        }
    }
}
