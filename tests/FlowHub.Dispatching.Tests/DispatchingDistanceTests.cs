using FlowHub.BuildingBlocks;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Dispatching.Application;
using FlowHub.Dispatching.Contracts;
using Microsoft.Extensions.Time.Testing;
using FlowHub.Dispatching.Domain;
using FlowHub.Map;
using FlowHub.Map.Contracts;
using FlowHub.Traffic.Contracts;

namespace FlowHub.Dispatching.Tests;

/// <summary>
/// パネルからパネルへの経路の距離（ステーションの選び方の「装置から近い順」に使う）のテスト。
/// </summary>
/// <remarks>
/// S（ステーション）─800─ A ─1200─ D（装置）。A ─500─ X（特殊消耗品受け渡しパネル）─500─ N ─200─ E（装置）。
/// A から B へ（300）と、B から M へ（400）は一方通行で、M ─200─ A。
/// </remarks>
public class DispatchingDistanceTests
{
    private static readonly AgvSerialNumber Agv1 = new("AG0001");
    private static readonly CarrierTypeId CarrierX = new("X");
    private static readonly CarrierTypeId CarrierY = new("Y");
    private static readonly PanelId A = new("A");
    private static readonly PanelId B = new("B");
    private static readonly PanelId S = new("S");
    private static readonly PanelId D = new("D");
    private static readonly PanelId E = new("E");
    private static readonly PanelId N = new("N");
    private static readonly PanelId M = new("M");
    private static readonly PanelId X = new("X");
    private static readonly DateTimeOffset Now = new(2026, 11, 20, 9, 0, 0, TimeSpan.Zero);
    private static readonly CancellationToken None = CancellationToken.None;

    private static MapSnapshot Snapshot() =>
        MapSnapshot.Create(
            [
                new Panel(A, PanelType.Normal, false),
                new Panel(B, PanelType.Normal, false),
                new Panel(N, PanelType.Normal, false),
                new Panel(M, PanelType.Normal, false),
                new Panel(S, PanelType.Transfer, false),
                new Panel(D, PanelType.Transfer, false),
                new Panel(E, PanelType.Transfer, false),
                new Panel(X, PanelType.SpecialTransfer, false) { CarrierLoweringHeading = LoweringHeading.At(new Heading(0)) },
            ],
            [
                new Connection(S, A, 800, new Heading(90), false),
                new Connection(A, D, 1200, new Heading(90), false),
                new Connection(A, X, 500, new Heading(0), false),
                new Connection(X, N, 500, new Heading(0), false),
                new Connection(N, E, 200, new Heading(0), false),
                new Connection(A, B, 300, new Heading(180), true),
                new Connection(B, M, 400, new Heading(270), true),
                new Connection(M, A, 200, new Heading(0), false),
            ]).Snapshot!;

    [Fact]
    public void 一番短い経路のつながりの距離の合計を出し一方通行を守る()
    {
        var map = Snapshot();

        Assert.Equal(2000, PathDistance.Shortest(map, S, D, canTravelSpecialTransfer: false));
        Assert.Equal(2000, PathDistance.Shortest(map, D, S, canTravelSpecialTransfer: false));
        Assert.Equal(0, PathDistance.Shortest(map, S, S, canTravelSpecialTransfer: false));
        Assert.Equal(1100, PathDistance.Shortest(map, S, B, canTravelSpecialTransfer: false));
        Assert.Equal(1400, PathDistance.Shortest(map, B, S, canTravelSpecialTransfer: false));
        Assert.Null(PathDistance.Shortest(map, S, new PanelId("Z"), canTravelSpecialTransfer: false));
    }

    [Fact]
    public void 行けるパネルは一番短い経路の距離が求まるパネルと同じ()
    {
        var map = Snapshot();

        foreach (var special in new[] { true, false })
        {
            foreach (var from in map.Panels.Select(p => p.Id).Append(new PanelId("Z")))
            {
                var expected = map.Panels.Select(p => p.Id).Where(to => PathDistance.Shortest(map, from, to, special) is not null).ToHashSet();
                Assert.Equal(expected, PathDistance.ReachableFrom(map, from, special));
            }
        }
    }

