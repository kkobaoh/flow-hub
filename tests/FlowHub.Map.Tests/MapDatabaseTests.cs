using FlowHub.Map.Infrastructure;
using Microsoft.EntityFrameworkCore;
using FlowHub.Map.Contracts;

namespace FlowHub.Map.Tests;

/// <summary>
/// マップを DB に保存する置き場のテスト。メモリ上の SQLite を使う（準備は <see cref="SqliteMapTests"/>）。
/// </summary>
public sealed class MapDatabaseTests : SqliteMapTests
{
    private static readonly PanelId A = new("A");
    private static readonly PanelId B = new("B");
    private static readonly PanelId T = new("T");
    private static readonly DateTimeOffset T0 = new(2026, 11, 18, 9, 0, 0, TimeSpan.Zero);

    /// <summary>受け渡しパネルの下にあるものの外形（見本）。</summary>
    private static readonly Outline UnderT = new(1500, -800, 2000, 1600);

    /// <summary>
    /// 描く情報つきのマップを作る（DB に残す版は、描く情報を必ず持つため）。パネルは並べた順に東へ1枚ずつ置き、受け渡しパネルには外形を置く。
    /// </summary>
    private static MapSnapshotResult Drawn(IEnumerable<Panel> panels, IEnumerable<Connection> connections)
    {
        var list = panels.ToList();
        var placements = list.Select((p, i) => KeyValuePair.Create(p.Id, new PanelPlacement(new GridPosition(i, 0), CrossOffset.None, p.Type == PanelType.Transfer ? UnderT : PanelOutline.None)));
        return MapSnapshot.Create(list, connections, drawing: new MapDrawing(1000, new Dictionary<PanelId, PanelPlacement>(placements)));
    }

    /// <summary>A →(0度) B →(90度) T（受け渡しパネル、充電ピンあり）。</summary>
    private static MapSnapshot ThreePanels() =>
        Drawn(
            [
                new Panel(A, PanelType.Normal, false),
                new Panel(B, PanelType.Normal, false),
                new Panel(T, PanelType.Transfer, true),
            ],
            [
                new Connection(A, B, 800, new Heading(0), OneWay: false),
                new Connection(B, T, 750, new Heading(90), OneWay: false),
            ]).Snapshot!;

    /// <summary>A →(0度、900mm) B。</summary>
    private static MapSnapshot TwoPanels() =>
        Drawn(
            [new Panel(A, PanelType.Normal, false), new Panel(B, PanelType.Normal, false)],
            [new Connection(A, B, 900, new Heading(0), OneWay: false)]).Snapshot!;

    // ---- マップの版 ----

    [Fact]
    public async Task 公開済みの版が今の検証の決まりに合わなくても読み込み合わないところを覚え公開し直すと消える()
    {
        await (await OpenAsync()).PublishAsync(ThreePanels(), TestContext.Current.CancellationToken);
        Assert.Empty((await OpenAsync()).CurrentProblems);

        // あとから検証の決まりが足されたのと同じ形を作る：通路のパネル B（つながり2本）を、行き止まりでなければならない待機パネルにする
        await using (var context = NewContext())
        {
            await context.Panels.Where(p => p.PanelId == "B").ExecuteUpdateAsync(update => update.SetProperty(p => p.Type, nameof(PanelType.Standby)), Token);
        }

        var store = await OpenAsync(); // 起動はできる
        var published = Assert.IsType<PublishedMap>(store.Current);
        Assert.Equal(PanelType.Standby, published.Snapshot.Panels.Single(p => p.Id == B).Type);
        Assert.NotEmpty(store.CurrentProblems);

        await store.PublishAsync(ThreePanels(), TestContext.Current.CancellationToken); // 直して公開し直した
        Assert.Empty(store.CurrentProblems);
        Assert.Empty((await OpenAsync()).CurrentProblems);
    }

    [Fact]
    public async Task まだ公開していなければ今の版はない()
    {
        var store = await OpenAsync();

        Assert.IsType<NoPublishedMap>(store.Current);
    }

    [Fact]
    public async Task 公開したマップは次に開いたときも同じ内容で読める()
    {
        var store = await OpenAsync();
        await store.PublishAsync(ThreePanels(), TestContext.Current.CancellationToken);

        var reopened = await OpenAsync();

        var map = ((PublishedMap)reopened.Current).Snapshot;
        Assert.Equal(ThreePanels().Panels, map.Panels);
        Assert.Equal(ThreePanels().Connections, map.Connections);
    }

