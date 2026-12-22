using FlowHub.Dispatching.Contracts;
using FlowHub.Traffic;
using FlowHub.Traffic.Contracts;

namespace FlowHub.Api.Composition.Screens;

/// <summary>
/// 画面へ送る、すべての AGV の様子。変わるたびに番号を進める。
/// </summary>
/// <param name="Version">様子の番号。1から始まり、変わるたびに1つ進む。</param>
/// <param name="Agvs">AGV ごとの様子（ID の順）。</param>
internal sealed record AgvsSnapshot(long Version, IReadOnlyList<AgvSnapshot> Agvs);

/// <summary>
/// 画面へ送る、割り当て済みの搬送。
/// </summary>
/// <param name="Id">搬送の番号。</param>
/// <param name="From">搬送元の名前（受け渡しの相手。ものを積んだまま止まっていた AGV 自身なら、その AGV）。</param>
/// <param name="To">搬送先の名前（受け渡しの相手）。</param>
/// <param name="Stage">段階。<c>movingToSource</c>、<c>loweringAtSource</c>、<c>transferringAtSource</c>、<c>raisingAtSource</c>、<c>movingToDestination</c>、<c>loweringAtDestination</c>、<c>transferringAtDestination</c>、<c>raisingAtDestination</c>、<c>interrupted</c>。</param>
/// <param name="Paused">一時停止しているか。</param>
internal sealed record AgvTransportSnapshot(long Id, string From, string To, string Stage, bool Paused)
{
    /// <summary>ワークの搬送なら、運んでいるワークの ID。ワークの搬送でなければ null。</summary>
    public string? Work { get; init; }
}

/// <summary>
/// 画面へ送る、走る途中で待っているわけ。
/// </summary>
/// <param name="Kind"><c>none</c>（待っていない）、<c>blocked</c>（塞がれて行けない）、<c>turn</c>（順番待ち）。</param>
/// <param name="Agv">順番待ちで待っている相手。順番待ちでなければ null。</param>
/// <param name="Panel">相手が通るパネル。順番待ちでなければ null。</param>
internal sealed record AgvWaitingSnapshot(string Kind, string? AgvSerialNumber, string? Panel)
{
    public static AgvWaitingSnapshot None { get; } = new("none", null, null);

    public static AgvWaitingSnapshot From(AgvWaiting waiting) => waiting switch
    {
        NotWaiting => None,
        BlockedByOthers => new("blocked", null, null),
        WaitingForTurn turn => new("turn", turn.Agv.Value, turn.Panel.Value),
        _ => throw new ArgumentOutOfRangeException(nameof(waiting), waiting, "知らない待ち方です。"),
    };
}

/// <summary>
/// 画面へ送る、1台の AGV の様子。言葉は画面の側と合わせる。並びは中身で比べる（変わったときだけ送るため）。
/// </summary>
/// <param name="Id">AGV の ID。</param>
/// <param name="Panel">いるパネル。位置がわからなければ null。</param>
/// <param name="Heading">向いている角度（0〜359、北が0で時計回り）。位置がわからなければ null。</param>
/// <param name="State">状態。<c>unregistered</c>（位置がわからない）、<c>resettingPosition</c>、<c>idle</c>、<c>moving</c>、<c>emergencyStopped</c>、<c>error</c>。</param>
/// <param name="Control">コントロールステータス。<c>auto</c>、<c>assignmentPaused</c>、<c>manual</c>、<c>locked</c>、<c>detached</c>。</param>
/// <param name="CarrierMoving">キャリアを上げ下げしている途中か。</param>
/// <param name="BatteryPercent">最後に届いた充電残量（%）。まだ届いていなければ null。</param>
internal sealed record AgvSnapshot(string SerialNumber, string? Panel, int? Heading, string State, string Control, bool CarrierMoving, int? BatteryPercent)
{
    /// <summary>予約しているパネル（いるパネルも含む）。</summary>
    public IReadOnlyList<string> ReservedPanels { get; init; } = [];

    /// <summary>走る予定の経路（今のパネルから行き先まで、通るパネルの順）。走る予定がなければ空。</summary>
    public IReadOnlyList<string> Route { get; init; } = [];

    /// <summary>割り当て済みの搬送。なければ null（隠したときも null。<see cref="TransportHidden"/>）。</summary>
    public AgvTransportSnapshot? Transport { get; init; }

    /// <summary>
    /// 搬送の閲覧がなくて、搬送を隠したか（隠した印）。隠したときは、搬送が「ない」のではなく「見せていない」（docs/screens.md「共通の認可規則」）。
    /// </summary>
    public bool TransportHidden { get; private init; }

    /// <summary>搬送を隠した様子（搬送の閲覧がない人へ送る）。</summary>
    public AgvSnapshot WithoutTransport() => this with { Transport = null, TransportHidden = true };

    /// <summary>マニュアルで、今走らせているもの。<c>none</c>、<c>destination</c>（行き先へ）、<c>steps</c>（1つずつの動作）。</summary>
    public string Manual { get; init; } = "none";

