using FlowHub.AgvSimulator;
using FlowHub.Api.Composition;
using FlowHub.Map.Contracts;
using FlowHub.Traffic.Application;
using FlowHub.Traffic.Contracts;

namespace FlowHub.LayoutSimulator;

/// <summary>
/// 1台の AGV の動き（<see cref="SimulatedAgv"/>）を、交通整理の AGV の窓口（<see cref="AgvLink"/>）に、HTTP を通さずにつなぐ。
/// コマンドを取り出して AGV に渡し、AGV が出した通知を窓口へ知らせる。
/// 本物（HTTP の窓口）と同じく、やり取り1つごとに、システムの後始末（イベントを届ける）をする。
/// </summary>
internal sealed class AgvBridge(AgvSerialNumber id, AgvLink link, SimulatedAgv agv, Func<CancellationToken, Task> afterWork)
{
    private long _lastReceived = -1;

    /// <summary>切り離しの AGV を、決めた場所に置いてオートに戻し、つなぐ（位置リセットのコマンドが AGV に届き、終えると充電残量も知らせる）。</summary>
    /// <exception cref="ScenarioMismatchException">その場所に置くのを断られたとき（マップにないパネル、合わない向き、ほかの AGV がいる）。1台少ないまま流すと、数字が案と違うものになるため。</exception>
    public static async Task<AgvBridge> PlaceAsync(FlowHubSystem system, AgvLink link, AgvPlacement placement, AgvSimulatorOptions motion, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var id = new AgvSerialNumber(placement.SerialNumber);
        var reset = PositionReset.To(new PanelId(placement.Panel), new Heading(placement.Heading));
        bool accepted;
        try
        {
            accepted = await system.Dispatching.ChangeControlStatusAsync(id, ControlStatus.Auto, reset, cancellationToken).ConfigureAwait(false);
        }
        catch (ArgumentException e)
        {
            throw new ScenarioMismatchException($"agvs：{placement.SerialNumber} をパネル {placement.Panel} に置けませんでした（{e.Message}）。", e); // マップにないパネル、行き止まりに合わない向き
        }

        return accepted
            ? new AgvBridge(id, link, new SimulatedAgv(motion, now), system.AfterWorkAsync)
            : throw new ScenarioMismatchException($"agvs：{placement.SerialNumber} をパネル {placement.Panel} に置けませんでした（ほかの AGV が、そのパネルを予約しています）。");
    }

    public AgvSerialNumber Id => id;

    /// <summary>次に AGV が知らせることがある時刻（なければ null）。</summary>
    public DateTimeOffset? NextDue => agv.NextDue;

    /// <summary>まだ受け取っていないコマンドを取り出して AGV に渡し、すぐ出る通知を知らせる。</summary>
    /// <returns>コマンドがあったか。</returns>
    public async Task<bool> TakeCommandsAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var commands = await link.TakeCommandsAsync(id, _lastReceived, cancellationToken).ConfigureAwait(false);
        await afterWork(cancellationToken).ConfigureAwait(false);
        if (commands.Count == 0)
        {
            return false;
        }

        _lastReceived = commands.Max(c => c.Number);
        await ReportAsync(agv.Receive(commands.Select(ToAgv), now), cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <summary>AGV の時刻を進め、その時刻までに終えた動作の完了などを知らせる。</summary>
    /// <returns>知らせることがあったか。</returns>
    public async Task<bool> AdvanceAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var notifications = agv.Advance(now);
        await ReportAsync(notifications, cancellationToken).ConfigureAwait(false);
        return notifications.Count > 0;
    }

    private async Task ReportAsync(IReadOnlyList<AgvNotification> notifications, CancellationToken cancellationToken)
    {
        foreach (var notification in notifications)
        {
            await link.ReportAsync(id, ToReport(notification), cancellationToken).ConfigureAwait(false);
            await afterWork(cancellationToken).ConfigureAwait(false);
        }
    }

    private static AgvCommand ToAgv(AgvOutgoingCommand command) => command switch
    {
        AgvMotionCommand motion => new MotionCommand(motion.Number, [.. motion.Steps.Select(ToAgv)]),
        AgvEmergencyStopCommand => new EmergencyStopCommand(command.Number),
        AgvAlarmClearCommand => new AlarmClearCommand(command.Number),
        AgvPositionResetCommand reset => new PositionResetCommand(reset.Number, reset.Panel.Value, reset.Heading.Degrees),
        AgvLowerCarrierCommand lower => new LowerCarrierCommand(lower.Number, lower.Height switch
        {
            LowerCarrierTo to => to.HeightMm,
            MeasureCarrierHeight => null,
            _ => throw new InvalidOperationException($"知らないキャリアの下げ方です（{lower.Height.GetType().Name}）。"),
        }),
        AgvRaiseCarrierCommand => new RaiseCarrierCommand(command.Number),
        _ => throw new InvalidOperationException($"知らないコマンドです（{command.GetType().Name}）。"),
    };

    private static MotionStep ToAgv(AgvStep step) => step switch
    {
        AgvForwardStep forward => new MoveStep(MoveDirection.Forward, forward.DistanceMm, forward.To.Value),
        AgvBackwardStep backward => new MoveStep(MoveDirection.Backward, backward.DistanceMm, backward.To.Value),
        AgvRotateStep rotate => new RotateStep(rotate.Heading.Degrees),
        AgvFreeRotateStep rotate => new RotateStep(rotate.Heading.Degrees),
        AgvRotateSpecialStep rotate => new RotateStep(rotate.Heading.Degrees),
        _ => throw new InvalidOperationException($"知らない動作です（{step.GetType().Name}）。"),
    };

    /// <summary>AGV の通知（通信の仕様の名前を持つ）を、交通整理の窓口の形にする。</summary>
    internal static AgvReport ToReport(AgvNotification notification) => notification switch
    {
        { Type: "motionReceived", Number: { } number } => new AgvMotionReceivedReport(number),
        { Type: "moved", Number: { } number, Direction: "forward", Panel: { } panel } => new AgvMovedReport(number, AgvMoveDirection.Forward, new PanelId(panel)),
        { Type: "moved", Number: { } number, Direction: "backward", Panel: { } panel } => new AgvMovedReport(number, AgvMoveDirection.Backward, new PanelId(panel)),
        { Type: "rotated", Number: { } number, Heading: { } heading } => new AgvRotatedReport(number, new Heading(heading)),
        { Type: "carrierLowered", Number: { } number } => new AgvCarrierLoweredReport(number),
        { Type: "carrierRaised", Number: { } number } => new AgvCarrierRaisedReport(number),
        { Type: "carrierHeightMeasured", Number: { } number, HeightMm: { } height } => new AgvCarrierHeightMeasuredReport(number, height),
        { Type: "alarmCleared", Number: { } number } => new AgvAlarmClearedReport(number),
        { Type: "positionResetCompleted", Number: { } number } => new AgvPositionResetCompletedReport(number),
        { Type: "battery", Percent: { } percent, Charging: var charging } => new AgvBatteryReport(percent)
        {
            Charging = charging switch
            {
                true => AgvChargingReport.Charging,
                false => AgvChargingReport.NotCharging,
                null => AgvChargingReport.NotReported,
            },
        },
        { Type: "error", Kind: "serverRequestedStop" } => new AgvErrorReport(AgvReportedError.ServerRequestedStop),
        { Type: "error", Kind: "batteryDepleted" } => new AgvErrorReport(AgvReportedError.BatteryDepleted),
        _ => throw new InvalidOperationException($"知らない通知です（{notification}）。"),
    };
}
