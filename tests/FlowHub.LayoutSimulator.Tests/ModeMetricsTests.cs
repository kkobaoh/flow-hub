namespace FlowHub.LayoutSimulator.Tests;

/// <summary>モードを比べるシミュレーションの、数字の数え方（どのモードでも、同じ決まりで数える）。システムなしに、起きたことを手で見せて試す。</summary>
public sealed class ModeMetricsTests
{
    private static readonly DateTimeOffset T0 = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static DateTimeOffset At(double minutes) => T0 + TimeSpan.FromMinutes(minutes);

    private static TimeSpan Minutes(double minutes) => TimeSpan.FromMinutes(minutes);

    /// <summary>流し始めは T0、数え始めは 10分。</summary>
    private static ModeMetrics Metrics(params string[] devices) => new(T0, At(10), devices.Length == 0 ? ["AA0001"] : devices);

    [Fact]
    public void 取り待ちは加工が終わってからAGVが積み終えるまでで回数と平均と真ん中の値と最大を出す()
    {
        var metrics = Metrics();
        foreach (var (work, start, wait) in new[] { ("W-1", 10.0, 1.0), ("W-2", 20.0, 2.0), ("W-3", 30.0, 6.0) })
        {
            metrics.Entered(work, At(start));
            metrics.Arrived("AA0001", work, At(start));
            metrics.Finished("AA0001", work, At(start + 5));
            metrics.PickedUp("AA0001", work, At(start + 5 + wait));
        }

        var report = metrics.Finish(At(70));

        Assert.Equal(new WaitStats(3, Minutes(3), Minutes(2), Minutes(6)), report.Devices["AA0001"].PickupWait);
        Assert.Equal(report.Devices["AA0001"].PickupWait, report.PickupWait);
    }

    [Fact]
    public void 真ん中の値は偶数個なら真ん中の2つの平均でなければ0()
    {
        Assert.Equal(new WaitStats(0, TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero), WaitStats.Of([]));
        Assert.Equal(new WaitStats(4, Minutes(4), Minutes(2.5), Minutes(10)), WaitStats.Of([Minutes(10), Minutes(1), Minutes(3), Minutes(2)]));
    }

    [Fact]
    public void 数え始めより前に積み終えた取り待ちは数えない()
    {
        var metrics = Metrics();
        metrics.Arrived("AA0001", "W-1", At(1));
        metrics.Finished("AA0001", "W-1", At(5));
        metrics.PickedUp("AA0001", "W-1", At(9)); // ならしの時間のうち
        metrics.Arrived("AA0001", "W-2", At(9.5));
        metrics.Finished("AA0001", "W-2", At(9.8)); // 終わったのは数え始めの前でも、積み終えたのが後なら数える
        metrics.PickedUp("AA0001", "W-2", At(11));

        var report = metrics.Finish(At(20));

        Assert.Equal(new WaitStats(1, Minutes(1.2), Minutes(1.2), Minutes(1.2)), report.PickupWait);
    }

    [Fact]
    public void 装置の空いていた時間と加工していた時間を数え始めからのぶんだけ数える()
    {
        var metrics = Metrics("AA0001", "AA0002");
        metrics.Arrived("AA0001", "W-1", At(8)); // 数え始め（10分）の前から加工中
        metrics.Finished("AA0001", "W-1", At(14));
        metrics.PickedUp("AA0001", "W-1", At(16));
        metrics.Arrived("AA0001", "W-2", At(19));

        var report = metrics.Finish(At(30));

        // AA0001：加工 10〜14 と 19〜30（15分）、取り待ち 14〜16、空き 16〜19（3分）。AA0002：ずっと空き
        Assert.Equal(Minutes(20), report.Measured);
        Assert.Equal((Minutes(3), Minutes(15)), (report.Devices["AA0001"].Empty, report.Devices["AA0001"].Processing));
        Assert.Equal(0.75, report.Devices["AA0001"].Utilization(report.Measured));
        Assert.Equal((Minutes(20), TimeSpan.Zero), (report.Devices["AA0002"].Empty, report.Devices["AA0002"].Processing));
    }

