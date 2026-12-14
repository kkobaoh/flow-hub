using FlowHub.Api.Composition.Screens;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.Works.Contracts;

namespace FlowHub.Api.Tests;

/// <summary>画面へ送るワークの形（所在）のテスト。</summary>
public class WorksViewTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 9, 9, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(DeviceWorkPhase.Processing, "processing")]
    [InlineData(DeviceWorkPhase.Finished, "finished")]
    public void 装置の上のワークは装置と段階を送る(DeviceWorkPhase phase, string expected)
    {
        var device = new DeviceSerialNumber("FR0001");
        var recipe = new Recipe(new RecipeId("R1"), [new RecipeStep([new RecipeStepDevice(device, new DeviceDataName("d"))])]);
        var stage = new WorkDesignated(recipe, new WorkSizeId("12インチ"), WorkPriority.None, 0);
        var work = new WorkRecord(new WorkNumber(1), new WorkId("W-1"), WorkForm.Framed, new OnDevice(device, phase), WorkEntrySource.Loader(new LoaderSerialNumber("LD0001")), At, At, stage);

        var wire = WorkWire.From(work);

        Assert.Equal(new WorkLocationWire("device", null, "FR0001", expected), wire.Location);
    }

    [Fact]
    public void AGVの中のワークは積んだ搬送を所在不明のワークはわけを送る()
    {
        var device = new DeviceSerialNumber("FR0001");
        var recipe = new Recipe(new RecipeId("R1"), [new RecipeStep([new RecipeStepDevice(device, new DeviceDataName("d"))])]);
        var stage = new WorkDesignated(recipe, new WorkSizeId("12インチ"), WorkPriority.None, 0);
        WorkRecord At(WorkLocation location) => new(new WorkNumber(1), new WorkId("W-1"), WorkForm.Framed, location, WorkEntrySource.Loader(new LoaderSerialNumber("LD0001")), At0, At0, stage);

        Assert.Equal(new WorkLocationWire("agv", null, Transport: 7), WorkWire.From(At(new InAgv(new TransportId(7)))).Location);
        Assert.Equal(new WorkLocationWire("unknown", null, Reason: "restartedOnAgv"), WorkWire.From(At(new WorkLocationUnknown(WorkLostReason.RestartedOnAgv))).Location);
    }

    [Fact]
    public void 入庫のもとはローダーか装置かとシリアルナンバーを送る()
    {
        var device = new DeviceSerialNumber("FR0001");
        WorkRecord From(WorkEntrySource source) =>
            new(new WorkNumber(1), new WorkId("W-1"), WorkForm.Framed, new OnDevice(device, DeviceWorkPhase.Processing), source, At0, At0, new WorkDesignated(new Recipe(new RecipeId("R1"), [new RecipeStep([new RecipeStepDevice(device, new DeviceDataName("d"))])]), new WorkSizeId("12インチ"), WorkPriority.None, 0));

        Assert.Equal(new WorkEntrySourceWire("loader", "LD0001"), WorkWire.From(From(WorkEntrySource.Loader(new LoaderSerialNumber("LD0001")))).EntrySource);
        Assert.Equal(new WorkEntrySourceWire("device", "FR0001"), WorkWire.From(From(WorkEntrySource.Device(device))).EntrySource);
    }

    [Fact]
    public void 所在を直すときに選べるローダーと装置を送る()
    {
        var state = WorksScreenState.Empty with { Loaders = [new LoaderSerialNumber("LD0001")], Devices = [new DeviceSerialNumber("FR0001")] };

        var snapshot = WorksSnapshot.From(1, state);

        Assert.Equal(["LD0001"], snapshot.Loaders);
        Assert.Equal(["FR0001"], snapshot.Devices);
    }

    private static readonly DateTimeOffset At0 = new(2026, 12, 9, 9, 0, 0, TimeSpan.Zero);
}
