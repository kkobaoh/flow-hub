using FlowHub.Equipment;
using FlowHub.Works.Contracts;

namespace FlowHub.Works.Tests;

/// <summary>ワークのサイズとフレームの種類の登録のテスト。DB に残さない登録を使う。</summary>
public class WorkSettingsTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void サイズとフレームの種類の名前は空にできず前後の空白を落とす()
    {
        Assert.Equal("12インチ", new WorkSizeId(" 12インチ ").Value);
        Assert.Equal("FR", new FrameTypeId("FR ").Value);
        Assert.ThrowsAny<ArgumentException>(() => new WorkSizeId(" "));
        Assert.ThrowsAny<ArgumentException>(() => new FrameTypeId(""));
    }

    [Fact]
    public async Task サイズを加えると名前の順に並び同じ名前は断り消せる()
    {
        var settings = InMemoryWorks.Create(InMemoryEquipment.Create());

        Assert.Equal(WorkSettingChangeResult.Saved, await settings.AddSizeAsync(new WorkSizeId("8インチ"), Token));
        Assert.Equal(WorkSettingChangeResult.Saved, await settings.AddSizeAsync(new WorkSizeId("12インチ"), Token));
        Assert.Equal(WorkSettingChangeResult.AlreadyRegistered, await settings.AddSizeAsync(new WorkSizeId("8インチ"), Token));
        Assert.Equal([new WorkSizeId("12インチ"), new WorkSizeId("8インチ")], settings.Sizes());

        Assert.Equal(WorkSettingChangeResult.Saved, await settings.DeleteSizeAsync(new WorkSizeId("8インチ"), Token));
        Assert.Equal(WorkSettingChangeResult.NotFound, await settings.DeleteSizeAsync(new WorkSizeId("8インチ"), Token));
        Assert.Equal([new WorkSizeId("12インチ")], settings.Sizes());
    }

    [Fact]
    public async Task フレームの種類を加えると名前の順に並び同じ名前は断り消せる()
    {
        var settings = InMemoryWorks.Create(InMemoryEquipment.Create());

        Assert.Equal(WorkSettingChangeResult.Saved, await settings.AddFrameTypeAsync(new FrameTypeId("FR2"), Token));
        Assert.Equal(WorkSettingChangeResult.Saved, await settings.AddFrameTypeAsync(new FrameTypeId("FR1"), Token));
        Assert.Equal(WorkSettingChangeResult.AlreadyRegistered, await settings.AddFrameTypeAsync(new FrameTypeId("FR1"), Token));
        Assert.Equal([new FrameTypeId("FR1"), new FrameTypeId("FR2")], settings.FrameTypes());

        Assert.Equal(WorkSettingChangeResult.Saved, await settings.DeleteFrameTypeAsync(new FrameTypeId("FR1"), Token));
        Assert.Equal(WorkSettingChangeResult.NotFound, await settings.DeleteFrameTypeAsync(new FrameTypeId("FR1"), Token));
        Assert.Equal([new FrameTypeId("FR2")], settings.FrameTypes());
    }
}
