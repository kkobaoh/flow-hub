using FlowHub.Dispatching.Contracts;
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
    public async Task ワークを運ぶキャリアの種類は最初は決めておらず形ごとに決めて変えられる()
    {
        var settings = InMemoryWorks.Create(InMemoryEquipment.Create());
        Assert.Equal(WorkCarrier.NotSet, settings.CarrierFor(WorkForm.Framed));
        Assert.Equal(WorkCarrier.NotSet, settings.CarrierFor(WorkForm.Bare));

        Assert.Equal(WorkSettingChangeResult.Saved, await settings.SetCarrierAsync(WorkForm.Framed, new CarrierTypeId("frame-carrier"), Token));
        Assert.Equal(WorkSettingChangeResult.Saved, await settings.SetCarrierAsync(WorkForm.Bare, new CarrierTypeId("bare-carrier"), Token));
        Assert.Equal(WorkSettingChangeResult.Saved, await settings.SetCarrierAsync(WorkForm.Framed, new CarrierTypeId("frame-carrier-2"), Token));

        Assert.Equal(WorkCarrier.Of(new CarrierTypeId("frame-carrier-2")), settings.CarrierFor(WorkForm.Framed));
        Assert.Equal(WorkCarrier.Of(new CarrierTypeId("bare-carrier")), settings.CarrierFor(WorkForm.Bare));
        Assert.Throws<ArgumentOutOfRangeException>(() => settings.CarrierFor((WorkForm)99));
    }

    [Fact]
    public async Task ワークを運ぶキャリアの種類を決めたら運ぶのを待っているワークを選び直すきっかけを知らせる()
    {
        var publisher = new RecordingPublisher();
        var settings = InMemoryWorks.Create(InMemoryEquipment.Create(), publisher, new Microsoft.Extensions.Time.Testing.FakeTimeProvider());

        await settings.SetCarrierAsync(WorkForm.Framed, new CarrierTypeId("frame-carrier"), Token);

        Assert.Single(publisher.Published.OfType<WorkWaitingChanged>()); // 決めたキャリアで運べるワークがあるかもしれない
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
