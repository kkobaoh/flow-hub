using FlowHub.Dispatching.Contracts;
using FlowHub.Dispatching.Domain;
using FlowHub.Map.Contracts;
using FlowHub.Traffic.Contracts;

namespace FlowHub.Dispatching.Tests;

/// <summary>寄せておく頼みの判断（寄せる先のパネル、寄せる AGV の選び方）のテスト。</summary>
public class AgvApproachRulesTests
{
    private static readonly CarrierTypeId CarrierX = new("X");
    private static readonly CarrierTypeId CarrierY = new("Y");
    private static readonly ChargingPolicy Policy = new(GoChargeBelowPercent: 20, ResumeAtPercent: 80);
    private static readonly PanelId A = new("A");
    private static readonly PanelId B = new("B");
    private static readonly PanelId D = new("D");
    private static readonly PanelId W = new("W");

    private static MapSnapshot Map() =>
        MapSnapshot.Create(
            [new Panel(A, PanelType.Normal, false), new Panel(B, PanelType.Normal, false), new Panel(D, PanelType.Transfer, false), new Panel(W, PanelType.Standby, false)],
            [new Connection(A, B, 800, new Heading(90), false), new Connection(B, D, 800, new Heading(0), false), new Connection(A, W, 800, new Heading(180), false)]).Snapshot;

    private static AgvCandidate Agv(string id, bool isIdle = true, int battery = 100, CarrierTypeId? carrier = null, long distance = 0, bool loaded = false, string at = "A") =>
        new(new AgvSerialNumber(id), new KnownAgvPosition(new PanelId(at), new Heading(0)), isIdle, battery, RecoveringCharge: false, Policy, carrier ?? CarrierX, distance, loaded);

    [Fact]
    public void 寄せる先は受け渡しパネルに隣り合う通常パネル()
    {
        Assert.Equal(B, AgvApproachRules.SpotOf(Map(), D));
    }

    [Fact]
    public void 受け渡しパネルでないパネルとマップにないパネルは寄せる先を選べない()
    {
        Assert.Null(AgvApproachRules.SpotOf(Map(), A));
        Assert.Null(AgvApproachRules.SpotOf(Map(), W)); // 待機パネル
        Assert.Null(AgvApproachRules.SpotOf(Map(), new PanelId("NOWHERE")));
    }

    [Fact]
    public void 一番近いAGVを選び同じなら累計の走行距離が短いAGVそれも同じならIDの順()
    {
        var costs = new Dictionary<string, TimeSpan?> { ["AG0001"] = TimeSpan.FromSeconds(30), ["AG0002"] = TimeSpan.FromSeconds(10), ["AG0003"] = TimeSpan.FromSeconds(10), ["AG0004"] = TimeSpan.FromSeconds(10) };

        var choice = AgvApproachRules.Choose(CarrierX, [Agv("AG0001"), Agv("AG0002", distance: 500), Agv("AG0004", distance: 100), Agv("AG0003", distance: 100)], new HashSet<AgvSerialNumber>(), D, B, agv => costs[agv.Id.Value]);

        var chosen = Assert.IsType<AgvApproachChoice.Chosen>(choice);
        Assert.Equal(new AgvSerialNumber("AG0003"), chosen.Agv);
        Assert.Equal(TimeSpan.FromSeconds(10), chosen.Cost);
        Assert.Equal(B, chosen.Spot); // 受け渡しパネルの手前のパネルへ寄せる
        Assert.Contains("4 台", chosen.Why, StringComparison.Ordinal);
    }

    [Fact]
    public void 受け渡しパネルにもういる空のAGVは動かさずそこを寄せた先にする()
    {
        // 手前のパネル B にいる AGV（動く時間 0）がいても、受け渡しパネル D にいる AGV を先に選ぶ（2026-12-15 に決定）
        var choice = AgvApproachRules.Choose(
            CarrierX, [Agv("AG0001", at: "B"), Agv("AG0002", at: "D")], new HashSet<AgvSerialNumber>(), D, B, agv => agv.Id.Value == "AG0001" ? TimeSpan.Zero : TimeSpan.FromSeconds(5));

        var chosen = Assert.IsType<AgvApproachChoice.Chosen>(choice);
        Assert.Equal(new AgvSerialNumber("AG0002"), chosen.Agv);
        Assert.Equal(D, chosen.Spot); // 手前のパネルへ下がらせない
        Assert.Equal(TimeSpan.Zero, chosen.Cost);
        Assert.Contains("動かしません", chosen.Why, StringComparison.Ordinal);
    }

    [Fact]
    public void 受け渡しパネルにいても寄せられないAGVはそこにいるものとして選ばない()
    {
        // 積んだまま・キャリアの違う・ほかへ寄せている AGV は、受け渡しパネルにいても選ばない
        var candidates = new[] { Agv("AG0001", loaded: true, at: "D"), Agv("AG0002", carrier: CarrierY, at: "D"), Agv("AG0003", at: "D"), Agv("AG0004") };

        var choice = AgvApproachRules.Choose(CarrierX, candidates, new HashSet<AgvSerialNumber> { new("AG0003") }, D, B, _ => TimeSpan.FromSeconds(7));

        var chosen = Assert.IsType<AgvApproachChoice.Chosen>(choice);
        Assert.Equal(new AgvSerialNumber("AG0004"), chosen.Agv);
        Assert.Equal(B, chosen.Spot);
    }

    [Fact]
    public void 待機中でないAGV充電残量が足りないAGV積んだままのAGVキャリアの違うAGVほかへ寄せているAGV行けないAGVは選ばない()
    {
        var candidates = new[]
        {
            Agv("AG0001", isIdle: false),
            Agv("AG0002", battery: 10),
            Agv("AG0003", loaded: true),
            Agv("AG0004", carrier: CarrierY),
            Agv("AG0005"),
            Agv("AG0006"),
        };

        var choice = AgvApproachRules.Choose(CarrierX, candidates, new HashSet<AgvSerialNumber> { new("AG0005") }, D, B, agv => agv.Id.Value == "AG0006" ? null : TimeSpan.FromSeconds(1));

        Assert.Contains("いません", Assert.IsType<AgvApproachChoice.None>(choice).Why, StringComparison.Ordinal);
    }
}