    [Fact]
    public void 出庫した数と入庫から出庫までは出庫が数え始めよりあとのものを数え最後まで残ったワークも出す()
    {
        var metrics = Metrics();
        metrics.Entered("W-1", At(1));
        metrics.Entered("W-2", At(2));
        metrics.Entered("W-3", At(12));
        metrics.Shipped("W-1", At(9)); // ならしの時間のうち
        metrics.Shipped("W-2", At(22));

        var report = metrics.Finish(At(30));

        Assert.Equal((1, 1, Minutes(20), 1), (report.Entered, report.Shipped, report.AverageLeadTime, report.InSystemAtEnd));
        Assert.Equal(Minutes(22), report.LastShippedAfter);
        Assert.Equal(3.0, report.ShippedPerHour);
    }

    [Fact]
    public void AGVの走った距離は見た様子の差を足し空で走ったぶんを分ける()
    {
        var metrics = Metrics();
        metrics.Observe(At(0), [new AgvSample("AG0001", 0, false, AgvHold.None)]);
        metrics.Observe(At(10), [new AgvSample("AG0001", 5000, false, AgvHold.None)]); // ならしの時間のぶんは数えない
        metrics.Observe(At(11), [new AgvSample("AG0001", 8000, true, AgvHold.None)]); // 空で 3000
        metrics.Observe(At(12), [new AgvSample("AG0001", 12000, false, AgvHold.None)]); // 積んで 4000
        metrics.Observe(At(13), [new AgvSample("AG0001", 13000, false, AgvHold.None), new AgvSample("AG0002", 700, false, AgvHold.None)]); // 空で 1000。AG0002 は、初めて見た

        var report = metrics.Finish(At(14));

        Assert.Equal((8000, 4000), (report.DistanceMm, report.EmptyDistanceMm));
    }

    [Fact]
    public void AGVが待った時間は予約待ちと受け渡し待ちを積んでいるかで分ける()
    {
        var metrics = Metrics();
        metrics.Observe(At(10), [new AgvSample("AG0001", 0, false, AgvHold.Reservation), new AgvSample("AG0002", 0, true, AgvHold.Reservation)]);
        metrics.Observe(At(12), [new AgvSample("AG0001", 0, false, AgvHold.TransferAtSource), new AgvSample("AG0002", 0, true, AgvHold.TransferAtDestination)]);
        metrics.Observe(At(15), [new AgvSample("AG0001", 0, true, AgvHold.None), new AgvSample("AG0002", 0, false, AgvHold.None)]);

        var report = metrics.Finish(At(20));

        Assert.Equal((Minutes(2), Minutes(2)), (report.ReservationWaitEmpty, report.ReservationWaitLoaded));
        Assert.Equal((Minutes(3), Minutes(3)), (report.TransferWaitAtSource, report.TransferWaitAtDestination));
    }

    [Fact]
    public void コネクテッドの先回りと待たせた頼みを数える()
    {
        var metrics = Metrics();
        metrics.Prepositioned(At(5)); // ならしの時間のうち
        metrics.Prepositioned(At(11));
        metrics.Prepositioned(At(12));
        metrics.Prepositioned(At(13));
        metrics.PrepositionEnded(At(12), "Served");
        metrics.PrepositionEnded(At(18), "GaveUp");
        metrics.PrepositionEnded(At(19), "Displaced");
        metrics.HeldBack("H-1", At(11));
        metrics.HeldBack("H-1", At(11.5)); // 同じ頼みを、もう一度待たせた知らせ（わけが変わった）は、1回に数える
        metrics.HeldBack("H-2", At(12));
        metrics.HeldBack("H-3", At(13));
        metrics.Released("H-1", At(14), byLimit: false);
        metrics.Released("H-2", At(42), byLimit: true);

        var report = metrics.Finish(At(50));

        Assert.Equal(new ConnectedExtras(3, 1, 1, 1, 3, Minutes(3 + 30 + 37), 1, 1), report.Connected);
    }

    [Fact]
    public void 断られた頼みを数え同じ中身なら同じ文字になる()
    {
        var (first, second) = (Metrics(), Metrics());
        foreach (var metrics in new[] { first, second })
        {
            metrics.Refused(At(11));
            metrics.Entered("W-1", At(11));
        }

        Assert.Equal(1, first.Finish(At(20)).Refused);
        Assert.Equal(first.Finish(At(20)).Describe(), second.Finish(At(20)).Describe());
    }
}
