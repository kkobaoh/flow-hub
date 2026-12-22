using FlowHub.Map.Contracts;
using FlowHub.Traffic.Contracts;
using FlowHub.Traffic.Domain;

namespace FlowHub.Traffic.Tests;

/// <summary>
/// 待ちのグラフから輪を見つけることと、輪を解くために逃がす AGV と待機パネルを選ぶことのテスト。
/// </summary>
public class WaitCycleTests
{
    private static readonly AgvSerialNumber A = new("AGV-A");
    private static readonly AgvSerialNumber B = new("AGV-B");
    private static readonly AgvSerialNumber C = new("AGV-C");
    private static readonly DateTimeOffset T0 = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);

    private static Dictionary<AgvSerialNumber, IReadOnlyCollection<AgvSerialNumber>> Graph(params (AgvSerialNumber Waiter, AgvSerialNumber[] Blockers)[] edges) =>
        edges.ToDictionary(e => e.Waiter, e => (IReadOnlyCollection<AgvSerialNumber>)e.Blockers);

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

    private static EscapeOption Standby(string panel, int seconds) => new(new PanelId(panel), TimeSpan.FromSeconds(seconds));

    [Fact]
    public void 搬送のないAGVを先に選ぶ()
    {
        var decision = Escapes.Choose(
        [
            new EscapeCandidate(A, T0.AddMinutes(30), [Standby("S1", 5)]),
            new EscapeCandidate(B, NeededBy: null, [Standby("S1", 9)]),
        ]);

        var escape = Assert.IsType<Escape>(decision);
        Assert.Equal((B, new PanelId("S1")), (escape.Agv, escape.Standby));
        Assert.Contains("搬送のない", escape.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void 搬送中どうしなら必要時刻が一番遅いAGVを選ぶ()
    {
        var decision = Escapes.Choose(
        [
            new EscapeCandidate(A, T0.AddMinutes(30), [Standby("S1", 5)]),
            new EscapeCandidate(B, T0.AddMinutes(10), [Standby("S1", 5)]),
        ]);

        var escape = Assert.IsType<Escape>(decision);
        Assert.Equal(A, escape.Agv);
        Assert.Contains("必要時刻", escape.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void 同じならIDの順に選ぶ()
    {
        var decision = Escapes.Choose(
        [
            new EscapeCandidate(B, NeededBy: null, [Standby("S1", 5)]),
            new EscapeCandidate(A, NeededBy: null, [Standby("S1", 5)]),
        ]);

        Assert.Equal(A, Assert.IsType<Escape>(decision).Agv);
    }

    [Fact]
    public void 逃がす先までの予約が取れないAGVは飛ばす()
    {
        var decision = Escapes.Choose(
        [
            new EscapeCandidate(B, NeededBy: null, []),
            new EscapeCandidate(A, T0.AddMinutes(30), [Standby("S1", 5)]),
        ]);

        Assert.Equal(A, Assert.IsType<Escape>(decision).Agv);
    }

    [Fact]
    public void 逃がす先は移動コストが一番小さい待機パネルで同じならパネルのIDの順()
    {
        var decision = Escapes.Choose([new EscapeCandidate(A, NeededBy: null, [Standby("S3", 8), Standby("S2", 4), Standby("S1", 4)])]);

        var escape = Assert.IsType<Escape>(decision);
        Assert.Equal(new PanelId("S1"), escape.Standby);
        Assert.Contains("S1", escape.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void どのAGVも逃がせなければ逃がさない()
    {
        var decision = Escapes.Choose([new EscapeCandidate(A, NeededBy: null, []), new EscapeCandidate(B, T0, [])]);

        Assert.IsType<NoEscape>(decision);
    }
}
