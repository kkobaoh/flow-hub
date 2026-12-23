using FlowHub.Map.Contracts;

namespace FlowHub.Map.Infrastructure;

/// <summary>
/// 版のパネルとつながりの、下書きの形と DB の行との写し。写し方は、ここにだけ置く。
/// 値の型との行き来は、<see cref="DraftConversions"/> を通す（値の型 ⇔ 下書きの形 ⇔ DB の行）。
/// </summary>
internal static class MapRows
{
    public static PanelRow ToRow(int version, int order, DraftPanel panel)
    {
        var outline = panel.Outline as DraftOutline;
        return new PanelRow
        {
            Version = version,
            Order = order,
            PanelId = panel.Id,
            Type = panel.Type,
            HasChargingPin = panel.HasChargingPin,
            CarrierLoweringHeading = panel.CarrierLoweringHeading is DraftLoweringHeadingOf { Degrees: var degrees } ? degrees : null,
            Column = panel.Column,
            Row = panel.Row,
            CrossOffsetEastMm = panel.CrossOffsetEastMm,
            CrossOffsetSouthMm = panel.CrossOffsetSouthMm,
            OutlineXMm = outline?.XMm,
            OutlineYMm = outline?.YMm,
            OutlineWidthMm = outline?.WidthMm,
            OutlineHeightMm = outline?.HeightMm,
        };
    }

    /// <summary>行の下書きの形。外形は、4つの項目がそろっているときだけある。</summary>
    public static DraftPanel ToDraft(PanelRow row) => new(
        row.PanelId,
        row.Type,
        row.HasChargingPin,
        row.CarrierLoweringHeading is { } degrees ? DraftLoweringHeading.Of(degrees) : DraftLoweringHeading.None,
        row.Column,
        row.Row,
        row.CrossOffsetEastMm,
        row.CrossOffsetSouthMm,
        row is { OutlineXMm: { } x, OutlineYMm: { } y, OutlineWidthMm: { } width, OutlineHeightMm: { } height } ? new DraftOutline(x, y, width, height) : DraftPanelOutline.None);

    public static ConnectionRow ToRow(int version, int order, DraftConnection connection) => new()
    {
        Version = version,
        Order = order,
        FromPanelId = connection.From,
        ToPanelId = connection.To,
        DistanceMm = connection.DistanceMm,
        HeadingDegrees = connection.Heading,
        OneWay = connection.OneWay,
    };

    public static DraftConnection ToDraft(ConnectionRow row) => new(row.FromPanelId, row.ToPanelId, row.DistanceMm, row.HeadingDegrees, row.OneWay);
}
