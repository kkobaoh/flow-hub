namespace FlowHub.Map.Contracts;

/// <summary>
/// パネルの種類。
/// </summary>
public enum PanelType
{
    /// <summary>十字のラインがある、走行用のパネル。</summary>
    Normal,

    /// <summary>装置やステーションと AGV の間で、ものを受け渡すパネル。行き止まり。</summary>
    Transfer,

    /// <summary>待避するためのパネル。行き止まり。</summary>
    Standby,

    /// <summary>
    /// 特殊消耗品受け渡しパネル。特殊な受け渡し部で、ものを受け渡す。通過でき（行き止まりではない）、中で回転できる。
    /// 専用の AGV しか走れず、キャリアを下ろす角度が決まっている。充電ピンは設置できない。
    /// </summary>
    SpecialTransfer,
}

/// <summary>
/// パネル。
/// </summary>
/// <param name="Id">パネルの ID。</param>
/// <param name="Type">パネルの種類。</param>
/// <param name="HasChargingPin">充電ピンを設置しているか。受け渡しパネルと待機パネルにだけ設置できる。</param>
public sealed record Panel(PanelId Id, PanelType Type, bool HasChargingPin)
{
    /// <summary>キャリアを下ろす角度（特殊消耗品受け渡しパネルだけが持つ）。</summary>
    public LoweringHeading CarrierLoweringHeading { get; init; } = LoweringHeading.None;

    /// <summary>ものを受け渡すパネル（受け渡しパネルと、特殊消耗品受け渡しパネル）か。</summary>
    public bool IsTransfer => Type is PanelType.Transfer or PanelType.SpecialTransfer;

    /// <summary>
    /// 行き止まりのパネル（前進でのみ入れて、後退でのみ出られる。中では回転できない）か。
    /// </summary>
    public bool IsDeadEnd => Type is PanelType.Transfer or PanelType.Standby;
}

/// <summary>キャリアを下ろす角度（特殊消耗品受け渡しパネルだけが持つ）。</summary>
public abstract record LoweringHeading
{
    /// <summary>決まっていない（特殊消耗品受け渡しパネルでない）。</summary>
    public static LoweringHeading None { get; } = new NoLoweringHeading();

    public static LoweringHeading At(Heading heading) => new LoweringHeadingAt(heading);
}

/// <summary>決まっていない（特殊消耗品受け渡しパネルでない）。</summary>
public sealed record NoLoweringHeading : LoweringHeading;

/// <summary>キャリアを下ろす角度。</summary>
public sealed record LoweringHeadingAt(Heading Heading) : LoweringHeading;
