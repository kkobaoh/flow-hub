using FlowHub.Map;
using FlowHub.Map.Contracts;

namespace FlowHub.Traffic.Contracts;

/// <summary>
/// AGV の状態（ほかのコンテキストから見えるもの）。
/// </summary>
public enum AgvState
{
    /// <summary>位置がわからない。</summary>
    Unregistered,

    /// <summary>位置リセットの完了を待っている。</summary>
    ResettingPosition,

    /// <summary>待機中。</summary>
    Idle,

    /// <summary>走行中。</summary>
    Moving,

    /// <summary>緊急停止中。アラームクリアで続きを走れる。</summary>
    EmergencyStopped,

    /// <summary>異常。位置リセットが必要。</summary>
    Error,
}

/// <summary>
/// マニュアルで、今走らせているもの（docs/domain/traffic.md「コントロールステータス」。走っている途中は、別の指示を受け付けない）。
/// </summary>
public enum ManualActivity
{
    /// <summary>走らせていない（マニュアルでない AGV も、これ）。</summary>
    None,

    /// <summary>行き先へ走らせている（着くまで、ほかの指示を受け付けない）。</summary>
    Destination,

    /// <summary>1つずつの動作を走らせている（並べた動作を走り終えるまで。1つずつの動作は、後ろに並べられる）。</summary>
    Steps,
}

/// <summary>
/// AGV の今の様子。
/// </summary>
/// <param name="Id">AGV の ID。</param>
/// <param name="Position">今の位置と向き（わからないこともある）。</param>
/// <param name="State">状態。</param>
/// <param name="CarrierRaised">キャリアが上がっているか（下がっている間は走れない）。</param>
/// <param name="CumulativeDistanceMm">累計の走行距離。</param>
/// <param name="Control">コントロールステータス。</param>
public sealed record AgvView(AgvSerialNumber Id, AgvPosition Position, AgvState State, bool CarrierRaised, long CumulativeDistanceMm, ControlStatus Control = ControlStatus.Auto)
{
    /// <summary>
    /// AGV が止まれる最初の位置（渡した区間は取り消せないので、走っていれば、その区間を走り終えたところ）。止まっていれば、今の位置。
    /// </summary>
    public AgvPosition StopsAt { get; init; } = Position;

    /// <summary>特殊消耗品受け渡しパネルを走れるか（AGV の種類ごとの設定）。</summary>
    public bool CanTravelSpecialTransfer { get; init; }

    /// <summary>キャリアを上げている途中か、下げている途中か。</summary>
    public bool CarrierMoving { get; init; }

    /// <summary>
    /// 渡した指示（走る、キャリアを上げ下げする）を、まだ終えていないか。緊急停止や異常で、途中で止まっているときも含む
    /// （アラームクリアで続きを始めるか、位置リセットで捨てるまで残る）。
    /// </summary>
    public bool HasUnfinishedCommands { get; init; }

    /// <summary>これから使うことになっているパネル：予約しているパネルと、向かっている（塞がれて待っているときも）行き先。</summary>
    public IReadOnlyList<PanelId> PanelsInUse { get; init; } = [];

    /// <summary>最後に AGV から届いた充電残量（起動してから一度も届いていないこともある）。</summary>
    public BatteryLevel Battery { get; init; } = BatteryLevel.NotReported;

    /// <summary>最後の充電残量の通知で、AGV が知らせた充電しているか。</summary>
    public AgvChargingReport ChargingReport { get; init; } = AgvChargingReport.NotReported;

    /// <summary>充電しているか（AGV の知らせと、充電ピンのあるパネルに止まっている時間から決めたもの）。</summary>
    public AgvChargingStatus Charging { get; init; } = AgvChargingStatus.Unknown;

    /// <summary>予約しているパネル（いるパネルも含む）。</summary>
    public IReadOnlyList<PanelId> ReservedPanels { get; init; } = [];

    /// <summary>
    /// 通信が切れているおそれがあるか（最後に GET か通知が来てから、決めた時間たった。docs/domain/traffic.md「AGV との通信」）。
    /// 新しい搬送の割り当ての候補にしない。また来たら false に戻る。
    /// </summary>
    public bool ContactMaybeLost { get; init; }

    /// <summary>走る予定の経路（今のパネルから行き先まで、通るパネルの順）。AGV に渡した区間と、まだ渡していない区間をつなぐ。走る予定がなければ空。</summary>
    public IReadOnlyList<PanelId> RoutePanels { get; init; } = [];

    /// <summary>マニュアルで、今走らせているもの。</summary>
    public ManualActivity Manual { get; init; }

    /// <summary>走る途中で待っているわけ（画面の AGV のカードに出す。基本の原則5）。</summary>
    public AgvWaiting Waiting { get; init; } = AgvWaiting.None;
}

/// <summary>走る途中で待っているわけ（docs/domain/traffic.md「AGV の走行」。2026-12-05 に決定）。</summary>
public abstract record AgvWaiting
{
    private protected AgvWaiting()
    {
    }

