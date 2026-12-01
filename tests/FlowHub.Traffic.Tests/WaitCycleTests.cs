using FlowHub.Map.Contracts;
using FlowHub.Traffic.Contracts;
using FlowHub.Traffic.Domain;

namespace FlowHub.Traffic.Tests;

/// <summary>
/// 待ちのグラフから輪を見つけることと、輪を解くために逃がす AGV と待機パネルを選ぶことのテスト。
/// </summary>
public class WaitCycleTests
{
    private static readonly AgvId A = new("AGV-A");
    private static readonly AgvId B = new("AGV-B");
    private static readonly AgvId C = new("AGV-C");
    private static readonly DateTimeOffset T0 = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);

    private static Dictionary<AgvId, IReadOnlyCollection<AgvId>> Graph(params (AgvId Waiter, AgvId[] Blockers)[] edges) =>
        edges.ToDictionary(e => e.Waiter, e => (IReadOnlyCollection<AgvId>)e.Blockers);

    // ---- 輪を見つける ----

    [Fact]
    public void 互いに待っていれば輪にする()
    {
        var cycle = WaitCycles.Find(Graph((A, [B]), (B, [A])));

        Assert.Equal([A, B], cycle);
    }

    [Fact]
    public void 三台で輪になっていれば輪の三台をIDの順に返す()
    {
        var cycle = WaitCycles.Find(Graph((C, [A]), (A, [B]), (B, [C])));

        Assert.Equal([A, B, C], cycle);
    }

    [Fact]
    public void 一方向に待っているだけなら輪はない()
    {
        Assert.Empty(WaitCycles.Find(Graph((A, [B]), (B, [C]))));
    }

    [Fact]
    public void 輪につながっているだけのAGVは輪に入れない()
    {
        var cycle = WaitCycles.Find(Graph((C, [A]), (A, [B]), (B, [A])));

        Assert.Equal([A, B], cycle);
    }

    [Fact]
    public void だれも待っていなければ輪はない()
    {
        Assert.Empty(WaitCycles.Find(Graph()));
    }

    // ---- 逃がす AGV と待機パネルを選ぶ ----

    private static EvacuationOption Standby(string panel, int seconds) => new(new PanelId(panel), TimeSpan.FromSeconds(seconds));

    [Fact]
    public void 搬送のないAGVを先に選ぶ()
    {
        var decision = Evacuations.Choose(
        [
            new EvacuationCandidate(A, T0.AddMinutes(30), [Standby("S1", 5)]),
            new EvacuationCandidate(B, NeededBy: null, [Standby("S1", 9)]),
        ]);

        var evacuate = Assert.IsType<Evacuate>(decision);
        Assert.Equal((B, new PanelId("S1")), (evacuate.Agv, evacuate.Standby));
        Assert.Contains("搬送のない", evacuate.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void 搬送中どうしなら必要時刻が一番遅いAGVを選ぶ()
    {
        var decision = Evacuations.Choose(
        [
            new EvacuationCandidate(A, T0.AddMinutes(30), [Standby("S1", 5)]),
            new EvacuationCandidate(B, T0.AddMinutes(10), [Standby("S1", 5)]),
        ]);

        var evacuate = Assert.IsType<Evacuate>(decision);
        Assert.Equal(A, evacuate.Agv);
        Assert.Contains("必要時刻", evacuate.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void 同じならIDの順に選ぶ()
    {
        var decision = Evacuations.Choose(
        [
            new EvacuationCandidate(B, NeededBy: null, [Standby("S1", 5)]),
            new EvacuationCandidate(A, NeededBy: null, [Standby("S1", 5)]),
        ]);

        Assert.Equal(A, Assert.IsType<Evacuate>(decision).Agv);
    }

    [Fact]
    public void 逃がす先までの予約が取れないAGVは飛ばす()
    {
        var decision = Evacuations.Choose(
        [
            new EvacuationCandidate(B, NeededBy: null, []),
            new EvacuationCandidate(A, T0.AddMinutes(30), [Standby("S1", 5)]),
        ]);

        Assert.Equal(A, Assert.IsType<Evacuate>(decision).Agv);
    }

    [Fact]
    public void 逃がす先は移動コストが一番小さい待機パネルで同じならパネルのIDの順()
    {
        var decision = Evacuations.Choose([new EvacuationCandidate(A, NeededBy: null, [Standby("S3", 8), Standby("S2", 4), Standby("S1", 4)])]);

        var evacuate = Assert.IsType<Evacuate>(decision);
        Assert.Equal(new PanelId("S1"), evacuate.Standby);
        Assert.Contains("S1", evacuate.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void どのAGVも逃がせなければ逃がさない()
    {
        var decision = Evacuations.Choose([new EvacuationCandidate(A, NeededBy: null, []), new EvacuationCandidate(B, T0, [])]);

        Assert.IsType<NoEvacuation>(decision);
    }
}
