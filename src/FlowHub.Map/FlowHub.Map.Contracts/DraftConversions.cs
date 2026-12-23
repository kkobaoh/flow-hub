namespace FlowHub.Map.Contracts;

/// <summary>
/// パネルとつながりの、値の型と下書きの形（届いたままの文字と数）との変換。変え方は、ここにだけ置く。
/// 下書きから公開するとき（<see cref="MapDraft.ToSnapshot"/>）、公開中の版から下書きを作るとき（<see cref="MapDraft.FromSnapshot"/>）、
/// DB に残した版を読み書きするとき（DB の行とは、下書きの形で行き来する）に使う。
/// </summary>
internal static class DraftConversions
{
    public static DraftPanel ToDraft(Panel panel, PanelPlacement placement) => new(
        panel.Id.Value,
        panel.Type.ToString(),
        panel.HasChargingPin,
        panel.CarrierLoweringHeading is LoweringHeadingAt lowering ? DraftLoweringHeading.Of(lowering.Heading.Degrees) : DraftLoweringHeading.None,
        placement.Position.Column,
        placement.Position.Row,
        placement.CrossOffset.EastMm,
        placement.CrossOffset.SouthMm,
        placement.Outline is Outline o ? new DraftOutline(o.XMm, o.YMm, o.WidthMm, o.HeightMm) : DraftPanelOutline.None);

    /// <summary>下書きのパネルを、パネルにする。値の型にできない値（空の ID、知らない種類、範囲の外の角度）は例外。</summary>
    public static Panel ToPanel(DraftPanel draft) => new(new PanelId(draft.Id), Enum.Parse<PanelType>(draft.Type), draft.HasChargingPin)
    {
        CarrierLoweringHeading = draft.CarrierLoweringHeading is DraftLoweringHeadingOf { Degrees: var degrees } ? LoweringHeading.At(new Heading(degrees)) : LoweringHeading.None,
    };

    /// <summary>下書きのパネルの、描き方。外形の幅か奥行きが 0 以下なら例外。</summary>
    public static PanelPlacement ToPlacement(DraftPanel draft) => new(
        new GridPosition(draft.Column, draft.Row),
        new CrossOffset(draft.CrossOffsetEastMm, draft.CrossOffsetSouthMm),
        draft.Outline is DraftOutline o ? new Outline(o.XMm, o.YMm, o.WidthMm, o.HeightMm) : PanelOutline.None);

    public static DraftConnection ToDraft(Connection connection) =>
        new(connection.From.Value, connection.To.Value, connection.DistanceMm, connection.Heading.Degrees, connection.OneWay);

    /// <summary>下書きのつながりを、つながりにする。値の型にできない値（空の ID、範囲の外の向き）は例外。</summary>
    public static Connection ToConnection(DraftConnection draft) =>
        new(new PanelId(draft.From), new PanelId(draft.To), draft.DistanceMm, new Heading(draft.Heading), draft.OneWay);
}
