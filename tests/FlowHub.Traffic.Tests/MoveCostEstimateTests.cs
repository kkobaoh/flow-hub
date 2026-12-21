using FlowHub.Map.Contracts;
using FlowHub.Routing.Contracts;
using FlowHub.Traffic.Application;
using FlowHub.Traffic.Contracts;
using FlowHub.Traffic.Domain;
using Microsoft.Extensions.Time.Testing;

namespace FlowHub.Traffic.Tests;

/// <summary>
/// 移動コストの見積もり（配車が、割り当てのたびに待っている搬送 × AGV で頼む）を、同じ入力なら覚えた答えで返すテスト
/// （tests/FlowHub.PerformanceTests/README.md「在庫が変わったときの続きの処理」）。
/// </summary>
public class MoveCostEstimateTests
{
    private static readonly AgvSerialNumber Agv1 = new("AG0001");
    private static readonly AgvSerialNumber Agv2 = new("AG0002");
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 9, 0, 0, TimeSpan.Zero);
    private static readonly CancellationToken None = CancellationToken.None;

    private static async Task<(TrafficService Service, CountingRoutePlanner Router, Map.Contracts.IMapEditor Map)> SetupAsync()
    {
        var map = TrafficFactory.Crossroads();
        var router = new CountingRoutePlanner();
        var service = TrafficFactory.Create(map, new IgnoringPublisher(), new FakeTimeProvider(Now), routePlanner: router);
        await service.ReadyAgvAsync(Agv1, new Pose("N", 180));
        await service.ReadyAgvAsync(Agv2, new Pose("E", 270));
        return (service, router, map);
    }

    [Fact]
    public async Task 同じAGVの同じ姿勢から同じ行き先なら経路を探し直さず同じ答えを返す()
    {
        var (service, router, _) = await SetupAsync();
        using var _1 = service;

        var first = service.EstimateMoveCost(Agv1, new PanelId("S"));
        var calls = router.Calls;
        var again = service.EstimateMoveCost(Agv1, new PanelId("S"));

        Assert.Equal(first, again);
        Assert.Equal(calls, router.Calls);
        service.EstimateMoveCost(Agv1, new PanelId("W")); // 行き先が違えば探す
        Assert.Equal(calls + 1, router.Calls);
    }

    [Fact]
    public async Task 姿勢か速さかマップの版が変わったら探し直す()
    {
        var (service, router, map) = await SetupAsync();
        using var _1 = service;
        var before = service.EstimateMoveCost(Agv1, new PanelId("S"));

        // 速さが変わった
        service.UpdateAgvMotion(Agv1, new AgvMotion(250, 125, 45), canTravelSpecialTransfer: false);
        var slower = service.EstimateMoveCost(Agv1, new PanelId("S"));
        Assert.NotEqual(before, slower);

        // 姿勢が変わった（動いた）
        var calls = router.Calls;
        await service.MoveAgvAsync(Agv1, new PanelId("M"), MoveDeadline.None, "move", None);
        var motion = (await service.HandleCommandRequestAsync(Agv1, 1, None)).OfType<MotionCommand>().Single();
        await service.HandleMoveCompletedAsync(Agv1, motion.Number, MoveDirection.Forward, new PanelId("M"), None);
        calls = router.Calls;
        service.EstimateMoveCost(Agv1, new PanelId("S"));
        Assert.Equal(calls + 1, router.Calls);

        // 新しいマップの版を公開した
        await map.PublishAsync(map.Current is PublishedMap { Snapshot: var snapshot } ? MapSnapshot.Create(snapshot.Panels, snapshot.Connections).Snapshot! : throw new InvalidOperationException(), TestContext.Current.CancellationToken);
        calls = router.Calls;
        service.EstimateMoveCost(Agv1, new PanelId("S"));
        Assert.Equal(calls + 1, router.Calls);
    }

    [Fact]
    public async Task AGVごとに覚える()
    {
        var (service, router, _) = await SetupAsync();
        using var _1 = service;
        service.EstimateMoveCost(Agv1, new PanelId("S"));
        var calls = router.Calls;

        service.EstimateMoveCost(Agv2, new PanelId("S"));

        Assert.Equal(calls + 1, router.Calls);
    }
}
