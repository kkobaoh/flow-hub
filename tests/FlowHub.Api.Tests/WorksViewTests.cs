using FlowHub.Api.Composition.Screens;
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
        var work = new WorkRecord(new WorkId("W-1"), WorkForm.Framed, new OnDevice(device, phase), new LoaderSerialNumber("LD0001"), At, At, stage);

        var wire = WorkWire.From(work);

        Assert.Equal(new WorkLocationWire("device", null, "FR0001", expected), wire.Location);
    }
}
