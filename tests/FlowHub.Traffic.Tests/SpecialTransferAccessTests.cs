using FlowHub.BuildingBlocks;
using FlowHub.Map.Contracts;
using FlowHub.Routing;
using FlowHub.Routing.Contracts;
using FlowHub.Traffic.Application;
using FlowHub.Traffic.Contracts;

namespace FlowHub.Traffic.Tests;

/// <summary>
/// 特殊消耗品受け渡しパネルを走れる AGV と走れない AGV のテスト。
/// </summary>
/// <remarks>
/// A →(90度) X →(90度) B。X は特殊消耗品受け渡しパネル（キャリアを下ろす角度は 45度）。AGV は A で東（90度）を向いている。
/// </remarks>
public class SpecialTransferAccessTests
{
    private static readonly AgvSerialNumber Agv = new("AG0001");
    private static readonly CancellationToken None = CancellationToken.None;

    private static PanelId P(string id) => new(id);

    private static async Task<TrafficService> ReadyAsync(bool canTravelSpecialTransfer, ControlStatus control = ControlStatus.Auto)
    {
        var service = TrafficFactory.Create(TrafficFactory.SpecialTransferLine(), new IgnoringPublisher(), TrafficFactory.Clock());
        await service.ReadyAgvAsync(Agv, new Pose("A", 90), canTravelSpecialTransfer, control);
        return service;
    }

    [Fact]
    public async Task 走れないAGVは特殊消耗品受け渡しパネルを通れない()
    {
        var service = await ReadyAsync(canTravelSpecialTransfer: false);

        Assert.Equal(MoveEstimate.Unreachable, service.EstimateMoveCost(Agv, P("B")));
        Assert.Equal(MoveResult.NoRoute, await service.MoveAgvAsync(Agv, P("B"), MoveDeadline.None, "move", None));
        Assert.Equal(MoveResult.NoRoute, await service.MoveAgvAsync(Agv, P("X"), MoveDeadline.None, "move", None));
    }

    [Fact]
    public async Task 走れるAGVは特殊消耗品受け渡しパネルを通れる()
    {
        var service = await ReadyAsync(canTravelSpecialTransfer: true);

        Assert.IsType<ReachableEstimate>(service.EstimateMoveCost(Agv, P("B")));
        Assert.Equal(MoveResult.Started, await service.MoveAgvAsync(Agv, P("B"), MoveDeadline.None, "move", None));
    }

    [Fact]
    public async Task 走れないAGVはマニュアルの1つずつの動作でも特殊消耗品受け渡しパネルに入れない()
    {
        var service = await ReadyAsync(canTravelSpecialTransfer: false, ControlStatus.Manual);

        Assert.Equal(ManualStepResult.NotAllowed, await service.ManualStepAsync(Agv, new ManualForward(), None));
        Assert.Equal(ManualMoveResult.NoRoute, await service.ManualMoveAsync(Agv, P("B"), arrival: null, None));
    }

    [Fact]
    public async Task 走れるAGVはマニュアルの1つずつの動作で特殊消耗品受け渡しパネルに入れる()
    {
        var service = await ReadyAsync(canTravelSpecialTransfer: true, ControlStatus.Manual);

        Assert.Equal(ManualStepResult.Accepted, await service.ManualStepAsync(Agv, new ManualForward(), None));
    }

    [Fact]
    public async Task AGVの様子に特殊消耗品受け渡しパネルを走れるかが載る()
    {
        var canTravel = await ReadyAsync(canTravelSpecialTransfer: true);
        var cannot = await ReadyAsync(canTravelSpecialTransfer: false);

        Assert.True(canTravel.GetAgv(Agv).CanTravelSpecialTransfer);
        Assert.False(cannot.GetAgv(Agv).CanTravelSpecialTransfer);
    }
}
