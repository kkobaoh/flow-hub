using FlowHub.Map.Application;
using FlowHub.Map.Contracts;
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

    /// <summary>残してある、一番新しい版の番号。</summary>
    private static async Task<int> KeptVersionAsync(FailingRepository repository) =>
        Assert.IsType<PublishedVersion>((await repository.LoadAsync(TestContext.Current.CancellationToken)).Latest).Version;

    private static MapDraft Draft() => new(PanelSizeMm: 1000, Panels: [], Connections: []);

    [Fact]
    public async Task 版を残せなかったら今の版も番号も変えず次に公開できたときに同じ番号を使う()
    {
        var repository = new FailingRepository();
        var service = new MapService(repository);
        var first = WithTransfer();
        service.Publish(first);

        repository.FailSaveVersion = true;
        Assert.Throws<InvalidOperationException>(() => service.Publish(Single()));

        Assert.Same(first, Assert.IsType<PublishedMap>(service.Current).Snapshot);
        Assert.Equal(1, service.CurrentVersion);

        repository.FailSaveVersion = false;
        service.Publish(Single());
        Assert.Equal(2, service.CurrentVersion);
        Assert.Equal(2, await KeptVersionAsync(repository));
    }

    [Fact]
    public void はじめての版を残せなかったら今の版はないまま()
    {
        var repository = new FailingRepository { FailSaveVersion = true };
        var service = new MapService(repository);

        Assert.Throws<InvalidOperationException>(() => service.Publish(WithTransfer()));

        Assert.IsType<NoPublishedMap>(service.Current);
        Assert.Equal(0, service.CurrentVersion);
    }

    [Fact]
    public async Task 受け渡しパネルでなくなるパネルの高さを消せなければ公開せず版も番号も変えない()
    {
        var repository = new FailingRepository();
        var service = new MapService(repository);
        var first = WithTransfer();
        service.Publish(first);
        service.SetMeasuredCarrierHeight(T, 120, T0);

        repository.FailSaveCarrierHeight = true;
        Assert.Throws<InvalidOperationException>(() => service.Publish(Single())); // T は受け渡しパネルでなくなる

        Assert.Same(first, Assert.IsType<PublishedMap>(service.Current).Snapshot);
        Assert.Equal(1, service.CurrentVersion);
        Assert.Equal(1, await KeptVersionAsync(repository));
        Assert.Equal(new CarrierHeightSetting(120, CarrierHeightSource.Measured, T0), service.CarrierHeightOf(T));

        repository.FailSaveCarrierHeight = false;
        service.Publish(Single());
        Assert.Equal(2, service.CurrentVersion);
        Assert.Equal(CarrierHeightState.None, service.CarrierHeightOf(T));
    }

    [Fact]
    public void AGVが測った高さを残せなかったら手元の高さは前のまま()
    {
        var repository = new FailingRepository();
        var service = new MapService(repository);
        service.Publish(WithTransfer());
        service.SetMeasuredCarrierHeight(T, 120, T0);

        repository.FailSaveCarrierHeight = true;
        Assert.Throws<InvalidOperationException>(() => service.SetMeasuredCarrierHeight(T, 135, T0.AddMinutes(1)));

        Assert.Equal(new CarrierHeightSetting(120, CarrierHeightSource.Measured, T0), service.CarrierHeightOf(T));
    }

    [Fact]
    public void はじめての高さを残せなかったら手元は設定なしのまま()
    {
        var repository = new FailingRepository();
        var service = new MapService(repository);
        service.Publish(WithTransfer());

        repository.FailSaveCarrierHeight = true;
        Assert.Throws<InvalidOperationException>(() => service.SetMeasuredCarrierHeight(T, 120, T0));
        Assert.Throws<InvalidOperationException>(() => service.SetManualCarrierHeight(T, 150, T0));

        Assert.Equal(CarrierHeightState.None, service.CarrierHeightOf(T));
    }

    [Fact]
    public void 手入力の高さと空にする操作を残せなかったら手元の高さは前のまま()
    {
        var repository = new FailingRepository();
        var service = new MapService(repository);
        service.Publish(WithTransfer());
        service.SetManualCarrierHeight(T, 150, T0);

        repository.FailSaveCarrierHeight = true;
        Assert.Throws<InvalidOperationException>(() => service.SetManualCarrierHeight(T, 160, T0.AddMinutes(1)));
        Assert.Throws<InvalidOperationException>(() => service.ClearManualCarrierHeight(T, T0.AddMinutes(2)));

        Assert.Equal(new CarrierHeightSetting(150, CarrierHeightSource.Manual, T0), service.CarrierHeightOf(T));
    }

    [Fact]
    public void 下書きを残せなかったら番号は進まず同じ番号からもう一度保存できる()
    {
        var repository = new FailingRepository();
        var service = new MapService(repository);
        Assert.Equal(new MapDraftSaveOutcome(MapDraftSaveResult.Saved, 1), service.SaveDraft(0, Draft(), T0));

        repository.FailWriteDraft = true;
        Assert.Throws<InvalidOperationException>(() => service.SaveDraft(1, Draft(), T0.AddMinutes(1)));

        var after = service.ReadDraft();
        Assert.Equal(1, after.Revision);
        Assert.Equal(T0, Assert.IsType<SavedMapDraft>(after.Saved).SavedAt);

        repository.FailWriteDraft = false;
        Assert.Equal(new MapDraftSaveOutcome(MapDraftSaveResult.Saved, 2), service.SaveDraft(1, Draft(), T0.AddMinutes(2)));
    }
}
