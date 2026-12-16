using FlowHub.Map;
using FlowHub.Map.Contracts;
using FlowHub.Routing.Contracts;
using FlowHub.Traffic.Domain;
using FlowHub.Traffic.Contracts;

namespace FlowHub.Traffic.Application;

/// <summary>
/// AGV とやり取りする窓口（外部との窓口のプロジェクト）が使う、交通整理の入り口。
/// コマンドの取り出し、位置の問い合わせ、通知の受け付けを、交通整理の公開の形（<see cref="AgvOutgoingCommand"/>、<see cref="AgvReport"/>）で行う。
/// </summary>
/// <remarks>交通整理の内部の型は外に出さない。この入り口で、公開の形との間を写す。</remarks>
public sealed class AgvLink(TrafficService traffic) : IAgvLink
{
    /// <summary>
    /// AGV が GET してきた。未登録の AGV なら、種類を決めないまま登録する（画面で知らせる）。
    /// </summary>
    public async Task<AgvLinkContact> ContactAsync(AgvSerialNumber id, CancellationToken cancellationToken) =>
        await traffic.ContactAsync(id, cancellationToken).ConfigureAwait(false) switch
        {
            AgvContact.Registered => AgvLinkContact.Registered,
            AgvContact.Unconfigured => AgvLinkContact.Unconfigured,
            var other => throw new InvalidOperationException($"知らない AGV の扱いです（{other}）。"),
        };

    /// <summary>通知を送ってきた AGV の扱い（通知では、未登録の AGV を登録しない）。</summary>
    public AgvLinkSender Sender(AgvSerialNumber id) =>
        traffic.IsRegistered(id) ? AgvLinkSender.Registered
        : traffic.IsUnconfigured(id) ? AgvLinkSender.Unconfigured
        : AgvLinkSender.Unknown;

    /// <summary>その AGV に、次に何か変わったら終わるタスク（渡すコマンドができるのを待つため。取り出す前に用意する）。</summary>
    public Task NextChangeAsync(AgvSerialNumber id) => traffic.NextChangeAsync(id);

    /// <summary>まだ受け取っていないコマンドを取り出す。</summary>
    /// <param name="lastReceived">AGV が最後に受け取ったコマンドの番号（まだなければ -1）。</param>
    public async Task<IReadOnlyList<AgvOutgoingCommand>> TakeCommandsAsync(AgvSerialNumber id, long lastReceived, CancellationToken cancellationToken) =>
        [.. (await traffic.HandleCommandRequestAsync(id, lastReceived, cancellationToken).ConfigureAwait(false)).Select(ToPublic)];

    /// <summary>AGV に教える今の位置（わかっている位置か、わからないか）。</summary>
    public async Task<AgvLinkPositionAnswer> PositionAsync(AgvSerialNumber id, CancellationToken cancellationToken) =>
        await traffic.HandlePositionRequestAsync(id, cancellationToken).ConfigureAwait(false) is { } pose
            ? new AgvLinkPositionAnswer.Known(new AgvLinkPosition(new PanelId(pose.NodeId), new Heading(pose.Heading)))
            : AgvLinkPositionAnswer.Unknown;