    /// <summary>待っていない。</summary>
    public static AgvWaiting None { get; } = new NotWaiting();

    /// <summary>ほかの AGV に塞がれていて行けない（全台の計画が立てられない）。</summary>
    public static AgvWaiting Blocked { get; } = new BlockedByOthers();

    /// <summary>その AGV が、そのパネルを通る（またはパネルを空ける）のを待っている（全台の計画どおりの順番待ち）。</summary>
    public static AgvWaiting For(AgvSerialNumber agv, PanelId panel) => new WaitingForTurn(agv, panel);
}

/// <summary>待っていない。</summary>
public sealed record NotWaiting : AgvWaiting
{
    internal NotWaiting()
    {
    }
}

/// <summary>ほかの AGV に塞がれていて行けない。</summary>
public sealed record BlockedByOthers : AgvWaiting
{
    internal BlockedByOthers()
    {
    }
}

/// <summary>その AGV が、そのパネルを通るのを待っている。</summary>
public sealed record WaitingForTurn : AgvWaiting
{
    internal WaitingForTurn(AgvSerialNumber agv, PanelId panel)
    {
        ArgumentNullException.ThrowIfNull(agv);
        ArgumentNullException.ThrowIfNull(panel);
        Agv = agv;
        Panel = panel;
    }

    /// <summary>待っている相手。</summary>
    public AgvSerialNumber Agv { get; }

    /// <summary>相手が通るパネル。</summary>
    public PanelId Panel { get; }
}

/// <summary>
/// AGV を動かす頼みの結果。
/// </summary>
public enum MoveResult
{
    /// <summary>動かし始めた。着いたら <see cref="AgvArrived"/> で知らせる。</summary>
    Started,

    /// <summary>すでにそのパネルにいた。すぐに <see cref="AgvArrived"/> で知らせた。</summary>
    AlreadyThere,

    /// <summary>経路が見つからないので、受け付けなかった（画面で知らせる）。</summary>
    NoRoute,

    /// <summary>今は、ほかの AGV に塞がれていて行けない（全台の計画が立てられない）。その場で待ち、計画を立て直すたびに、また試す（行けるようになったら出発する）。</summary>
    Waiting,

    /// <summary>
    /// 全台の計画に入らない AGV（コントロールステータスがオートでも割り当て停止でもない：マニュアル、ロック、切り離し）なので、受け付けなかった。
    /// 行き先も、搬送があることも覚えない。頼んだ側が、わけ（今のコントロールステータス）をログに出す（2026-12-21）。
    /// </summary>
    NotSystemControlled,
}

/// <summary>AGV が知らせた、充電しているか（docs/domain/dispatching.md「充電しているかの見分け方」）。</summary>
public enum AgvChargingReport
{
    /// <summary>知らせていない（最後の充電残量の通知に添えていなかったか、まだ届いていない）。</summary>
    NotReported,

    /// <summary>充電している。</summary>
    Charging,

    /// <summary>充電していない。</summary>
    NotCharging,
}

/// <summary>充電しているか（AGV の知らせと、充電ピンのあるパネルに止まっている時間から決める。docs/domain/dispatching.md「充電しているかの見分け方」）。</summary>
public enum AgvChargingStatus
{
    /// <summary>わからない（AGV が充電しているかを知らせていない）。</summary>
    Unknown,

    /// <summary>充電している。</summary>
    Charging,

    /// <summary>充電していない（充電ピンのあるパネルに止まっていない、止まってから決まった時間がたっていない、満充電）。</summary>
    NotCharging,

    /// <summary>充電できていない（充電ピンのあるパネルに止まって決まった時間たっても、充電していない）。</summary>
    Failed,
}

/// <summary>最後に AGV から届いた充電残量。</summary>
public abstract record BatteryLevel
{
    /// <summary>起動してから一度も届いていない。</summary>
    public static BatteryLevel NotReported { get; } = new BatteryNotReported();

    public static BatteryLevel Of(int percent) => new BatteryReported(percent);
}

/// <summary>起動してから一度も届いていない。</summary>
public sealed record BatteryNotReported : BatteryLevel;

/// <summary>届いた充電残量（%。0〜100）。</summary>
public sealed record BatteryReported : BatteryLevel
{
    public BatteryReported(int Percent)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(Percent);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(Percent, 100);
        this.Percent = Percent;
    }

    public int Percent { get; }
}

/// <summary>AGV の位置（パネルと向き）。</summary>
public abstract record AgvPosition
{
    /// <summary>位置がわからない。</summary>
    public static AgvPosition Unknown { get; } = new UnknownAgvPosition();

    public static AgvPosition At(PanelId panel, Heading heading) => new KnownAgvPosition(panel, heading);
}

/// <summary>位置がわからない。</summary>
public sealed record UnknownAgvPosition : AgvPosition;

/// <summary>パネルと、向いている絶対角度。</summary>
public sealed record KnownAgvPosition(PanelId Panel, Heading Heading) : AgvPosition;
