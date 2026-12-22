namespace FlowHub.LayoutSimulator.Tests;

/// <summary>「平均 ± 幅」の時間の決まり（<see cref="TimeSpread"/>）のテスト。需要とワークの動きの、どちらもこれを使う。</summary>
public sealed class TimeSpreadTests
{
    [Theory]
    [InlineData(10, 0, true)]
    [InlineData(10, 9.9, true)]
    [InlineData(10, 10, false)]
    [InlineData(10, -1, false)]
    [InlineData(0, 0, false)]
    [InlineData(double.NaN, 0, false)]
    [InlineData(10, double.NaN, false)]
    public void 平均は正の値でばらつきは0以上で平均より小さいときだけ正しい(double minutes, double spread, bool valid)
    {
        Assert.Equal(valid, new TimeSpread { Minutes = minutes, SpreadMinutes = spread }.IsValid);
    }

    [Fact]
    public void ばらつきがなければ乱数を使わず平均のまま()
    {
        var random = new Random(1);
        var untouched = new Random(1);

        Assert.Equal(TimeSpan.FromMinutes(10), new TimeSpread { Minutes = 10 }.Sample(random));
        Assert.Equal(untouched.Next(), random.Next());
    }
}
