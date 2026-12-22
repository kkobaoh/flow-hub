using static FlowHub.LayoutSimulator.Tests.TwoAgvsRuns;

namespace FlowHub.LayoutSimulator.Tests;

/// <summary>乱数の種が同じなら、何度流しても同じ結果になるテスト。流しは互いに独立なので、同時に流して比べる。</summary>
public sealed class SimulationRepeatTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 同じシナリオは何度流しても同じ結果になる()
    {
        var runs = await TogetherAsync([TwoAgvs(20), TwoAgvs(20)], Token);

        Assert.Equal(runs[0], runs[1]);
    }

    [Fact]
    public async Task 使う時間にばらつきがあっても乱数の種が同じなら同じ結果になり種を変えると変わる()
    {
        var scenario = TwoAgvs(90) with { Demand = new DemandSettings { UseMinutes = 8, SpreadMinutes = 4 }, Seed = 3 };

        var runs = await TogetherAsync([scenario, scenario, scenario with { Seed = 4 }], Token);

        Assert.Equal(runs[0], runs[1]);
        Assert.NotEqual(runs[0], runs[2]);
    }

    [Fact]
    public async Task ワークを流しても乱数の種が同じなら同じ結果になる()
    {
        var scenario = TwoAgvs(90) with { Works = ExampleWorks(), Seed = 5 };

        var runs = await TogetherAsync([scenario, scenario], Token);

        Assert.Equal(runs[0], runs[1]);
    }
}
