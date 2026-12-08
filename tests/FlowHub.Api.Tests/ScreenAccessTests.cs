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

    [Fact]
    public void マップの編集だけを許可された利用者にはワークの設定を送らずワークの一覧はワークの閲覧があるときだけ送る()
    {
        var configuration = new ConfigurationSnapshot(1, [], [], [], [], [], [])
        {
            WorkSizes = ["12インチ"],
            FrameTypes = ["FR"],
            DeviceWorkSettings = [new DeviceWorkSettingWire("AA0001", "bare", "framed", 1)],
            Loaders = [new LoaderWire("LD0001", "L1", "bare", "framed", 2)],
            Recipes = [new RecipeWire("R1", [[new RecipeDeviceWire("AA0001", "d")]])],
        };
        var message = new ScreenMessage(ScreenFeed.ConfigurationMethod, configuration);

        var full = Assert.IsType<ConfigurationSnapshot>(ScreenAccess.Project(message, ["viewConsumableConfig"]));
        Assert.Single(full.Recipes);
        var locations = Assert.IsType<ConfigurationSnapshot>(ScreenAccess.Project(message, ["viewMapEdit"]));
        Assert.True(locations.LocationsOnly);
        Assert.Empty(locations.WorkSizes);
        Assert.Empty(locations.FrameTypes);
        Assert.Empty(locations.DeviceWorkSettings);
        Assert.Empty(locations.Recipes);
        Assert.Equal([new LoaderWire("LD0001", "L1", null, null, null)], locations.Loaders); // 場所（受け渡しパネル）だけ

        var works = new ScreenMessage(ScreenFeed.WorksMethod, WorksSnapshot.From(1, WorksScreenState.Empty));
        Assert.NotNull(ScreenAccess.Project(works, ["viewWorks"]));
        Assert.Null(ScreenAccess.Project(works, ["viewConsumableConfig"]));
    }
}
