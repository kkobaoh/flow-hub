using FlowHub.Map.Contracts;
using FlowHub.Map.Infrastructure;

namespace FlowHub.Map.Tests;

/// <summary>
/// パネルとつながりの写し（値の型 ⇔ 下書きの形 ⇔ DB の行）のテスト。どの項目も、行って戻って同じになること。
/// </summary>
public class MapCopyTests
{
    /// <summary>すべての項目に、既定でない値を入れたパネル。</summary>
    private static readonly Panel Special = new(new PanelId("SP1"), PanelType.SpecialTransfer, HasChargingPin: true)
    {
        CarrierLoweringHeading = LoweringHeading.At(new Heading(270)),
    };

    private static readonly PanelPlacement Placed = new(new GridPosition(3, 4), new CrossOffset(-25, 40), new Outline(1500, -800, 2000, 1600));

    private static readonly DraftPanel SpecialDraft = new("SP1", "SpecialTransfer", true, DraftLoweringHeading.Of(270), 3, 4, -25, 40, new DraftOutline(1500, -800, 2000, 1600));

    private static readonly Connection OneWayEast = new(new PanelId("A"), new PanelId("B"), 750, new Heading(90), OneWay: true);

    [Fact]
    public void パネルと描き方を下書きのパネルにすると全項目を写す()
    {
        Assert.Equal(SpecialDraft, DraftConversions.ToDraft(Special, Placed));
    }

    [Fact]
    public void 下ろす角度と外形がなければ下書きでもない()
    {
        var draft = DraftConversions.ToDraft(new Panel(new PanelId("A"), PanelType.Normal, false), new PanelPlacement(new GridPosition(0, 0), CrossOffset.None, PanelOutline.None));

        Assert.Equal(new DraftPanel("A", "Normal", false, DraftLoweringHeading.None, 0, 0, 0, 0, DraftPanelOutline.None), draft);
    }

    [Fact]
    public void 下書きのパネルからパネルと描き方を作ると全項目が戻る()
    {
        Assert.Equal(Special, DraftConversions.ToPanel(SpecialDraft));
        Assert.Equal(Placed, DraftConversions.ToPlacement(SpecialDraft));
    }

    [Fact]
    public void 下書きに下ろす角度と外形がなければパネルと描き方にもない()
    {
        var draft = new DraftPanel("A", "Standby", false, DraftLoweringHeading.None, 1, 2, 0, 0, DraftPanelOutline.None);

        Assert.Equal(LoweringHeading.None, DraftConversions.ToPanel(draft).CarrierLoweringHeading);
        Assert.Equal(PanelOutline.None, DraftConversions.ToPlacement(draft).Outline);
    }

    [Fact]
    public void つながりは下書きと行き来して同じになる()
    {
        var draft = DraftConversions.ToDraft(OneWayEast);

        Assert.Equal(new DraftConnection("A", "B", 750, 90, true), draft);
        Assert.Equal(OneWayEast, DraftConversions.ToConnection(draft));
    }

    [Fact]
    public void 下書きのパネルはDBの行と行き来して同じになる()
    {
        var row = MapRows.ToRow(5, 2, SpecialDraft);

        Assert.Equal((5, 2, "SP1", "SpecialTransfer", true, 270), (row.Version, row.Order, row.PanelId, row.Type, row.HasChargingPin, row.CarrierLoweringHeading));
        Assert.Equal((3, 4, -25, 40), (row.Column, row.Row, row.CrossOffsetEastMm, row.CrossOffsetSouthMm));
        Assert.Equal((1500, -800, 2000, 1600), (row.OutlineXMm, row.OutlineYMm, row.OutlineWidthMm, row.OutlineHeightMm));
        Assert.Equal(SpecialDraft, MapRows.ToDraft(row));
    }

    [Fact]
    public void 下ろす角度と外形がなければDBの行では空で外形の項目が1つでも空ならない()
    {
        var row = MapRows.ToRow(1, 0, new DraftPanel("A", "Normal", false, DraftLoweringHeading.None, 0, 0, 0, 0, DraftPanelOutline.None));

        Assert.Null(row.CarrierLoweringHeading);
        Assert.Equal(((int?)null, (int?)null, (int?)null, (int?)null), (row.OutlineXMm, row.OutlineYMm, row.OutlineWidthMm, row.OutlineHeightMm));
        Assert.Equal(DraftLoweringHeading.None, MapRows.ToDraft(row).CarrierLoweringHeading);

        row.OutlineXMm = 1;
        row.OutlineYMm = 2;
        row.OutlineWidthMm = 3;
        Assert.Equal(DraftPanelOutline.None, MapRows.ToDraft(row).Outline);
    }

    [Fact]
    public void 下書きのつながりはDBの行と行き来して同じになる()
    {
        var draft = new DraftConnection("A", "B", 750, 90, true);

        var row = MapRows.ToRow(5, 3, draft);

        Assert.Equal((5, 3), (row.Version, row.Order));
        Assert.Equal(draft, MapRows.ToDraft(row));
    }
}
