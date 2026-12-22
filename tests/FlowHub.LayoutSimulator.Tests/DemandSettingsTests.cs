namespace FlowHub.LayoutSimulator.Tests;

public sealed class DemandSettingsTests
{
    [Fact]
    public void 使う時間は装置と品種の決まりがあればそれをなければ全体の値を使う()
    {
        var demand = new DemandSettings
        {
            UseMinutes = 30,
            SpreadMinutes = 0,
            Overrides = [new DemandOverride { Device = "AA0001", Variety = "DR-5", UseMinutes = 10, SpreadMinutes = 0 }, new DemandOverride { Variety = "DR-8", UseMinutes = 20 }],
        };
        var random = new Random(1);

        Assert.Equal(TimeSpan.FromMinutes(10), demand.Sample("AA0001", "DR-5", random));
        Assert.Equal(TimeSpan.FromMinutes(30), demand.Sample("BB0001", "DR-5", random));
        Assert.Equal(TimeSpan.FromMinutes(20), demand.Sample("BB0001", "DR-8", random));
    }

    [Fact]
    public void ばらつきは平均の前後の幅の中で一様に決める()
    {
        var demand = new DemandSettings { UseMinutes = 10, SpreadMinutes = 4 };
        var random = new Random(1);

        var samples = Enumerable.Range(0, 200).Select(_ => demand.Sample("AA0001", "DR-5", random).TotalMinutes).ToArray();

        Assert.All(samples, minutes => Assert.InRange(minutes, 6, 14));
        Assert.True(samples.Max() - samples.Min() > 6, "幅の中に散らばる");
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(10, -1)]
    [InlineData(10, 10)]
    public void 使う時間は正の値でばらつきは平均より小さくする(double use, double spread)
    {
        Assert.Throws<ArgumentException>(() => new DemandSettings { UseMinutes = use, SpreadMinutes = spread }.Validate());
    }
}