    [Fact]
    public async Task 描く情報も次に開いたときに読める()
    {
        var store = await OpenAsync();
        await store.PublishAsync(ThreePanels(), TestContext.Current.CancellationToken);

        var reopened = await OpenAsync();

        var drawing = ((Drawn)((PublishedMap)reopened.Current).Snapshot.Drawing).Drawing;
        Assert.Equal(1000, drawing.PanelSizeMm);
        Assert.Equal(new PanelPlacement(new GridPosition(2, 0), CrossOffset.None, UnderT), drawing.Placements[T]);
        Assert.Equal(new PanelPlacement(new GridPosition(0, 0), CrossOffset.None, PanelOutline.None), drawing.Placements[A]);
    }

    [Fact]
    public async Task 描く情報のないマップはDBに残せない()
    {
        var store = await OpenAsync();
        var undrawn = MapSnapshot.Create([new Panel(A, PanelType.Normal, false)], []).Snapshot!;

        await Assert.ThrowsAsync<ArgumentException>(() => store.PublishAsync(undrawn, TestContext.Current.CancellationToken));
        Assert.IsType<NoPublishedMap>(store.Current);
    }

    [Fact]
    public async Task 今の版の番号は公開するたびに進み開き直しても続く()
    {
        var store = await OpenAsync();
        Assert.Equal(0, store.CurrentVersion);
        await store.PublishAsync(ThreePanels(), TestContext.Current.CancellationToken);
        await store.PublishAsync(TwoPanels(), TestContext.Current.CancellationToken);

        var reopened = await OpenAsync();

        Assert.Equal(2, reopened.CurrentVersion);
    }

    [Fact]
    public async Task 特殊消耗品受け渡しパネルとキャリアを下ろす角度も次に開いたときに読める()
    {
        var store = await OpenAsync();
        var special = new Panel(new PanelId("X"), PanelType.SpecialTransfer, false) { CarrierLoweringHeading = LoweringHeading.At(new Heading(215)) };
        await store.PublishAsync(Drawn(
            [new Panel(A, PanelType.Normal, false), special],
            [new Connection(A, special.Id, 800, new Heading(0), OneWay: false)]).Snapshot!, TestContext.Current.CancellationToken);

        var reopened = await OpenAsync();

        Assert.Equal(special, ((PublishedMap)reopened.Current).Snapshot.Panels[1]);
    }

    [Fact]
    public async Task 公開した版はすべて番号を付けて残し次に開いたときは一番新しい版を使う()
    {
        var store = await OpenAsync();
        await store.PublishAsync(ThreePanels(), TestContext.Current.CancellationToken);
        await store.PublishAsync(TwoPanels(), TestContext.Current.CancellationToken);

        var reopened = await OpenAsync();

        Assert.Equal([1, 2], await reopened.GetPublishedVersionsAsync(Token));
        Assert.Equal(TwoPanels().Connections, ((PublishedMap)reopened.Current).Snapshot.Connections);
    }

    // ---- キャリアの高さ ----

    [Fact]
    public async Task キャリアの高さは次に開いたときも読める()
    {
        var store = await OpenAsync();
        await store.PublishAsync(ThreePanels(), TestContext.Current.CancellationToken);
        await store.SetCarrierHeightAsync(T, 120, T0, TestContext.Current.CancellationToken);

        var reopened = await OpenAsync();

        Assert.Equal(120, Assert.IsType<CarrierHeightSetting>(reopened.CarrierHeightOf(T)).HeightMm);
    }

    [Fact]
    public async Task AGVが測った高さと手入力した高さは出どころと日時も次に開いたときに読める()
    {
        var store = await OpenAsync();
        await store.PublishAsync(ThreePanels(), TestContext.Current.CancellationToken);
        await store.SetCarrierHeightAsync(T, 120, T0, TestContext.Current.CancellationToken);
        Assert.Equal(new CarrierHeightSetting(120, CarrierHeightSource.Measured, T0), store.CarrierHeightOf(T));

        var saved = await store.SetManualCarrierHeightAsync(T, 150, T0.AddMinutes(1), TestContext.Current.CancellationToken);

        Assert.Equal(CarrierHeightSaveResult.Saved, saved);
        var reopened = await OpenAsync();
        Assert.Equal(new CarrierHeightSetting(150, CarrierHeightSource.Manual, T0.AddMinutes(1)), reopened.CarrierHeightOf(T));
        Assert.Equal(150, Assert.IsType<CarrierHeightSetting>(reopened.CarrierHeightOf(T)).HeightMm);
    }

