namespace FlowHub.LayoutSimulator.Tests;

/// <summary>モードを比べる見本のシナリオ（Scenarios/work-modes.json）が、読めて、流せる形か。</summary>
public sealed class WorkModesScenarioTests
{
    [Fact]
    public void 見本のシナリオを読むとAGVの台数の違う2つの案に広がる()
    {
        var scenarios = Scenario.Load(Path.Combine(RepositoryFiles.Root, "tools", "FlowHub.LayoutSimulator", "Scenarios", "work-modes.json")).Expand();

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
}