    /// <summary>
    /// AGV からの通知を受け付ける。通知の連番は、番号のない通知（エラー、充電残量）の古いもの・同じものを捨てるのと、
    /// エラーを解いた通知（アラームクリア・位置リセットの完了）の覚えに使う（ほかの完了の通知は、今までどおりコマンドの番号で照らし合わせる）。
    /// </summary>
    public Task ReportAsync(AgvSerialNumber id, AgvReport report, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(report);
        return report switch
        {
            AgvMotionReceivedReport r => traffic.HandleMotionReceivedAsync(id, r.Number, cancellationToken),
            AgvMovedReport r => traffic.HandleMoveCompletedAsync(id, r.Number, ToDomain(r.Direction), r.Panel, cancellationToken),
            AgvRotatedReport r => traffic.HandleRotationCompletedAsync(id, r.Number, r.Heading.Degrees, cancellationToken),
            AgvCarrierLoweredReport r => traffic.HandleCarrierLoweredAsync(id, r.Number, cancellationToken),
            AgvCarrierRaisedReport r => traffic.HandleCarrierRaisedAsync(id, r.Number, cancellationToken),
            AgvCarrierHeightMeasuredReport r => traffic.HandleCarrierHeightMeasuredAsync(id, r.Number, r.HeightMm, cancellationToken),
            AgvAlarmClearedReport r => traffic.HandleAlarmClearedAsync(id, r.Number, r.Sequence, cancellationToken),
            AgvPositionResetCompletedReport r => traffic.HandlePositionResetCompletedAsync(id, r.Number, r.Sequence, cancellationToken),
            AgvErrorReport r => traffic.HandleAgvErrorAsync(id, ToDomain(r.Kind), r.Sequence, cancellationToken),
            AgvBatteryReport r => traffic.HandleBatteryChangedAsync(id, r.Percent, r.Charging, r.Sequence, cancellationToken),
            _ => throw new ArgumentException($"知らない通知です：{report.GetType().Name}", nameof(report)),
        };
    }

    private static AgvOutgoingCommand ToPublic(AgvCommand command) => command switch
    {
        MotionCommand motion => new AgvMotionCommand(motion.Number, [.. motion.Steps.Select(ToPublic)]),
        EmergencyStopCommand c => new AgvEmergencyStopCommand(c.Number),
        AlarmClearCommand c => new AgvAlarmClearCommand(c.Number),
        PositionResetCommand c => new AgvPositionResetCommand(c.Number, new PanelId(c.Position.NodeId), new Heading(c.Position.Heading)),
        LowerCarrierCommand c => new AgvLowerCarrierCommand(c.Number, c.HeightMm is { } height ? CarrierLowering.To(height) : CarrierLowering.Measure),
        RaiseCarrierCommand c => new AgvRaiseCarrierCommand(c.Number),
        _ => throw new InvalidOperationException($"知らないコマンドです：{command.GetType().Name}"),
    };

    private static AgvStep ToPublic(TravelCommand step) => step switch
    {
        ForwardCommand s => new AgvForwardStep(s.DistanceMm, s.To, s.Special),
        BackwardCommand s => new AgvBackwardStep(s.DistanceMm, s.To, s.Special),
        RotateCommand s => new AgvRotateStep(new Heading(s.Heading)),
        FreeRotateCommand s => new AgvFreeRotateStep(new Heading(s.Heading)),
        RotateSpecialCommand s => new AgvRotateSpecialStep(new Heading(s.Heading)),
        _ => throw new InvalidOperationException($"知らない動作です：{step.GetType().Name}"),
    };

    private static MoveDirection ToDomain(AgvMoveDirection direction) => direction switch
    {
        AgvMoveDirection.Forward => MoveDirection.Forward,
        AgvMoveDirection.Backward => MoveDirection.Backward,
        _ => throw new ArgumentOutOfRangeException(nameof(direction), direction, "知らない向きです。"),
    };

    private static AgvErrorKind ToDomain(AgvReportedError kind) => kind switch
    {
        AgvReportedError.CrossMissed => AgvErrorKind.CrossMissed,
        AgvReportedError.CrossFalselyDetected => AgvErrorKind.CrossFalselyDetected,
        AgvReportedError.BumperPressed => AgvErrorKind.BumperPressed,
        AgvReportedError.CommunicationLost => AgvErrorKind.CommunicationLost,
        AgvReportedError.BatteryDepleted => AgvErrorKind.BatteryDepleted,
        AgvReportedError.MotorDriverError => AgvErrorKind.MotorDriverError,
        AgvReportedError.HardwareError => AgvErrorKind.HardwareError,
        AgvReportedError.ServerRequestedStop => AgvErrorKind.ServerRequestedStop,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "知らないエラーの種類です。"),
    };
}
