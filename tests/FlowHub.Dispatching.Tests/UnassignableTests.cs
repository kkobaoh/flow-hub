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

    [Fact]
    public void 搬送元へ行けるかは位置がわからなければわからず割り当てで求めた移動コストがあればそれでなければマップのつながりで決める()
    {
        var source = new PanelId("S");
        var reachable = new HashSet<PanelId> { source };
        var unreachable = new HashSet<PanelId>();

        Assert.Equal(ReachToSource.PositionUnknown, Unassignable.ReachOf(null, source, estimatedReachable: true));
        Assert.Equal(ReachToSource.NoRoute, Unassignable.ReachOf(reachable, source, estimatedReachable: false)); // 向きのせいで行けない
        Assert.Equal(ReachToSource.Reachable, Unassignable.ReachOf(unreachable, source, estimatedReachable: true));
        Assert.Equal(ReachToSource.Reachable, Unassignable.ReachOf(reachable, source, estimatedReachable: null));
        Assert.Equal(ReachToSource.NoRoute, Unassignable.ReachOf(unreachable, source, estimatedReachable: null));
    }

    [Fact]
    public void 運べないことは待ちはじめに1回だけ知らせわけが変わったらまた知らせる()
    {
        var notices = new UnassignableNotices();
        var id = new TransportId(1);
        var noAgv = new WaitingFor.NoCapableAgv(UnassignableReason.NoAgvForCarrier);
        var noRoute = new WaitingFor.NoCapableAgv(UnassignableReason.NoRoute);

        Assert.True(notices.ShouldNotify(id, noAgv));
        Assert.False(notices.ShouldNotify(id, noAgv));
        Assert.True(notices.ShouldNotify(id, noRoute));
    }

    [Fact]
    public void 運べるAGVが戻るか待ち行列から外れたらまた知らせられる()
    {
        var notices = new UnassignableNotices();
        var first = new TransportId(1);
        var second = new TransportId(2);
        var third = new TransportId(3);
        var noAgv = new WaitingFor.NoCapableAgv(UnassignableReason.NoAgvForCarrier);
        notices.ShouldNotify(first, noAgv);
        notices.ShouldNotify(second, noAgv);
        notices.ShouldNotify(third, noAgv);

        Assert.False(notices.ShouldNotify(first, WaitingFor.AgvToBeFree));
        notices.KeepOnly([third]); // 2 は割り当てたか、取りやめた
        notices.Forget(third); // 3 は忘れた

        Assert.True(notices.ShouldNotify(first, noAgv));
        Assert.True(notices.ShouldNotify(second, noAgv));
        Assert.True(notices.ShouldNotify(third, noAgv));
    }
}