    [Fact]
    public async Task 手入力で空にすると設定なしになりAGVが測る()
    {
        var store = await OpenAsync();
        await store.PublishAsync(ThreePanels(), TestContext.Current.CancellationToken);
        await store.SetManualCarrierHeightAsync(T, 150, T0, TestContext.Current.CancellationToken);

        Assert.Equal(CarrierHeightSaveResult.Saved, await store.ClearManualCarrierHeightAsync(T, T0.AddMinutes(1), TestContext.Current.CancellationToken));

        var reopened = await OpenAsync();
        Assert.Equal(CarrierHeightState.None, reopened.CarrierHeightOf(T));
        await reopened.SetCarrierHeightAsync(T, 130, T0.AddMinutes(2), TestContext.Current.CancellationToken);
        Assert.Equal(130, Assert.IsType<CarrierHeightSetting>(reopened.CarrierHeightOf(T)).HeightMm);
    }

    [Fact]
    public async Task 手入力で空にした時刻より古いAGVの測定は捨てる()
    {
        var store = await OpenAsync();
        await store.PublishAsync(ThreePanels(), TestContext.Current.CancellationToken);
        await store.SetManualCarrierHeightAsync(T, 150, T0, TestContext.Current.CancellationToken);
        await store.ClearManualCarrierHeightAsync(T, T0.AddMinutes(2), TestContext.Current.CancellationToken);

        await store.SetCarrierHeightAsync(T, 130, T0.AddMinutes(1), TestContext.Current.CancellationToken); // 空にする前に測って、遅れて届いた

        Assert.Equal(CarrierHeightState.None, store.CarrierHeightOf(T));
        await store.SetCarrierHeightAsync(T, 131, T0.AddMinutes(2), TestContext.Current.CancellationToken); // 空にしたのと同じ時刻なら、新しく届いたほうを使う（ほかの高さの比べ方と同じ）
        Assert.Equal(131, Assert.IsType<CarrierHeightSetting>(store.CarrierHeightOf(T)).HeightMm);
    }

    [Fact]
    public async Task 空にした時刻は次に開いたときも覚えていて古い測定を捨てる()
    {
        var store = await OpenAsync();
        await store.PublishAsync(ThreePanels(), TestContext.Current.CancellationToken);
        await store.ClearManualCarrierHeightAsync(T, T0.AddMinutes(2), TestContext.Current.CancellationToken);

        var reopened = await OpenAsync();
        await reopened.SetCarrierHeightAsync(T, 130, T0.AddMinutes(1), TestContext.Current.CancellationToken);

        Assert.Equal(CarrierHeightState.None, reopened.CarrierHeightOf(T));
        await reopened.SetCarrierHeightAsync(T, 132, T0.AddMinutes(3), TestContext.Current.CancellationToken);
        Assert.Equal(132, Assert.IsType<CarrierHeightSetting>(reopened.CarrierHeightOf(T)).HeightMm);
    }

    [Fact]
    public async Task 受け渡しパネルでなくなったら空にした時刻も忘れる()
    {
        var store = await OpenAsync();
        await store.PublishAsync(ThreePanels(), TestContext.Current.CancellationToken);
        await store.ClearManualCarrierHeightAsync(T, T0.AddMinutes(2), TestContext.Current.CancellationToken);
        await store.PublishAsync(TwoPanels(), TestContext.Current.CancellationToken); // T がなくなった版
        await store.PublishAsync(ThreePanels(), TestContext.Current.CancellationToken); // 同じ ID の受け渡しパネルを置き直した

        await store.SetCarrierHeightAsync(T, 130, T0.AddMinutes(1), TestContext.Current.CancellationToken);

        Assert.Equal(130, Assert.IsType<CarrierHeightSetting>(store.CarrierHeightOf(T)).HeightMm);
        var reopened = await OpenAsync();
        Assert.Equal(130, Assert.IsType<CarrierHeightSetting>(reopened.CarrierHeightOf(T)).HeightMm);
    }

    [Fact]
    public async Task 受け渡しパネルでないパネルとマップを公開する前は手入力の高さを断る()
    {
        var store = await OpenAsync();

        Assert.Equal(CarrierHeightSaveResult.NoMap, await store.SetManualCarrierHeightAsync(T, 150, T0, TestContext.Current.CancellationToken));
        await store.PublishAsync(ThreePanels(), TestContext.Current.CancellationToken);
        Assert.Equal(CarrierHeightSaveResult.NotTransferPanel, await store.SetManualCarrierHeightAsync(A, 150, T0, TestContext.Current.CancellationToken));
        Assert.Equal(CarrierHeightState.None, store.CarrierHeightOf(A));
    }

    [Fact]
    public async Task キャリアの高さは新しく設定されたほうを残す()
    {
        var store = await OpenAsync();
        await store.PublishAsync(ThreePanels(), TestContext.Current.CancellationToken);
        await store.SetCarrierHeightAsync(T, 120, T0.AddMinutes(1), TestContext.Current.CancellationToken);
        await store.SetCarrierHeightAsync(T, 100, T0, TestContext.Current.CancellationToken); // 古い設定

        var reopened = await OpenAsync();

        Assert.Equal(120, Assert.IsType<CarrierHeightSetting>(reopened.CarrierHeightOf(T)).HeightMm);
    }

