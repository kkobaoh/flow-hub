using FlowHub.Map.Contracts;
using FlowHub.Traffic.Contracts;
using Wire = FlowHub.Gateway.Agv.AgvMessages;
using Sim = FlowHub.AgvSimulator;

namespace FlowHub.Gateway.Tests;

/// <summary>
/// AGV のシミュレーターの通信の形（<see cref="Sim.AgvWire"/>）と、Gateway の JSON（<see cref="Wire"/>）の突き合わせ（R4）。
/// Gateway が書いたコマンドと位置をシミュレーターが読め、シミュレーターが書いた通知を Gateway が読めることを、種類ごとに確かめる
/// （docs/agv-protocol.md を、両方が同じに読んでいるか）。
/// </summary>
public class AgvWireContractTests
{
    [Fact]
    public void Gatewayが書いたコマンドをシミュレーターがすべて読める()
    {
        AgvOutgoingCommand[] commands =
        [
            new AgvMotionCommand(1,
            [
                new AgvForwardStep(800, new PanelId("B"), Special: false),
                new AgvForwardStep(600, new PanelId("C"), Special: true),
                new AgvBackwardStep(700, new PanelId("A"), Special: false),
                new AgvBackwardStep(500, new PanelId("D"), Special: true),
                new AgvRotateStep(new Heading(90)),
                new AgvFreeRotateStep(new Heading(180)),
                new AgvRotateSpecialStep(new Heading(270)),
            ]),
            new AgvEmergencyStopCommand(2),
            new AgvAlarmClearCommand(3),
            new AgvPositionResetCommand(4, new PanelId("A"), new Heading(90)),
            new AgvLowerCarrierCommand(5, CarrierLowering.To(120)),
            new AgvLowerCarrierCommand(6, CarrierLowering.Measure),
            new AgvRaiseCarrierCommand(7),
        ];

        var batch = Sim.AgvWire.ReadCommands(Wire.Commands(commands).ToJsonString());

        Assert.Empty(batch.Warnings);
        Assert.Equal(7, batch.LastNumber);
        Assert.Equal<Sim.AgvCommand>(
            [
                new Sim.MotionCommand(1, []),
                new Sim.EmergencyStopCommand(2),
                new Sim.AlarmClearCommand(3),
                new Sim.PositionResetCommand(4, "A", 90),
                new Sim.LowerCarrierCommand(5, 120),
                new Sim.LowerCarrierCommand(6, null),
                new Sim.RaiseCarrierCommand(7),
            ],
            [.. batch.Commands.Select(c => c is Sim.MotionCommand m ? m with { Steps = [] } : c)]);
        Assert.Equal<Sim.MotionStep>(
            [
                new Sim.MoveStep(Sim.MoveDirection.Forward, 800, "B"),
                new Sim.MoveStep(Sim.MoveDirection.Forward, 600, "C"),
                new Sim.MoveStep(Sim.MoveDirection.Backward, 700, "A"),
                new Sim.MoveStep(Sim.MoveDirection.Backward, 500, "D"),
                new Sim.RotateStep(90),
                new Sim.RotateStep(180),
                new Sim.RotateStep(270),
            ],
            Assert.IsType<Sim.MotionCommand>(batch.Commands[0]).Steps);
    }

    [Fact]
    public void Gatewayが書いた位置をシミュレーターが読める()
    {
        var json = Wire.Position(new AgvLinkPosition(new PanelId("ST1"), new Heading(270))).ToJsonString();

        Assert.Equal(new Sim.AgvPosition("ST1", 270), Sim.AgvWire.ReadPosition(json));
    }

    public static TheoryData<string> Notifications() => [.. Pairs().Select(p => p.Name)];

    [Theory]
    [MemberData(nameof(Notifications))]
    public void シミュレーターが書いた通知をGatewayが読める(string name)
    {
        var (_, notification, expected) = Pairs().Single(p => p.Name == name);

        Assert.Equal(expected, Wire.ParseNotification(Sim.AgvWire.Write(notification)));
        Assert.Equal(expected with { Sequence = AgvReportSequence.Of(42) }, Wire.ParseNotification(Sim.AgvWire.Write(notification, 42)));
    }

    private static IEnumerable<(string Name, Sim.AgvNotification Notification, AgvReport Expected)> Pairs() =>
    [
        ("motionReceived", Sim.AgvNotification.MotionReceived(1), new AgvMotionReceivedReport(1)),
        ("movedForward", Sim.AgvNotification.Moved(2, Sim.MoveDirection.Forward, "B"), new AgvMovedReport(2, AgvMoveDirection.Forward, new PanelId("B"))),
        ("movedBackward", Sim.AgvNotification.Moved(3, Sim.MoveDirection.Backward, "A"), new AgvMovedReport(3, AgvMoveDirection.Backward, new PanelId("A"))),
        ("rotated", Sim.AgvNotification.Rotated(4, 180), new AgvRotatedReport(4, new Heading(180))),
        ("carrierLowered", Sim.AgvNotification.CarrierLowered(5), new AgvCarrierLoweredReport(5)),
        ("carrierRaised", Sim.AgvNotification.CarrierRaised(6), new AgvCarrierRaisedReport(6)),
        ("carrierHeightMeasured", Sim.AgvNotification.CarrierHeightMeasured(7, 125), new AgvCarrierHeightMeasuredReport(7, 125)),
        ("alarmCleared", Sim.AgvNotification.AlarmCleared(8), new AgvAlarmClearedReport(8)),
        ("positionResetCompleted", Sim.AgvNotification.PositionResetCompleted(9), new AgvPositionResetCompletedReport(9)),
        ("errorServerRequestedStop", Sim.AgvNotification.Error(Sim.AgvErrorKind.ServerRequestedStop), new AgvErrorReport(AgvReportedError.ServerRequestedStop)),
        ("errorBatteryDepleted", Sim.AgvNotification.Error(Sim.AgvErrorKind.BatteryDepleted), new AgvErrorReport(AgvReportedError.BatteryDepleted)),
        ("batteryCharging", Sim.AgvNotification.Battery(80, Charging: true), new AgvBatteryReport(80) { Charging = AgvChargingReport.Charging }),
        ("batteryNotCharging", Sim.AgvNotification.Battery(30, Charging: false), new AgvBatteryReport(30) { Charging = AgvChargingReport.NotCharging }),
    ];
}