    /// <summary>走る途中で待っているわけ。</summary>
    public AgvWaitingSnapshot Waiting { get; init; } = AgvWaitingSnapshot.None;

    /// <summary>充電しているか。<c>charging</c>（充電している）、<c>failed</c>（充電できていない）、<c>unknown</c>（わからないか、充電していない）。</summary>
    public string Charging { get; init; } = "unknown";

    /// <summary>通信が切れているおそれがあるか（決めた時間、GET も通知も来ていない。新しい搬送を割り当てない）。</summary>
    public bool ContactMaybeLost { get; init; }

    /// <summary>交通整理の AGV の様子と、配車の割り当て済みの搬送を、画面へ送る形にする。</summary>
    /// <param name="assignment">その AGV に割り当てている搬送。なければ null。</param>
    /// <param name="endpointName">受け渡しの相手の参照を、画面に出す名前にする（消耗品の管理が書き方を知っている）。</param>
    /// <param name="workOf">ワークの搬送なら、運んでいるワークの ID（ワークの搬送でなければ null）。</param>
    public static AgvSnapshot From(AgvView view, AgvAssignment? assignment, Func<string, string> endpointName, Func<TransportId, string?>? workOf = null)
    {
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(endpointName);
        return new AgvSnapshot(
            view.Id.Value,
            view.Position is KnownAgvPosition panel ? panel.Panel.Value : null,
            view.Position is KnownAgvPosition heading ? heading.Heading.Degrees : null,
            StateText(view.State),
            ControlText(view.Control),
            view.CarrierMoving,
            view.Battery is BatteryReported battery ? battery.Percent : null)
        {
            ReservedPanels = [.. view.ReservedPanels.Select(p => p.Value)],
            Route = [.. view.RoutePanels.Select(p => p.Value)],
            Transport = assignment is null ? null : TransportOf(assignment, endpointName) with { Work = workOf?.Invoke(assignment.Transport) },
            Manual = ManualText(view.Manual),
            Waiting = AgvWaitingSnapshot.From(view.Waiting),
            Charging = ChargingText(view.Charging),
            ContactMaybeLost = view.ContactMaybeLost,
        };
    }

    public bool Equals(AgvSnapshot? other) =>
        other is not null
        && SerialNumber == other.SerialNumber
        && Panel == other.Panel
        && Heading == other.Heading
        && State == other.State
        && Control == other.Control
        && CarrierMoving == other.CarrierMoving
        && BatteryPercent == other.BatteryPercent
        && ReservedPanels.SequenceEqual(other.ReservedPanels)
        && Route.SequenceEqual(other.Route)
        && Equals(Transport, other.Transport)
        && TransportHidden == other.TransportHidden
        && Manual == other.Manual
        && Waiting == other.Waiting
        && Charging == other.Charging
        && ContactMaybeLost == other.ContactMaybeLost;

    public override int GetHashCode() => HashCode.Combine(SerialNumber, Panel, Heading, State, Control, CarrierMoving, BatteryPercent, Transport);

    private static string ChargingText(AgvChargingStatus charging) => charging switch
    {
        AgvChargingStatus.Charging => "charging",
        AgvChargingStatus.Failed => "failed",
        AgvChargingStatus.NotCharging or AgvChargingStatus.Unknown => "unknown",
        _ => throw new ArgumentOutOfRangeException(nameof(charging), charging, "知らない充電の状態です。"),
    };

    private static AgvTransportSnapshot TransportOf(AgvAssignment assignment, Func<string, string> endpointName) =>
        new(
            assignment.Transport.Value,
            TransportTexts.SourceName(assignment.Source, endpointName),
            endpointName(assignment.DestinationEndpoint),
            TransportTexts.Stage(assignment.Stage),
            assignment.Paused);

    private static string StateText(AgvState state) => state switch
    {
        AgvState.Unregistered => "unregistered",
        AgvState.ResettingPosition => "resettingPosition",
        AgvState.Idle => "idle",
        AgvState.Moving => "moving",
        AgvState.EmergencyStopped => "emergencyStopped",
        AgvState.Error => "error",
        _ => throw new ArgumentOutOfRangeException(nameof(state), state, "知らない AGV の状態です。"),
    };

    private static string ManualText(ManualActivity manual) => manual switch
    {
        ManualActivity.None => "none",
        ManualActivity.Destination => "destination",
        ManualActivity.Steps => "steps",
        _ => throw new ArgumentOutOfRangeException(nameof(manual), manual, "知らないマニュアルの様子です。"),
    };

    internal static string ControlText(ControlStatus control) => control switch
    {
        ControlStatus.Auto => "auto",
        ControlStatus.AssignmentPaused => "assignmentPaused",
        ControlStatus.Manual => "manual",
        ControlStatus.Locked => "locked",
        ControlStatus.Detached => "detached",
        _ => throw new ArgumentOutOfRangeException(nameof(control), control, "知らないコントロールステータスです。"),
    };
}
