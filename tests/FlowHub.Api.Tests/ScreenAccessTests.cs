using FlowHub.Api.Composition.Screens;

namespace FlowHub.Api.Tests;

public class ScreenAccessTests
{
    [Fact]
    public void マップだけを許可された利用者には搬送と在庫のデータを送らない()
    {
        var agv = new AgvSnapshot("AG0001", "P1", 0, "idle", "auto", false, 80)
        {
            Transport = new(1, "from", "to", "moving", false),
        };
        var visible = Assert.IsType<AgvsSnapshot>(ScreenAccess.Project(new(ScreenFeed.AgvsMethod, new AgvsSnapshot(1, [agv])), ["viewMap"]));
        Assert.Null(Assert.Single(visible.Agvs).Transport);
        Assert.Null(ScreenAccess.Project(new(ScreenFeed.EquipmentMethod, new EquipmentStatusSnapshot(1, [], [], ["品種"])), ["viewMap"]));
        Assert.Null(ScreenAccess.Project(new(ScreenFeed.AgvsMethod, new AgvsSnapshot(1, [agv])), []));
    }
}
