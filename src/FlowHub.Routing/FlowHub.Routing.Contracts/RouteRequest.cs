
namespace FlowHub.Routing.Contracts;

/// <summary>
/// AGV の姿勢（いるノードと、向いている絶対角度）。
/// </summary>
public sealed record Pose
{
    public Pose(string NodeId, int Heading)
    {
        Angles.ThrowIfOutOfRange(Heading);
        ArgumentException.ThrowIfNullOrWhiteSpace(NodeId);
        this.NodeId = NodeId;
        this.Heading = Heading;
    }

    public string NodeId { get; }

    public int Heading { get; }
}

/// <summary>
/// AGV の動きの速さ。移動コスト（所要時間）の計算に使う。
/// </summary>
public sealed record MotionProfile
{
    public MotionProfile(double ForwardSpeedMmPerSecond, double BackwardSpeedMmPerSecond, double RotationSpeedDegreesPerSecond)
    {
        this.ForwardSpeedMmPerSecond = ForwardSpeedMmPerSecond;
        this.BackwardSpeedMmPerSecond = BackwardSpeedMmPerSecond;
        this.RotationSpeedDegreesPerSecond = RotationSpeedDegreesPerSecond;
    }

    /// <summary>前進の速さ（mm/秒）。正の値。</summary>
    public double ForwardSpeedMmPerSecond { get; init => field = Positive(value); }

    /// <summary>後退の速さ（mm/秒）。正の値。</summary>
    public double BackwardSpeedMmPerSecond { get; init => field = Positive(value); }

    /// <summary>回転の速さ（度/秒）。正の値。</summary>
    public double RotationSpeedDegreesPerSecond { get; init => field = Positive(value); }

    /// <summary>動作の所要時間（秒）を、足しても誤差の出ない tick（100ナノ秒）の整数にする。</summary>
    internal static long TicksOf(double seconds) => (long)Math.Round(seconds * TimeSpan.TicksPerSecond);

    private static double Positive(double value, [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(value))] string? paramName = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value, paramName);
        if (!double.IsFinite(value))
        {
            // 無限大や NaN は、所要時間の計算を壊す（0 になる、比べられない）
            throw new ArgumentOutOfRangeException(paramName, value, "速さは、有限の正の値にしてください。");
        }

        return value;
    }
}

/// <summary>
/// 経路探索の依頼。
/// </summary>
/// <param name="Graph">探索するグラフ。</param>
/// <param name="Start">出発の姿勢。</param>
/// <param name="GoalNodeId">ゴールのノード。</param>
/// <param name="GoalHeading">ゴールで向いていてほしい向き（どの向きでもよいか、決まった絶対角度か）。</param>
/// <param name="Motion">AGV の動きの速さ。</param>
public sealed record RouteRequest(RouteGraph Graph, Pose Start, string GoalNodeId, GoalHeading GoalHeading, MotionProfile Motion);

/// <summary>
/// ゴールで向いていてほしい向き。
/// </summary>
public abstract record GoalHeading
{
    /// <summary>どの向きでもよい。</summary>
    public static GoalHeading Any { get; } = new AnyGoalHeading();

    /// <summary>決まった絶対角度（0〜359）。</summary>
    public static GoalHeading Exactly(int degrees) => new ExactGoalHeading(degrees);

    /// <summary>その向きで着いてよいか。</summary>
    public abstract bool Accepts(int heading);
}

/// <summary>どの向きでもよい。</summary>
public sealed record AnyGoalHeading : GoalHeading
{
    public override bool Accepts(int heading) => true;
}

/// <summary>決まった絶対角度で着く。</summary>
public sealed record ExactGoalHeading : GoalHeading
{
    /// <param name="Degrees">絶対角度（0〜359）。</param>
    public ExactGoalHeading(int Degrees)
    {
        Angles.ThrowIfOutOfRange(Degrees);
        this.Degrees = Degrees;
    }

    public int Degrees { get; }

    public override bool Accepts(int heading) => heading == Degrees;
}