    [Fact]
    public void 一つの始まりからまとめて求めた距離は1件ずつ求めた距離と同じ()
    {
        var map = Snapshot();
        var targets = map.Panels.Select(p => p.Id).Append(new PanelId("Z")).ToArray();

        foreach (var special in new[] { true, false })
        {
            foreach (var from in targets)
            {
                var all = PathDistance.ShortestTo(map, from, targets, special);
                Assert.Equal(targets.Select(to => PathDistance.Shortest(map, from, to, special)), targets.Select(to => all[to]));
            }
        }
    }

    [Fact]
    public void 特殊消耗品受け渡しパネルは走れるときだけ通る()
    {
        var map = Snapshot();

        Assert.Equal(2000, PathDistance.Shortest(map, S, E, canTravelSpecialTransfer: true));
        Assert.Null(PathDistance.Shortest(map, S, E, canTravelSpecialTransfer: false));
        Assert.Null(PathDistance.Shortest(map, S, X, canTravelSpecialTransfer: false));
    }

    private static DispatchingService Setup(bool canTravelSpecialTransfer)
    {
        var store = InMemoryMap.Create();
        store.Publish(Snapshot());
        var traffic = new FakeTraffic();
        var service = new DispatchingService(traffic, store, new IgnoringPublisher(), new FakeTimeProvider(Now));
        traffic.Set(Agv1, A, canTravelSpecialTransfer: canTravelSpecialTransfer);
        service.RegisterAgv(Agv1, CarrierX, goChargeBelowPercent: 20, resumeAtPercent: 80);
        return service;
    }

    [Fact]
    public async Task そのキャリアのAGVのどれかが走れれば特殊消耗品受け渡しパネルを通る()
    {
        var capable = Setup(canTravelSpecialTransfer: true);
        var notCapable = Setup(canTravelSpecialTransfer: false);

        Assert.Equal(TravelDistance.Of(2000), await capable.EstimateDistanceAsync(DistanceStart.FromPanel(S, CarrierX), E, None));
        Assert.Equal(TravelDistance.Unreachable, await capable.EstimateDistanceAsync(DistanceStart.FromPanel(S, CarrierY), E, None));
        Assert.Equal(TravelDistance.Unreachable, await notCapable.EstimateDistanceAsync(DistanceStart.FromPanel(S, CarrierX), E, None));
        Assert.Equal(TravelDistance.Of(2000), await notCapable.EstimateDistanceAsync(DistanceStart.FromPanel(S, CarrierX), D, None));
    }

    [Fact]
    public async Task まとめて頼んだ距離は1件ずつ頼んだ答えと同じものを頼んだ順に返す()
    {
        var service = Setup(canTravelSpecialTransfer: true);
        DistanceRequest[] queries =
        [
            new(DistanceStart.FromPanel(S, CarrierX), E),
            new(DistanceStart.FromPanel(S, CarrierX), D),
            new(DistanceStart.FromPanel(S, CarrierY), E),
            new(DistanceStart.FromPanel(B, CarrierX), S),
            new(DistanceStart.FromAgvHolding(new TransportId(99)), S),
            new(DistanceStart.FromPanel(S, CarrierX), new PanelId("Z")),
            new(DistanceStart.FromPanel(S, CarrierX), E),
        ];

        var batch = await service.EstimateDistancesAsync(queries, None);

        var oneByOne = new List<TravelDistance>();
        foreach (var query in queries)
        {
            oneByOne.Add(await service.EstimateDistanceAsync(query.From, query.To, None));
        }

        Assert.Equal(oneByOne, batch);
        Assert.Empty(await service.EstimateDistancesAsync([], None));
    }

    [Fact]
    public async Task 積んだまま止まっているAGVがいなければ行けないとする()
    {
        var service = Setup(canTravelSpecialTransfer: false);

        Assert.Equal(TravelDistance.Unreachable, await service.EstimateDistanceAsync(DistanceStart.FromAgvHolding(new TransportId(99)), S, None));
    }
}
