using FlowHub.Map.Application;
using FlowHub.Map.Contracts;
using FlowHub.Map.Domain;
using FlowHub.Map.Infrastructure;

namespace FlowHub.Map.Tests;

/// <summary>
/// 残せなかったら、手元は変えないことのテスト（残す先が例外を投げる偽物で確かめる）。
/// </summary>
public class MapSaveFailureTests
{
    private static readonly PanelId A = new("A");
    private static readonly PanelId T = new("T");
    private static readonly DateTimeOffset T0 = new(2026, 12, 10, 9, 0, 0, TimeSpan.Zero);

    /// <summary>メモリーの残す先に、決めた操作だけ失敗させる印を付けたもの。</summary>
    private sealed class FailingRepository : IMapRepository
    {
        private readonly InMemoryMapRepository _inner = new();

        public bool FailSaveVersion { get; set; }

        public bool FailSaveCarrierHeight { get; set; }

        public bool FailWriteDraft { get; set; }

        public Task<StoredMap> LoadAsync(CancellationToken cancellationToken) => _inner.LoadAsync(cancellationToken);

        public void SaveVersion(int version, MapSnapshot snapshot)
        {
            ThrowIf(FailSaveVersion);
            _inner.SaveVersion(version, snapshot);
        }

        public void SaveCarrierHeight(PanelId panel, CarrierHeightChange change)
        {
            ThrowIf(FailSaveCarrierHeight);
            _inner.SaveCarrierHeight(panel, change);
        }

        public MapDraftState ReadDraft() => _inner.ReadDraft();

        public void WriteDraft(MapDraftState state)
        {
            ThrowIf(FailWriteDraft);
            _inner.WriteDraft(state);
        }

        public Task<IReadOnlyList<int>> GetPublishedVersionsAsync(CancellationToken cancellationToken) =>
            _inner.GetPublishedVersionsAsync(cancellationToken);

        private static void ThrowIf(bool fail)
        {
            if (fail)
            {
                throw new InvalidOperationException("残せない");
            }
        }
    }

    /// <summary>A →(0度) T（受け渡しパネル）。</summary>
    private static MapSnapshot WithTransfer() =>
        MapSnapshot.Create(
            [new Panel(A, PanelType.Normal, false), new Panel(T, PanelType.Transfer, true)],
            [new Connection(A, T, 800, new Heading(0), OneWay: false)]).Snapshot!;

    /// <summary>A だけ。</summary>
    private static MapSnapshot Single() => MapSnapshot.Create([new Panel(A, PanelType.Normal, false)], []).Snapshot!;

    private static MapDraft Draft() => new(PanelSizeMm: 1000, Panels: [], Connections: []);

    [Fact]
    public async Task 版を残せなかったら今の版も番号も変えず次に公開できたときに同じ番号を使う()
    {
        var repository = new FailingRepository();
        var service = new MapService(repository);
        var first = WithTransfer();
        await service.PublishAsync(first, TestContext.Current.CancellationToken);

        repository.FailSaveVersion = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.PublishAsync(Single(), TestContext.Current.CancellationToken));

        Assert.Same(first, Assert.IsType<PublishedMap>(service.Current).Snapshot);
        Assert.Equal(1, service.CurrentVersion);

        repository.FailSaveVersion = false;
        await service.PublishAsync(Single(), TestContext.Current.CancellationToken);
        Assert.Equal(2, service.CurrentVersion);
        Assert.Equal([1, 2], await repository.GetPublishedVersionsAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task はじめての版を残せなかったら今の版はないまま()
    {
        var repository = new FailingRepository { FailSaveVersion = true };
        var service = new MapService(repository);

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.PublishAsync(WithTransfer(), TestContext.Current.CancellationToken));

        Assert.IsType<NoPublishedMap>(service.Current);
        Assert.Equal(0, service.CurrentVersion);
    }

