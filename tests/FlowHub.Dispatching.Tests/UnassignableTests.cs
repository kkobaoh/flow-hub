using FlowHub.Dispatching.Contracts;
using FlowHub.Dispatching.Domain;
using FlowHub.Map.Contracts;
using FlowHub.Traffic.Contracts;

namespace FlowHub.Dispatching.Tests;

/// <summary>割り当て待ちの搬送に、運べる AGV がいるかの判断のテスト（plan.md PR-15）。</summary>
public class UnassignableTests
{
    private static readonly CarrierTypeId X = new("X");
    private static readonly AssignmentRequest Request = new(new PanelId("S"), X);

    private static AgvReach Agv(string id, CarrierTypeId carrier, bool controlled = true, bool special = false, ReachToSource reach = ReachToSource.Reachable) =>
        new(new AgvSerialNumber(id), carrier, controlled, special, reach);

    [Fact]
    public void キャリアの合うAGVでシステムが動かせるものがいなければ運べない()
    {
        Assert.Equal(new WaitingFor.NoCapableAgv(UnassignableReason.NoAgvForCarrier), Unassignable.Of(Request, [Agv("A1", new CarrierTypeId("Y")), Agv("A2", X, controlled: false)]));
    }

    [Fact]
    public void 特殊消耗品受け渡しパネルを通るなら走れるAGVがいなければ運べない()
    {
        Assert.Equal(new WaitingFor.NoCapableAgv(UnassignableReason.NoAgvForSpecialTransfer), Unassignable.Of(Request with { RequiresSpecialTransfer = true }, [Agv("A1", X)]));
    }

    [Fact]
    public void 位置のわかるどのAGVからも行けなければ運べないが位置のわからないAGVがいれば決めつけない()
    {
        Assert.Equal(new WaitingFor.NoCapableAgv(UnassignableReason.NoRoute), Unassignable.Of(Request, [Agv("A1", X, reach: ReachToSource.NoRoute)]));
        Assert.Equal(WaitingFor.AgvToBeFree, Unassignable.Of(Request, [Agv("A1", X, reach: ReachToSource.NoRoute), Agv("A2", X, reach: ReachToSource.PositionUnknown)]));
        Assert.Equal(WaitingFor.AgvToBeFree, Unassignable.Of(Request, [Agv("A1", X, reach: ReachToSource.NoRoute), Agv("A2", X)]));
    }
}
