using FlowHub.Equipment.Contracts;
using FlowHub.HostLink.Contracts;
using FlowHub.HostLink.Domain;
using FlowHub.Works.Contracts;

namespace FlowHub.HostLink.Tests;

/// <summary>
/// コネクテッドの、装置ごとの加工の時間の実績と、取りに来るまで待った時間の実績（docs/domain/host-link.md「コネクテッドの中身」の「先回り」「見える化」）。
/// </summary>
public sealed class HostProcessBookTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 14, 9, 0, 0, TimeSpan.Zero);
    private static readonly DeviceSerialNumber Fr1 = new("FR0001");
    private static readonly DeviceSerialNumber Dc1 = new("DC0001");
    private static readonly WorkId W1 = new("W-1");
    private static readonly WorkId W2 = new("W-2");

    private static HostProcessRun Run(DeviceSerialNumber device, int startMinute, int minutes) => new(device, T0.AddMinutes(startMinute), T0.AddMinutes(startMinute + minutes));

    private static HostProcessBook BookWith(params int[] minutes) => new([.. minutes.Select((m, i) => Run(Fr1, i * 100, m))], []);

    [Fact]
    public void 実績が3回に足りない装置は見積もらない()
    {
        Assert.Equal(new HostProcessEstimate.NotEnough(0), new HostProcessBook([], []).EstimateOf(Fr1));
        Assert.Equal(new HostProcessEstimate.NotEnough(2), BookWith(10, 20).EstimateOf(Fr1));
        Assert.Equal(new HostProcessEstimate.NotEnough(0), BookWith(10, 20, 30).EstimateOf(Dc1)); // 実績は装置ごと
    }

    [Theory]
    [InlineData(new[] { 10, 30, 20 }, 20)]
    [InlineData(new[] { 10, 40, 20, 30 }, 25)] // 4回なら、真ん中の2つの平均
    [InlineData(new[] { 50, 10, 40, 20, 30 }, 30)]
    public void 見積もりは直近の実績の真ん中の値(int[] minutes, int expected)
    {
        Assert.Equal(new HostProcessEstimate.Typical(TimeSpan.FromMinutes(expected), minutes.Length), BookWith(minutes).EstimateOf(Fr1));
    }

    [Fact]
    public void 降ろし終えてから加工が終わったまでを実績に数え直近5回だけを覚える()
    {
        var book = BookWith(10, 10, 10, 10, 10);

        book.Begin(Fr1, W1, T0.AddHours(10));
        var end = book.Finish(Fr1, W1, T0.AddHours(10).AddMinutes(60));

        var measured = Assert.IsType<HostProcessEnd.Measured>(end);
        Assert.Equal(new HostProcessRun(Fr1, T0.AddHours(10), T0.AddHours(10).AddMinutes(60)), measured.Run);
        Assert.Equal(5, measured.Kept.Count);
        Assert.Equal(measured.Run, measured.Kept[^1]);
        Assert.Equal(measured.Kept, book.RunsOf(Fr1));
        Assert.Equal(new HostProcessEstimate.Typical(TimeSpan.FromMinutes(10), 5), book.EstimateOf(Fr1)); // 10,10,10,10,60 の真ん中
    }

    [Fact]
    public void 始まりを知らない加工が終わったは実績に数えない()
    {
        var book = BookWith(10, 10);

        Assert.IsType<HostProcessEnd.StartUnknown>(book.Finish(Fr1, W1, T0)); // 知らせより前に降ろした、ほかの手段で置かれた

        book.Begin(Fr1, W2, T0);
        book.Forget(Fr1, W2); // 終わる前に、手直しで装置を離れた
        Assert.IsType<HostProcessEnd.StartUnknown>(book.Finish(Fr1, W2, T0.AddMinutes(5)));
        Assert.Equal(2, book.RunsOf(Fr1).Count);
    }

    [Fact]
    public void 同じワークの加工が終わったが重なって届いても実績は1回()
    {
        var book = BookWith();
        book.Begin(Fr1, W1, T0);

        Assert.IsType<HostProcessEnd.Measured>(book.Finish(Fr1, W1, T0.AddMinutes(5)));
        Assert.IsType<HostProcessEnd.StartUnknown>(book.Finish(Fr1, W1, T0.AddMinutes(9)));

        // 取りに来るまで待った時間は、最初の知らせから数える
        Assert.Equal(new HostPickupWait(Fr1, T0.AddMinutes(5), T0.AddMinutes(15)), Assert.IsType<HostPickup.Waited>(book.PickUp(Fr1, W1, T0.AddMinutes(15))).Wait);
    }

    [Fact]
    public void 加工中のワークの終わる見込みは始まりに見積もりを足した時刻()
    {
        var book = BookWith(10, 20, 30);

        var estimate = book.Begin(Fr1, W1, T0.AddHours(10));
        book.Begin(Dc1, W2, T0.AddHours(10)); // 実績のない装置

        Assert.Equal(new HostProcessEstimate.Typical(TimeSpan.FromMinutes(20), 3), estimate);
        Assert.Equal([new HostProcessForecast(Fr1, W1, T0.AddHours(10), T0.AddHours(10).AddMinutes(20))], book.Forecasts());

        book.Finish(Fr1, W1, T0.AddHours(10).AddMinutes(25));
        Assert.Empty(book.Forecasts()); // 終わったら、見込みはない
    }

    [Fact]
    public void 加工が終わってからAGVが積み終えるまでを待ち時間に数える()
    {
        var book = BookWith();
        book.Begin(Fr1, W1, T0);
        book.Finish(Fr1, W1, T0.AddMinutes(10));

        var pickup = book.PickUp(Fr1, W1, T0.AddMinutes(13));

        Assert.Equal(new HostPickupWait(Fr1, T0.AddMinutes(10), T0.AddMinutes(13)), Assert.IsType<HostPickup.Waited>(pickup).Wait);
        Assert.IsType<HostPickup.FinishUnknown>(book.PickUp(Fr1, W1, T0.AddMinutes(14))); // 2回は数えない
        Assert.IsType<HostPickup.FinishUnknown>(book.PickUp(Fr1, W2, T0.AddMinutes(14))); // 終わりを知らないワーク
    }

    [Fact]
    public void 待ち時間のまとめは今日の回数と平均と直近の値()
    {
        var dayStart = T0.AddHours(-9); // その日の 0時
        var book = new HostProcessBook(
            [],
            [
                new HostPickupWait(Fr1, dayStart.AddMinutes(-30), dayStart.AddMinutes(-10)), // きのう
                new HostPickupWait(Fr1, dayStart, dayStart.AddMinutes(2)), // ちょうど 0時に終わって、今日積んだ
                new HostPickupWait(Fr1, T0, T0.AddMinutes(4)),
                new HostPickupWait(Dc1, T0, T0.AddMinutes(1)),
            ]);

        Assert.Equal(new HostPickupWaitSummary(2, TimeSpan.FromMinutes(3), HostLatestPickupWait.Of(TimeSpan.FromMinutes(4), T0.AddMinutes(4))), book.WaitsOf(Fr1, dayStart));
        Assert.Equal(HostPickupWaitSummary.None, book.WaitsOf(new DeviceSerialNumber("AA0001"), dayStart));

        // 今日の実績がなくても、直近の値は出す
        Assert.Equal(
            new HostPickupWaitSummary(0, TimeSpan.Zero, HostLatestPickupWait.Of(TimeSpan.FromMinutes(4), T0.AddMinutes(4))),
            book.WaitsOf(Fr1, dayStart.AddDays(1)));
    }

    [Fact]
    public void 今日の始まりはサーバーの現地時刻の0時()
    {
        var tokyo = TimeZoneInfo.CreateCustomTimeZone("JST", TimeSpan.FromHours(9), "JST", "JST");

        Assert.Equal(new DateTimeOffset(2026, 12, 14, 0, 0, 0, TimeSpan.FromHours(9)), HostProcessRules.DayStart(new DateTimeOffset(2026, 12, 13, 15, 0, 0, TimeSpan.Zero), tokyo));
        Assert.Equal(new DateTimeOffset(2026, 12, 13, 0, 0, 0, TimeSpan.FromHours(9)), HostProcessRules.DayStart(new DateTimeOffset(2026, 12, 13, 14, 59, 59, TimeSpan.Zero), tokyo));
    }

    [Fact]
    public void 終わりが始まりより前の実績は作れない()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new HostProcessRun(Fr1, T0, T0.AddSeconds(-1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => new HostPickupWait(Fr1, T0, T0.AddSeconds(-1)));
    }
}
