using FlowHub.AgvSimulator;
using FlowHub.Api.Composition;
using FlowHub.Api.Database;
using FlowHub.Gateway.Agv;
using FlowHub.Map.Contracts;
using FlowHub.Simulator;
using FlowHub.Traffic.Application;
using FlowHub.Traffic.Contracts;
using Microsoft.Extensions.Logging.Abstractions;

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

    /// <summary>シナリオの確かめ（1つのパネルに1台）は通っても、システムが置くのを断ることはありうるので、置く処理だけを試す。</summary>
    [Fact]
    public async Task 置くのを断られたらどのAGVをどこに置けなかったかを添えてシナリオの誤りにする()
    {
        var token = TestContext.Current.CancellationToken;
        var clock = new VirtualClock(new DateTimeOffset(2026, 1, 5, 0, 0, 0, TimeSpan.Zero));
        var directory = Directory.CreateTempSubdirectory("flowhub-agv-bridge-tests-").FullName;
        try
        {
            var settings = new FlowHubSettings(
                new DatabaseOptions { Provider = DatabaseProvider.Sqlite, SqliteDirectory = directory },
                new TrafficPlanningOptions(),
                new AgvEndpointOptions(),
                new SimulatorOptions(),
                InitialDataPath: RepositoryFiles.InitialData,
                StartOnLaunch: true,
                HasSetupPassword: true);
            using var system = await FlowHubSystem.StartAsync(settings, clock, NullLoggerFactory.Instance, _ => { }, token);
            var link = new AgvLink(system.Traffic);
            var placed = await AgvBridge.PlaceAsync(system, link, new AgvPlacement("AG0001", "SB", 270), new AgvSimulatorOptions(), clock.GetUtcNow(), token);

            var refused = await Assert.ThrowsAsync<ScenarioMismatchException>(
                () => AgvBridge.PlaceAsync(system, link, new AgvPlacement("AG0002", "SB", 270), new AgvSimulatorOptions(), clock.GetUtcNow(), token));

            Assert.Equal(new AgvSerialNumber("AG0001"), placed.Id);
            Assert.Contains("AG0002 をパネル SB に置けませんでした", refused.Message, StringComparison.Ordinal);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void 知らない通知は例外()
    {
        Assert.Throws<InvalidOperationException>(() => AgvBridge.ToReport(new AgvNotification("unknown")));
    }
}
