using FlowHub.Map.Contracts;

namespace FlowHub.Map.Tests;

public class InMemoryMapTests
{
    private static readonly PanelId A = new("A");
    private static readonly PanelId T = new("T");
    private static readonly DateTimeOffset Now = new(2026, 11, 17, 9, 0, 0, TimeSpan.Zero);

    private static MapSnapshot Map() =>
        MapSnapshot.Create(
            [new Panel(A, PanelType.Normal, false), new Panel(T, PanelType.Transfer, true)],
            [new Connection(A, T, 800, new Heading(0), OneWay: false)]).Snapshot!;

    [Fact]
    public async Task 公開したマップが今の版になる()
    {
        var store = InMemoryMap.Create();
        var map = Map();

        await store.PublishAsync(map, TestContext.Current.CancellationToken);

        Assert.Same(map, Assert.IsType<PublishedMap>(store.Current).Snapshot);
    }

    [Fact]
    public void マップを公開する前は今の版がない()
    {
        Assert.IsType<NoPublishedMap>(InMemoryMap.Create().Current);
    }

    [Fact]
    public async Task 今の版の番号は公開するたびに1つ進む()
    {
        var store = InMemoryMap.Create();
        Assert.Equal(0, store.CurrentVersion);

        await store.PublishAsync(Map(), TestContext.Current.CancellationToken);
        await store.PublishAsync(Map(), TestContext.Current.CancellationToken);

        Assert.Equal(2, store.CurrentVersion);
    }

    [Fact]
    public async Task キャリアの高さは設定されるまでない()
    {
        var store = InMemoryMap.Create();
        await store.PublishAsync(Map(), TestContext.Current.CancellationToken);

        Assert.Equal(CarrierHeightState.None, store.CarrierHeightOf(T));
    }

    [Fact]
    public async Task キャリアの高さを設定できる()
    {
        var store = InMemoryMap.Create();
        await store.PublishAsync(Map(), TestContext.Current.CancellationToken);

        await store.SetCarrierHeightAsync(T, heightMm: 120, setAt: Now, TestContext.Current.CancellationToken);

        Assert.Equal(120, Assert.IsType<CarrierHeightSetting>(store.CarrierHeightOf(T)).HeightMm);
    }

    [Fact]
    public async Task キャリアの高さは新しく設定されたほうを使う()
    {
        var store = InMemoryMap.Create();
        await store.PublishAsync(Map(), TestContext.Current.CancellationToken);
        await store.SetCarrierHeightAsync(T, heightMm: 120, setAt: Now, TestContext.Current.CancellationToken);

        Assert.Equal(CarrierHeightSaveResult.Superseded, await store.SetCarrierHeightAsync(T, heightMm: 100, setAt: Now.AddMinutes(-1), TestContext.Current.CancellationToken)); // 古い設定（遅れて届いた測定など）
        Assert.Equal(120, Assert.IsType<CarrierHeightSetting>(store.CarrierHeightOf(T)).HeightMm);

        Assert.Equal(CarrierHeightSaveResult.Saved, await store.SetCarrierHeightAsync(T, heightMm: 118, setAt: Now.AddMinutes(1), TestContext.Current.CancellationToken));
        Assert.Equal(118, Assert.IsType<CarrierHeightSetting>(store.CarrierHeightOf(T)).HeightMm);
    }

    [Fact]
    public async Task 受け渡しパネルでないパネルにはキャリアの高さを設定できない()
    {
        var store = InMemoryMap.Create();
        await store.PublishAsync(Map(), TestContext.Current.CancellationToken);

        Assert.Equal(CarrierHeightSaveResult.NotTransferPanel, await store.SetCarrierHeightAsync(A, heightMm: 120, setAt: Now, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task キャリアの高さは正の値でなければならない()
    {
        var store = InMemoryMap.Create();
        await store.PublishAsync(Map(), TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => store.SetCarrierHeightAsync(T, heightMm: 0, setAt: Now, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task マップを公開する前はキャリアの高さを設定できない()
    {
        Assert.Equal(CarrierHeightSaveResult.NoMap, await InMemoryMap.Create().SetCarrierHeightAsync(T, 120, Now, TestContext.Current.CancellationToken));
    }
}