    [Fact]
    public async Task キャリアの高さを書き換えたら新しい値が残る()
    {
        var store = await OpenAsync();
        await store.PublishAsync(ThreePanels(), TestContext.Current.CancellationToken);
        await store.SetCarrierHeightAsync(T, 120, T0, TestContext.Current.CancellationToken);
        await store.SetCarrierHeightAsync(T, 135, T0.AddMinutes(1), TestContext.Current.CancellationToken);

        var reopened = await OpenAsync();

        Assert.Equal(135, Assert.IsType<CarrierHeightSetting>(reopened.CarrierHeightOf(T)).HeightMm);
    }

    [Fact]
    public async Task 受け渡しパネルでなければキャリアの高さを設定できず保存もしない()
    {
        var store = await OpenAsync();
        await store.PublishAsync(ThreePanels(), TestContext.Current.CancellationToken);

        Assert.Equal(CarrierHeightSaveResult.NotTransferPanel, await store.SetCarrierHeightAsync(A, 120, T0, TestContext.Current.CancellationToken));

        var reopened = await OpenAsync();
        Assert.Equal(CarrierHeightState.None, reopened.CarrierHeightOf(A));
    }

    [Fact]
    public async Task 特殊消耗品受け渡しパネルにもキャリアの高さを入れられAGVが測った高さも残す()
    {
        var store = await OpenAsync();
        var x = new PanelId("X");
        await store.PublishAsync(Drawn(
            [new Panel(A, PanelType.Normal, false), new Panel(x, PanelType.SpecialTransfer, false) { CarrierLoweringHeading = LoweringHeading.At(new Heading(215)) }],
            [new Connection(A, x, 800, new Heading(0), OneWay: false)]).Snapshot!, TestContext.Current.CancellationToken);

        var manual = await store.SetManualCarrierHeightAsync(x, 150, T0, TestContext.Current.CancellationToken);
        await store.SetCarrierHeightAsync(x, 140, T0.AddMinutes(1), TestContext.Current.CancellationToken);

        var reopened = await OpenAsync();
        Assert.Equal(CarrierHeightSaveResult.Saved, manual);
        Assert.Equal(new CarrierHeightSetting(140, CarrierHeightSource.Measured, T0.AddMinutes(1)), reopened.CarrierHeightOf(x));
    }

    [Fact]
    public async Task 公開した版で受け渡しパネルでなくなったパネルの高さは消し同じIDで置き直しても前の高さを使わない()
    {
        var store = await OpenAsync();
        await store.PublishAsync(ThreePanels(), TestContext.Current.CancellationToken);
        await store.SetCarrierHeightAsync(T, 120, T0, TestContext.Current.CancellationToken);

        await store.PublishAsync(TwoPanels(), TestContext.Current.CancellationToken); // T がなくなった
        var afterRemoval = store.CarrierHeightOf(T);
        await store.PublishAsync(ThreePanels(), TestContext.Current.CancellationToken); // 同じ ID で置き直した

        var reopened = await OpenAsync();
        Assert.Equal(CarrierHeightState.None, afterRemoval);
        Assert.Equal(CarrierHeightState.None, store.CarrierHeightOf(T));
        Assert.Equal(CarrierHeightState.None, reopened.CarrierHeightOf(T));
    }

    [Fact]
    public async Task 開いたときに今の版の受け渡しパネルでないパネルの高さが残っていたら消す()
    {
        // 版を残してから高さを消すまでのあいだに落ちたときの形
        var store = await OpenAsync();
        await store.PublishAsync(ThreePanels(), TestContext.Current.CancellationToken);
        await store.SetCarrierHeightAsync(T, 120, T0, TestContext.Current.CancellationToken);
        await using (var context = NewContext())
        {
            context.CarrierHeights.Add(new CarrierHeightRow { PanelId = A.Value, HeightMm = 90, Source = nameof(CarrierHeightSource.Manual), SetAt = T0 });
            await context.SaveChangesAsync(Token);
        }

        var reopened = await OpenAsync();
        var again = await OpenAsync();

        Assert.Equal(CarrierHeightState.None, reopened.CarrierHeightOf(A));
        Assert.Equal(120, Assert.IsType<CarrierHeightSetting>(reopened.CarrierHeightOf(T)).HeightMm);
        Assert.Equal(CarrierHeightState.None, again.CarrierHeightOf(A));
        await using var rows = NewContext();
        Assert.Equal(0, await rows.CarrierHeights.CountAsync(h => h.PanelId == A.Value, Token));
    }
}
