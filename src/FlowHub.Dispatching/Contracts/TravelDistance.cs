using FlowHub.Map.Contracts;

namespace FlowHub.Dispatching.Contracts;

/// <summary>
/// パネルからパネルへの経路の距離の見積もり（マップのつながりの距離の合計。一方通行は守る）。AGV の種類や向きにはよらない。
/// </summary>
public abstract record TravelDistance
{
    private protected TravelDistance()
    {
    }

    /// <summary>経路がない（行けない）。始まりの AGV の位置がわからないときも。</summary>
    public static TravelDistance Unreachable { get; } = new UnreachableDistance();

    /// <param name="millimeters">経路の距離（0 以上）。</param>
    public static TravelDistance Of(int millimeters) => new ReachableDistance(millimeters);
}

/// <summary>行ける。</summary>
public sealed record ReachableDistance : TravelDistance
{
    internal ReachableDistance(int millimeters)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(millimeters);
        Millimeters = millimeters;
    }

    /// <summary>経路の距離（mm）。</summary>
    public int Millimeters { get; }
}

/// <summary>行けない。</summary>
public sealed record UnreachableDistance : TravelDistance
{
    internal UnreachableDistance()
    {
    }
}

/// <summary>距離を測り始めるところ。</summary>
public abstract record DistanceStart
{
    private protected DistanceStart()
    {
    }

    /// <summary>パネルから。</summary>
    public static DistanceStart FromPanel(PanelId panel) => new DistanceFromPanel(panel);

    /// <summary>その搬送で積んだものを、積んだまま止まっている AGV の、止まる（止まった）パネルから。</summary>
    public static DistanceStart FromAgvHolding(TransportId loadedBy) => new DistanceFromAgvHolding(loadedBy);
}

/// <summary>パネルから。</summary>
public sealed record DistanceFromPanel : DistanceStart
{
    internal DistanceFromPanel(PanelId panel)
    {
        ArgumentNullException.ThrowIfNull(panel);
        Panel = panel;
    }

    public PanelId Panel { get; }
}

/// <summary>積んだまま止まっている AGV から。</summary>
public sealed record DistanceFromAgvHolding : DistanceStart
{
    internal DistanceFromAgvHolding(TransportId loadedBy) => LoadedBy = loadedBy;

    public TransportId LoadedBy { get; }
}
