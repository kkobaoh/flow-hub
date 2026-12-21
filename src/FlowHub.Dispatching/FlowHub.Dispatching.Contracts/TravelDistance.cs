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

    /// <summary>パネルから、そのキャリアの種類を付けた AGV で運ぶとき。</summary>
    public static DistanceStart FromPanel(PanelId panel, CarrierTypeId carrier) => new DistanceFromPanel(panel, carrier);

    /// <summary>
    /// その搬送で積んだものを、積んだまま止まっている AGV の、止まる（止まった）パネルから。
    /// 運ぶのはその AGV なので、キャリアの種類は聞かない（その AGV のものを使う。2026-12-09 に決定）。
    /// </summary>
    public static DistanceStart FromAgvHolding(TransportId loadedBy) => new DistanceFromAgvHolding(loadedBy);
}

/// <summary>パネルから、そのキャリアの種類を付けた AGV で運ぶとき。</summary>
public sealed record DistanceFromPanel : DistanceStart
{
    internal DistanceFromPanel(PanelId panel, CarrierTypeId carrier)
    {
        ArgumentNullException.ThrowIfNull(panel);
        ArgumentNullException.ThrowIfNull(carrier);
        Panel = panel;
        Carrier = carrier;
    }

    public PanelId Panel { get; }

    /// <summary>運ぶキャリアの種類。</summary>
    public CarrierTypeId Carrier { get; }
}

/// <summary>積んだまま止まっている AGV から。</summary>
public sealed record DistanceFromAgvHolding : DistanceStart
{
    internal DistanceFromAgvHolding(TransportId loadedBy) => LoadedBy = loadedBy;

    public TransportId LoadedBy { get; }
}

/// <summary>まとめて見積もる距離の1件（どこから、どのパネルへ）。</summary>
public sealed record DistanceRequest
{
    public DistanceRequest(DistanceStart From, PanelId To)
    {
        ArgumentNullException.ThrowIfNull(From);
        ArgumentNullException.ThrowIfNull(To);
        this.From = From;
        this.To = To;
    }

    public DistanceStart From { get; }

    public PanelId To { get; }
}
