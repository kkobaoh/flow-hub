using FlowHub.AgvSimulator;
using FlowHub.Map.Contracts;
using FlowHub.Traffic.Contracts;

namespace FlowHub.LayoutSimulator.Tests;

/// <summary>
/// AGV の動きが出す通知を、交通整理の窓口の形にする写しのテスト。AGV の動きが出す通知の種類を足して、写しを直し忘れたら落ちる。
/// </summary>
public class AgvBridgeTests
{
    /// <summary>AGV の動き（<see cref="AgvNotification"/> の作り方）が出す、すべての種類の通知と、窓口の形。</summary>
    private static readonly (AgvNotification Notification, AgvReport Report)[] Samples =
    [
        (AgvNotification.MotionReceived(1), new AgvMotionReceivedReport(1)),
        (AgvNotification.Moved(2, MoveDirection.Forward, "P1"), new AgvMovedReport(2, AgvMoveDirection.Forward, new PanelId("P1"))),
        (AgvNotification.Moved(3, MoveDirection.Backward, "P2"), new AgvMovedReport(3, AgvMoveDirection.Backward, new PanelId("P2"))),
        (AgvNotification.Rotated(4, 270), new AgvRotatedReport(4, new Heading(270))),
        (AgvNotification.CarrierLowered(5), new AgvCarrierLoweredReport(5)),
        (AgvNotification.CarrierRaised(6), new AgvCarrierRaisedReport(6)),
        (AgvNotification.CarrierHeightMeasured(7, 120), new AgvCarrierHeightMeasuredReport(7, 120)),
        (AgvNotification.AlarmCleared(8), new AgvAlarmClearedReport(8)),
        (AgvNotification.PositionResetCompleted(9), new AgvPositionResetCompletedReport(9)),
        (AgvNotification.Battery(40, Charging: true), new AgvBatteryReport(40) { Charging = AgvChargingReport.Charging }),
        (AgvNotification.Battery(41, Charging: false), new AgvBatteryReport(41) { Charging = AgvChargingReport.NotCharging }),
        (AgvNotification.Error(AgvErrorKind.ServerRequestedStop), new AgvErrorReport(AgvReportedError.ServerRequestedStop)),
        (AgvNotification.Error(AgvErrorKind.BatteryDepleted), new AgvErrorReport(AgvReportedError.BatteryDepleted)),
    ];

    [Fact]
    public void AGVの動きが出す通知はどれも窓口の形にできる()
    {
        Assert.All(Samples, sample => Assert.Equal(sample.Report, AgvBridge.ToReport(sample.Notification)));
    }

    [Fact]
    public void エラーの種類はすべて写しの見本にある()
    {
        var covered = Samples.Select(s => s.Notification).Where(n => n.Type == "error").Select(n => n.Kind).ToHashSet();

        Assert.Equal(Enum.GetValues<AgvErrorKind>().Length, covered.Count);
    }

    [Fact]
    public void 充電しているかを知らせない充電残量は知らせていないとする()
    {
        Assert.Equal(new AgvBatteryReport(50) { Charging = AgvChargingReport.NotReported }, AgvBridge.ToReport(new AgvNotification("battery", Percent: 50)));
    }

    [Fact]
    public void 知らない通知は例外()
    {
        Assert.Throws<InvalidOperationException>(() => AgvBridge.ToReport(new AgvNotification("unknown")));
    }
}
