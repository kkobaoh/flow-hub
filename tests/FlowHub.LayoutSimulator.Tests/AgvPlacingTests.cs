using FlowHub.Map.Contracts;
using FlowHub.Traffic.Contracts;

namespace FlowHub.LayoutSimulator.Tests;

/// <summary>案のはじめに、AGV をマップに置くテスト。</summary>
public class AgvPlacingTests
{
    private static readonly AgvPlacement Placement = new("AG0001", "A", 90);

    [Fact]
    public async Task 決めた場所に置いてオートに戻す()
    {
        var asked = new List<(AgvSerialNumber, ControlStatus, PositionReset)>();

        await AgvPlacing.PlaceAsync((id, status, position, _) =>
        {
            asked.Add((id, status, position));
            return Task.FromResult(true);
        }, Placement, TestContext.Current.CancellationToken);

        Assert.Equal([(new AgvSerialNumber("AG0001"), ControlStatus.Auto, PositionReset.To(new PanelId("A"), new Heading(90)))], asked);
    }

    [Fact]
    public async Task 置くのを断られたらわけを付けてその案を失敗にする()
    {
        var refused = await Assert.ThrowsAsync<ScenarioMismatchException>(
            () => AgvPlacing.PlaceAsync((_, _, _, _) => Task.FromResult(false), Placement, TestContext.Current.CancellationToken));

        Assert.Contains("AG0001", refused.Message, StringComparison.Ordinal);
        Assert.Contains("置けません", refused.Message, StringComparison.Ordinal);
    }
}
