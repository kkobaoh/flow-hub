namespace FlowHub.LayoutSimulator.Tests;

/// <summary>モードを比べる見本のシナリオ（Scenarios/work-modes.json）が、読めて、流せる形か。</summary>
public sealed class WorkModesScenarioTests
{
    [Fact]
    public void 見本のシナリオを読むとAGVの台数の違う2つの案に広がる()
    {
        var scenarios = ScenarioFile.Load(Path.Combine(RepositoryFiles.Root, "tools", "FlowHub.LayoutSimulator", "Scenarios", "work-modes.json")).Expand();

        Assert.Equal(["ワークの見本／AGV 2台", "ワークの見本／AGV 3台"], scenarios.Select(s => s.Name));
        Assert.Equal([2, 3], scenarios.Select(s => s.Agvs.Count));
        Assert.All(scenarios, scenario =>
        {
            Assert.Null(scenario.Demand);
            Assert.Equal("R-2", Assert.Single(Assert.IsType<WorkDemandSettings>(scenario.Works).Designations).Recipe);
            Assert.Equal((60, 480), (scenario.WarmUpMinutes, scenario.MeasureMinutes));
            Assert.Equal(100_000, scenario.Agv.DrainMmPerPercent);
        });
    }

    [Fact]
    public void ばらつきの小さい見本は加工の時間のばらつきだけが違う()
    {
        var directory = Path.Combine(RepositoryFiles.Root, "tools", "FlowHub.LayoutSimulator", "Scenarios");
        var sample = ScenarioFile.Load(Path.Combine(directory, "work-modes.json")).Base;
        var steady = ScenarioFile.Load(Path.Combine(directory, "work-modes-steady.json")).Base;

        var (works, steadyWorks) = (Assert.IsType<WorkDemandSettings>(sample.Works), Assert.IsType<WorkDemandSettings>(steady.Works));
        Assert.Equal(new TimeSpread { Minutes = 8, SpreadMinutes = 0.25 }, steadyWorks.Processing);
        Assert.All(steadyWorks.ProcessingOverrides, rule => Assert.Equal((6, 0.25), (rule.Minutes, rule.SpreadMinutes)));
        Assert.Equal(works.ProcessingOverrides.Select(o => o.Device), steadyWorks.ProcessingOverrides.Select(o => o.Device));
        Assert.Equal((works.Entry, works.TakeOut, sample.InitialData, sample.Seed), (steadyWorks.Entry, steadyWorks.TakeOut, steady.InitialData, steady.Seed));
        Assert.Equal(sample.Agvs, steady.Agvs);
        Assert.Equal((sample.WarmUpMinutes, sample.MeasureMinutes, sample.Agv.DrainMmPerPercent), (steady.WarmUpMinutes, steady.MeasureMinutes, steady.Agv.DrainMmPerPercent));
    }
}