    [Fact]
    public async Task 受け渡しパネルでなくなるパネルの高さを消せなければ公開せず版も番号も変えない()
    {
        var repository = new FailingRepository();
        var service = new MapService(repository);
        var first = WithTransfer();
        await service.PublishAsync(first, TestContext.Current.CancellationToken);
        await service.SetCarrierHeightAsync(T, 120, T0, TestContext.Current.CancellationToken);

        repository.FailSaveCarrierHeight = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.PublishAsync(Single(), TestContext.Current.CancellationToken)); // T は受け渡しパネルでなくなる

        Assert.Same(first, Assert.IsType<PublishedMap>(service.Current).Snapshot);
        Assert.Equal(1, service.CurrentVersion);
        Assert.Equal([1], await repository.GetPublishedVersionsAsync(TestContext.Current.CancellationToken));
        Assert.Equal(new CarrierHeightSetting(120, CarrierHeightSource.Measured, T0), service.CarrierHeightOf(T));

        repository.FailSaveCarrierHeight = false;
        await service.PublishAsync(Single(), TestContext.Current.CancellationToken);
        Assert.Equal(2, service.CurrentVersion);
        Assert.Equal(CarrierHeightState.None, service.CarrierHeightOf(T));
    }

    [Fact]
    public async Task AGVが測った高さを残せなかったら手元の高さは前のまま()
    {
        var repository = new FailingRepository();
        var service = new MapService(repository);
        await service.PublishAsync(WithTransfer(), TestContext.Current.CancellationToken);
        await service.SetCarrierHeightAsync(T, 120, T0, TestContext.Current.CancellationToken);

        repository.FailSaveCarrierHeight = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.SetCarrierHeightAsync(T, 135, T0.AddMinutes(1), TestContext.Current.CancellationToken));

        Assert.Equal(new CarrierHeightSetting(120, CarrierHeightSource.Measured, T0), service.CarrierHeightOf(T));
    }

    [Fact]
    public async Task はじめての高さを残せなかったら手元は設定なしのまま()
    {
        var repository = new FailingRepository();
        var service = new MapService(repository);
        await service.PublishAsync(WithTransfer(), TestContext.Current.CancellationToken);

        repository.FailSaveCarrierHeight = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.SetCarrierHeightAsync(T, 120, T0, TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.SetManualCarrierHeightAsync(T, 150, T0, TestContext.Current.CancellationToken));

        Assert.Equal(CarrierHeightState.None, service.CarrierHeightOf(T));
    }

    [Fact]
    public async Task 手入力の高さと空にする操作を残せなかったら手元の高さは前のまま()
    {
        var repository = new FailingRepository();
        var service = new MapService(repository);
        await service.PublishAsync(WithTransfer(), TestContext.Current.CancellationToken);
        await service.SetManualCarrierHeightAsync(T, 150, T0, TestContext.Current.CancellationToken);

        repository.FailSaveCarrierHeight = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.SetManualCarrierHeightAsync(T, 160, T0.AddMinutes(1), TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ClearManualCarrierHeightAsync(T, T0.AddMinutes(2), TestContext.Current.CancellationToken));

        Assert.Equal(new CarrierHeightSetting(150, CarrierHeightSource.Manual, T0), service.CarrierHeightOf(T));
    }

    [Fact]
    public async Task 下書きを残せなかったら番号は進まず同じ番号からもう一度保存できる()
    {
        var repository = new FailingRepository();
        var service = new MapService(repository);
        Assert.Equal(new MapDraftSave(MapDraftSaveResult.Saved, 1), await service.SaveDraftAsync(0, Draft(), T0, TestContext.Current.CancellationToken));

        repository.FailWriteDraft = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.SaveDraftAsync(1, Draft(), T0.AddMinutes(1), TestContext.Current.CancellationToken));

        var after = await service.ReadDraftAsync(TestContext.Current.CancellationToken);
        Assert.Equal(1, after.Revision);
        Assert.Equal(T0, Assert.IsType<SavedMapDraft>(after.Saved).SavedAt);

        repository.FailWriteDraft = false;
        Assert.Equal(new MapDraftSave(MapDraftSaveResult.Saved, 2), await service.SaveDraftAsync(1, Draft(), T0.AddMinutes(2), TestContext.Current.CancellationToken));
    }
}
