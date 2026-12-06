using FlowHub.Map.Contracts;
using FlowHub.Traffic.Domain;

namespace FlowHub.Traffic.Tests;

/// <summary>
/// 動かす頼みの AGV を、全台の計画を立て直さずに一番あとに足せるかの判断のテスト。
/// </summary>
public class PlanAdditionTests
{
    private static readonly PanelId N = new("N");

    private static PanelId[] Panels(params string[] ids) => ids.Select(id => new PanelId(id)).ToArray();

    [Fact]
    public void 止まっていてほかのAGVが今いるパネルを通らないなら足せる()
    {
        Assert.Equal(PlanAdditionCheck.CanAdd, PlanAddition.Check(planned: true, moving: false, N, [Panels("E", "M", "W"), Panels("S")]));
    }

    [Fact]
    public void まだ一度も全台の計画を立てていなければ立て直す()
    {
        Assert.Equal(PlanAdditionCheck.NotPlannedYet, PlanAddition.Check(planned: false, moving: false, N, []));
    }

    [Fact]
    public void まだ動いていれば立て直す()
    {
        Assert.Equal(PlanAdditionCheck.StillMoving, PlanAddition.Check(planned: true, moving: true, N, []));
    }

    [Fact]
    public void 今いるパネルをほかのAGVがこれから通る予定なら立て直す()
    {
        Assert.Equal(PlanAdditionCheck.OnOthersRoute, PlanAddition.Check(planned: true, moving: false, N, [Panels("S"), Panels("E", "N", "W")]));
    }
}
