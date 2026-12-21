using System.Text.Json;
using System.Text.Json.Nodes;
using FlowHub.Map.Contracts;
using Microsoft.EntityFrameworkCore;

namespace FlowHub.Map.Tests;

/// <summary>
/// マップの下書き（サーバーに1つだけ。保存するたびに番号を進め、古い番号からの保存は断る）のテスト。メモリ上の SQLite を使う（準備は <see cref="SqliteMapTests"/>）。
/// </summary>
public sealed class MapDraftStoreTests : SqliteMapTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 25, 9, 0, 0, TimeSpan.Zero);

    /// <summary>検証していない下書き（つながりの先のパネルがないなど、公開できない形でも保存できる）。</summary>
    private static MapDraft Draft(string panelId = "P1") => new(
        PanelSizeMm: 1000,
        Panels:
        [
            new DraftPanel(panelId, "Normal", HasChargingPin: false, CarrierLoweringHeading: DraftLoweringHeading.None, Column: 0, Row: 0, CrossOffsetEastMm: 0, CrossOffsetSouthMm: 0, Outline: DraftPanelOutline.None),
            new DraftPanel("D1", "Transfer", HasChargingPin: true, CarrierLoweringHeading: DraftLoweringHeading.Of(90), Column: 1, Row: 0, CrossOffsetEastMm: 5, CrossOffsetSouthMm: -3, Outline: new DraftOutline(-500, -1200, 2000, 1500)),
        ],
        Connections: [new DraftConnection(panelId, "NOWHERE", DistanceMm: 1000, Heading: 90, OneWay: false)]);

    [Fact]
    public async Task 下書きがなければ番号0で中身はない()
    {
        var store = await OpenAsync();

        var draft = await store.ReadDraftAsync(TestContext.Current.CancellationToken);

        Assert.Equal(0, draft.Revision);
        Assert.Equal(DraftContent.None, draft.Saved);
    }

    [Fact]
    public async Task 保存した下書きは番号が進み次に開いたときも同じ中身で読める()
    {
        var store = await OpenAsync();

        var result = await store.SaveDraftAsync(expectedRevision: 0, Draft(), T0, TestContext.Current.CancellationToken);

        Assert.Equal(new MapDraftSave(MapDraftSaveResult.Saved, 1), result);
        var reread = await (await OpenAsync()).ReadDraftAsync(TestContext.Current.CancellationToken);
        Assert.Equal(1, reread.Revision);
        var saved = Assert.IsType<SavedMapDraft>(reread.Saved);
        Assert.Equal(T0, saved.SavedAt);
        Assert.True(Draft().SameAs(saved.Draft));
    }

    [Fact]
    public async Task 下書きは形の版の印を付けて残す()
    {
        await (await OpenAsync()).SaveDraftAsync(0, Draft(), T0, TestContext.Current.CancellationToken);

        await using var context = NewContext();
        var content = JsonNode.Parse((await context.Drafts.SingleAsync(Token)).Content!)!;
        Assert.Equal(1, content["format"]!.GetValue<int>());
        Assert.Equal("Transfer", content["draft"]!["Panels"]![1]!["Type"]!.GetValue<string>());
    }

    [Fact]
    public async Task 版の印のない前の形の下書きは版1として読む()
    {
        await (await OpenAsync()).SaveDraftAsync(0, Draft(), T0, TestContext.Current.CancellationToken);
        await using (var context = NewContext())
        {
            var legacy = JsonSerializer.Serialize(Draft("OLD"));
            await context.Drafts.ExecuteUpdateAsync(update => update.SetProperty(d => d.Content, legacy), Token);
        }

        var saved = Assert.IsType<SavedMapDraft>((await (await OpenAsync()).ReadDraftAsync(TestContext.Current.CancellationToken)).Saved);
        Assert.True(Draft("OLD").SameAs(saved.Draft));
    }

    [Fact]
    public async Task 知らない版の下書きは推測で読まずに例外にする()
    {
        await (await OpenAsync()).SaveDraftAsync(0, Draft(), T0, TestContext.Current.CancellationToken);
        await using (var context = NewContext())
        {
            await context.Drafts.ExecuteUpdateAsync(update => update.SetProperty(d => d.Content, """{"format":2,"draft":{}}"""), Token);
        }

        var store = await OpenAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.ReadDraftAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task 読んだあとにほかの人が保存していたら上書きせずに断る()
    {
        var store = await OpenAsync();
        await store.SaveDraftAsync(0, Draft("P1"), T0, TestContext.Current.CancellationToken);
        await store.SaveDraftAsync(1, Draft("P2"), T0.AddMinutes(1), TestContext.Current.CancellationToken);

        var stale = await store.SaveDraftAsync(1, Draft("P3"), T0.AddMinutes(2), TestContext.Current.CancellationToken);

        Assert.Equal(new MapDraftSave(MapDraftSaveResult.Stale, 2), stale);
        Assert.Equal("P2", ((SavedMapDraft)(await store.ReadDraftAsync(TestContext.Current.CancellationToken)).Saved).Draft.Panels[0].Id);
    }

    [Fact]
    public async Task 下書きを消すと中身はなくなるが番号は進み消す前の番号からの保存は断る()
    {
        var store = await OpenAsync();
        await store.SaveDraftAsync(0, Draft(), T0, TestContext.Current.CancellationToken);

        await store.DeleteDraftAsync(TestContext.Current.CancellationToken);

        var after = await (await OpenAsync()).ReadDraftAsync(TestContext.Current.CancellationToken);
        Assert.Equal(2, after.Revision);
        Assert.Equal(DraftContent.None, after.Saved);
        Assert.Equal(MapDraftSaveResult.Stale, (await store.SaveDraftAsync(1, Draft(), T0, TestContext.Current.CancellationToken)).Result);
        Assert.Equal(MapDraftSaveResult.Saved, (await store.SaveDraftAsync(2, Draft(), T0, TestContext.Current.CancellationToken)).Result);
    }

    [Fact]
    public void 公開中の版から下書きを作る()
    {
        var panels = new[]
        {
            new Panel(new PanelId("A"), PanelType.Normal, HasChargingPin: false),
            new Panel(new PanelId("T"), PanelType.Transfer, HasChargingPin: true),
        };
        var connections = new[] { new Connection(new PanelId("A"), new PanelId("T"), 1000, new Heading(90), OneWay: false) };
        var drawing = new MapDrawing(1000, new Dictionary<PanelId, PanelPlacement>
        {
            [new PanelId("A")] = new(new GridPosition(0, 0), new CrossOffset(0, 0), PanelOutline.None),
            [new PanelId("T")] = new(new GridPosition(1, 0), new CrossOffset(10, -20), new Outline(-500, -1200, 2000, 1500)),
        });
        var snapshot = MapSnapshot.Create(panels, connections, drawing: drawing).Snapshot!;

        var draft = MapDraft.FromSnapshot(snapshot);

        var expected = new MapDraft(
            1000,
            [
                new DraftPanel("A", "Normal", false, DraftLoweringHeading.None, 0, 0, 0, 0, DraftPanelOutline.None),
                new DraftPanel("T", "Transfer", true, DraftLoweringHeading.None, 1, 0, 10, -20, new DraftOutline(-500, -1200, 2000, 1500)),
            ],
            [new DraftConnection("A", "T", 1000, 90, false)]);
        Assert.True(expected.SameAs(draft));
    }
}
