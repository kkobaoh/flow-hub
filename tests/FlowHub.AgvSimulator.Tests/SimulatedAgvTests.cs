namespace FlowHub.AgvSimulator.Tests;

public sealed class SimulatedAgvTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 6, 9, 0, 0, TimeSpan.Zero);

    private static readonly AgvSimulatorOptions Options = new()
    {
        SpeedMmPerSecond = 500,
        RotateSecondsPer90Degrees = 2,
        CarrierSeconds = 3,
        MeasuredHeightMm = 100,
        InitialBatteryPercent = 100,
        DrainMmPerPercent = 10_000,
        ChargeSecondsPerPercent = 10,
        ChargePanels = ["CHG"],
    };

    [Fact]
    public void 動作コマンドを受けたらすぐ受信を知らせ動作ごとにかかる時間のあとで完了を知らせる()
    {
        var agv = AtPanel("A", 0);

        var received = agv.Receive([Motion(12, Forward(800, "B"), Rotate(90))], Start);
        Assert.Equal([AgvNotification.MotionReceived(12)], received);

        // 800mm を 500mm/秒で 1.6秒
        Assert.Empty(agv.Advance(Start.AddSeconds(1.5)));
        Assert.Equal([AgvNotification.Moved(12, MoveDirection.Forward, "B")], agv.Advance(Start.AddSeconds(1.6)));

        // 0度から90度への回転は 2秒（前の動作を終えた時刻から数える）
        Assert.Empty(agv.Advance(Start.AddSeconds(3.5)));
        Assert.Equal([AgvNotification.Rotated(12, 90)], agv.Advance(Start.AddSeconds(3.6)));
        Assert.Equal(("B", 90), (agv.Panel, agv.Heading));
    }

    [Fact]
    public void 時刻をまとめて進めても動作の完了を順に知らせる()
    {
        var agv = AtPanel("A", 0);
        agv.Receive([Motion(1, Backward(500, "B"), Forward(500, "C"))], Start);

        Assert.Equal(
            [AgvNotification.Moved(1, MoveDirection.Backward, "B"), AgvNotification.Moved(1, MoveDirection.Forward, "C")],
            agv.Advance(Start.AddSeconds(10)));
    }

    [Fact]
    public void 回転は近いほうの向きで測り180度なら4秒かかる()
    {
        var agv = AtPanel("A", 350);
        agv.Receive([Motion(1, Rotate(10))], Start); // 20度
        Assert.Equal([AgvNotification.Rotated(1, 10)], agv.Advance(Start.AddSeconds(20.0 / 90 * 2)));

        agv.Receive([Motion(2, Rotate(190))], Start.AddSeconds(1));
        Assert.Empty(agv.Advance(Start.AddSeconds(4.9)));
        Assert.Equal([AgvNotification.Rotated(2, 190)], agv.Advance(Start.AddSeconds(5)));
    }

    [Fact]
    public void 緊急停止を受けたらその場で止まりアラームクリアで止まった地点から続きを再開する()
    {
        var agv = AtPanel("A", 0);
        agv.Receive([Motion(1, Forward(500, "B"), Forward(500, "C"))], Start);
        agv.Advance(Start.AddSeconds(1)); // B に着いた

        // B から C への途中（1秒のうち 0.25秒）で止まる
        var stopped = agv.Receive([new EmergencyStopCommand(2)], Start.AddSeconds(1.25));
        Assert.Equal([AgvNotification.Error(AgvErrorKind.ServerRequestedStop)], stopped);
        Assert.Empty(agv.Advance(Start.AddSeconds(10)));
        Assert.Equal("B", agv.Panel);
        Assert.True(agv.Alarm);
        Assert.Null(agv.NextDue); // 止まっている間は、次に知らせることがない

        Assert.Equal([AgvNotification.AlarmCleared(3)], agv.Receive([new AlarmClearCommand(3)], Start.AddSeconds(11)));
        Assert.False(agv.Alarm);

        // 残りの 0.75秒で C に着く
        Assert.Equal(Start.AddSeconds(11.75), agv.NextDue);
        Assert.Equal([AgvNotification.Moved(1, MoveDirection.Forward, "C")], agv.Advance(Start.AddSeconds(11.75)));
    }

    [Fact]
    public void 止まっている間にまた緊急停止を受けても続きの残りは変わらない()
    {
        var agv = AtPanel("A", 0);
        agv.Receive([Motion(1, Forward(500, "B"))], Start);
        agv.Receive([new EmergencyStopCommand(2)], Start.AddSeconds(0.25));
        agv.Receive([new EmergencyStopCommand(3)], Start.AddSeconds(5));

        agv.Receive([new AlarmClearCommand(4)], Start.AddSeconds(10));

        Assert.Equal(Start.AddSeconds(10.75), agv.NextDue);
    }

    [Fact]
    public void アラームの間に受けた動作とキャリアのコマンドは持っておきアラームクリアのあとに動かす()
    {
        var agv = AtPanel("A", 0);
        agv.Receive([new EmergencyStopCommand(1)], Start);

        Assert.Equal([AgvNotification.MotionReceived(2)], agv.Receive([Motion(2, Forward(500, "B")), new RaiseCarrierCommand(3)], Start.AddSeconds(1)));
        Assert.Empty(agv.Advance(Start.AddSeconds(10)));
        Assert.Equal("A", agv.Panel);
        Assert.Equal(2, agv.TakeWarnings().Count);

        agv.Receive([new AlarmClearCommand(4)], Start.AddSeconds(20));
        Assert.Equal([AgvNotification.Moved(2, MoveDirection.Forward, "B"), AgvNotification.CarrierRaised(3)], agv.Advance(Start.AddSeconds(24)));
    }

    [Fact]
    public void 止まっている間に位置リセットを受けたら残りの動作を捨ててアラームも解く()
    {
        var agv = AtPanel("A", 0);
        agv.Receive([Motion(1, Forward(500, "B"))], Start);
        agv.Receive([new EmergencyStopCommand(2)], Start.AddSeconds(0.5));

        Assert.Contains(AgvNotification.PositionResetCompleted(3), agv.Receive([new PositionResetCommand(3, "A", 90)], Start.AddSeconds(5)));

        Assert.False(agv.Alarm);
        Assert.Empty(agv.Advance(Start.AddSeconds(100)));
        Assert.Equal(("A", 90), (agv.Panel, agv.Heading));
    }

    [Fact]
    public void 位置リセットで位置を上書きし完了と今の充電残量を知らせる()
    {
        var agv = new SimulatedAgv(Options, Start);
        Assert.Null(agv.Panel);

        var reset = agv.Receive([new PositionResetCommand(1, "P", 270)], Start);

        Assert.Equal([AgvNotification.PositionResetCompleted(1), AgvNotification.Battery(100, Charging: false)], reset);
        Assert.Equal(("P", 270), (agv.Panel, agv.Heading));
    }

    [Fact]
    public void 高さのないキャリアを下げるコマンドでは測った高さを知らせてから下がったことを知らせる()
    {
        var agv = AtPanel("A", 0);
        agv.Receive([new LowerCarrierCommand(1, HeightMm: null), new RaiseCarrierCommand(2)], Start);

        Assert.Empty(agv.Advance(Start.AddSeconds(2.9)));
        Assert.Equal([AgvNotification.CarrierHeightMeasured(1, 100), AgvNotification.CarrierLowered(1)], agv.Advance(Start.AddSeconds(3)));
        Assert.Equal([AgvNotification.CarrierRaised(2)], agv.Advance(Start.AddSeconds(6)));
    }

    [Fact]
    public void 高さのあるキャリアを下げるコマンドでは高さを測らない()
    {
        var agv = AtPanel("A", 0);
        agv.Receive([new LowerCarrierCommand(1, HeightMm: 80)], Start);

        Assert.Equal([AgvNotification.CarrierLowered(1)], agv.Advance(Start.AddSeconds(3)));
    }

    [Fact]
    public void 走った距離で充電残量が減り変わったときに知らせる()
    {
        var agv = AtPanel("A", 0);
        agv.Receive([Motion(1, Forward(6_000, "B"), Forward(6_000, "C"))], Start);

        Assert.Equal([AgvNotification.Moved(1, MoveDirection.Forward, "B")], agv.Advance(Start.AddSeconds(12)));
        Assert.Equal([AgvNotification.Moved(1, MoveDirection.Forward, "C"), AgvNotification.Battery(99, Charging: false)], agv.Advance(Start.AddSeconds(24)));
    }

    [Fact]
    public void 充電残量がなくなったら充電切れのエラーを知らせて止まる()
    {
        var agv = AtPanel("A", 0, Options with { InitialBatteryPercent = 1 });
        agv.Receive([Motion(1, Forward(10_000, "B"), Forward(500, "C"))], Start);

        Assert.Equal(
            [AgvNotification.Moved(1, MoveDirection.Forward, "B"), AgvNotification.Battery(0, Charging: false), AgvNotification.Error(AgvErrorKind.BatteryDepleted)],
            agv.Advance(Start.AddSeconds(100)));
        Assert.Equal("B", agv.Panel);
        Assert.True(agv.Alarm);

        // 人が直してアラームクリアしたら、続きを走る
        agv.Receive([new AlarmClearCommand(2)], Start.AddSeconds(200));
        Assert.Equal([AgvNotification.Moved(1, MoveDirection.Forward, "C")], agv.Advance(Start.AddSeconds(201)));
    }

    [Fact]
    public void 充電ピンのあるパネルに停車している間は充電残量が増え100で止まる()
    {
        var agv = AtPanel("A", 0, Options with { InitialBatteryPercent = 98 });
        agv.Receive([Motion(1, Forward(500, "CHG"))], Start);
        // 停車したら、充電し始めたことを知らせる（docs/agv-protocol.md「充電残量の通知」）
        Assert.Equal([AgvNotification.Moved(1, MoveDirection.Forward, "CHG"), AgvNotification.Battery(98, Charging: true)], agv.Advance(Start.AddSeconds(1)));

        Assert.Empty(agv.Advance(Start.AddSeconds(10.9)));
        Assert.Equal([AgvNotification.Battery(99, Charging: true)], agv.Advance(Start.AddSeconds(11)));
        Assert.Equal([AgvNotification.Battery(100, Charging: false)], agv.Advance(Start.AddSeconds(100))); // 満充電で充電は止まる
        Assert.Empty(agv.Advance(Start.AddSeconds(200)));
        Assert.Null(agv.NextDue);
    }

    [Fact]
    public void 動いている間と充電ピンのないパネルでは充電しない()
    {
        var agv = AtPanel("CHG", 0, Options with { InitialBatteryPercent = 50 });
        agv.Receive([Motion(1, Rotate(90))], Start);
        Assert.Equal([AgvNotification.Rotated(1, 90), AgvNotification.Battery(50, Charging: true)], agv.Advance(Start.AddSeconds(2)));

        // 停車していた 3秒ぶんは、1% に足りない。動き始めたら、充電が止まったことを知らせる
        Assert.Contains(AgvNotification.Battery(50, Charging: false), agv.Receive([Motion(2, Forward(500, "A"))], Start.AddSeconds(5)));
        Assert.Equal([AgvNotification.Moved(2, MoveDirection.Forward, "A")], agv.Advance(Start.AddSeconds(6)));
        Assert.Empty(agv.Advance(Start.AddSeconds(100)));
    }

    [Fact]
    public void 次に知らせることがある時刻を返す()
    {
        var agv = AtPanel("A", 0);
        Assert.Null(agv.NextDue);

        agv.Receive([Motion(1, Forward(500, "B"))], Start);
        Assert.Equal(Start.AddSeconds(1), agv.NextDue);
    }

    private static SimulatedAgv AtPanel(string panel, int heading, AgvSimulatorOptions? options = null)
    {
        var agv = new SimulatedAgv(options ?? Options, Start);
        agv.Receive([new PositionResetCommand(0, panel, heading)], Start);
        return agv;
    }

    private static MotionCommand Motion(long number, params MotionStep[] steps) => new(number, steps);

    private static MoveStep Forward(int distanceMm, string panel) => new(MoveDirection.Forward, distanceMm, panel);

    private static MoveStep Backward(int distanceMm, string panel) => new(MoveDirection.Backward, distanceMm, panel);

    private static RotateStep Rotate(int heading) => new(heading);
}
