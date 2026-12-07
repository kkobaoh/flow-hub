using FlowHub.Map;
using FlowHub.Map.Contracts;
using FlowHub.Traffic.Domain;
using FlowHub.Traffic.Contracts;

namespace FlowHub.Traffic.Tests;

/// <summary>
/// パネルごとの通る順番を守らせる仕組みのテスト。
/// </summary>
public class PassingOrderGateTests
{
    private static readonly AgvSerialNumber Agv1 = new("AG0001");
    private static readonly AgvSerialNumber Agv2 = new("AG0002");
    private static readonly PanelId M = new("M");

    private static PanelId[] Panels(params string[] ids) => ids.Select(id => new PanelId(id)).ToArray();

    /// <summary>AGV ごとの、これから使うパネルの並びを、テストで書き換えられる門。</summary>
    private static (PassingOrderGate Gate, Dictionary<AgvSerialNumber, IReadOnlyList<PanelId>> Remaining) Gate(params (string Panel, string[] Order)[] order)
    {
        var remaining = new Dictionary<AgvSerialNumber, IReadOnlyList<PanelId>>();
        var gate = new PassingOrderGate(agv => remaining.TryGetValue(agv, out var panels) ? panels : null);
        gate.Update(order.ToDictionary(o => o.Panel, o => (IReadOnlyList<string>)o.Order));
        return (gate, remaining);
    }

    [Fact]
    public void 一台だけ足すとそのAGVは今の順番のどのAGVよりもあとに通り前の順番の位置は捨てる()
    {
        var agv3 = new AgvSerialNumber("AG0003");
        var (gate, remaining) = Gate(("M", ["AG0001", "AG0002"]), ("N", ["AG0003", "AG0001"]));
        remaining[Agv1] = Panels("N", "M", "S");
        remaining[Agv2] = Panels("E", "M", "W");
        remaining[agv3] = Panels("X", "M", "S");

        // 足した計画では、時刻の上は AG0003 が先に M を通るが、今の順番の AGV は入れ替えない
        gate.Append(agv3, new Dictionary<string, IReadOnlyList<string>>
        {
            ["X"] = ["AG0003"],
            ["M"] = ["AG0003", "AG0002", "AG0001"],
            ["S"] = ["AG0001", "AG0003"],
        });

        var first = gate.Ahead(agv3, Panels("M"));
        remaining[Agv1] = Panels("S"); // AG0001 が M を通り終えた
        var second = gate.Ahead(agv3, Panels("M"));

        Assert.Equal([Agv1], first);
        Assert.Equal([Agv2], second);
        Assert.Empty(gate.Ahead(agv3, Panels("S"))); // 足した計画のほかの AGV の順番は使わない
        Assert.True(gate.IsMyTurn(agv3, Panels("X")));
        Assert.True(gate.IsMyTurn(Agv1, Panels("N"))); // 前の順番の AG0003 は捨てた
    }

    [Fact]
    public void 先に通る予定のAGVが通り終えるまで自分の番にならない()
    {
        var (gate, remaining) = Gate(("M", ["AG0001", "AG0002"]));
        remaining[Agv1] = Panels("N", "M", "S");
        remaining[Agv2] = Panels("E", "M", "W");

        var beforePassing = gate.IsMyTurn(Agv2, Panels("E", "M"));
        remaining[Agv1] = Panels("S"); // M を通り終えた
        var afterPassing = gate.IsMyTurn(Agv2, Panels("E", "M"));

        Assert.False(beforePassing);
        Assert.True(afterPassing);
        Assert.True(gate.IsMyTurn(Agv1, Panels("S")));
    }

    [Fact]
    public void 同じパネルを2回通るAGVの間に入るAGVは1回目を通り終えたら自分の番になる()
    {
        // M を AG0001、AG0002、AG0001 の順に通る
        var (gate, remaining) = Gate(("M", ["AG0001", "AG0002", "AG0001"]));
        remaining[Agv1] = Panels("N", "M", "X", "M"); // まだ1回目の前
        remaining[Agv2] = Panels("E", "M");

        var beforeFirst = gate.IsMyTurn(Agv2, [M]);
        remaining[Agv1] = Panels("X", "M"); // 1回目を通り終えた
        var afterFirst = gate.IsMyTurn(Agv2, [M]);
        var agv1SecondTime = gate.IsMyTurn(Agv1, [M]);

        Assert.False(beforeFirst);
        Assert.True(afterFirst);
        Assert.False(agv1SecondTime); // 2回目は、AG0002 が通り終えてから
    }

    [Fact]
    public void 計画にないパネルはいつでも自分の番()
    {
        var (gate, _) = Gate();

        Assert.True(gate.IsMyTurn(Agv1, [M]));
    }

    [Fact]
    public void 計画にないAGVが先に並んでいれば通り終えることはないので自分の番にならない()
    {
        // AG0009 は動かせない障害物（交通整理には登録されていない）
        var (gate, remaining) = Gate(("M", ["AG0009", "AG0001"]));
        remaining[Agv1] = Panels("N", "M");

        Assert.False(gate.IsMyTurn(Agv1, [M]));
    }
}
