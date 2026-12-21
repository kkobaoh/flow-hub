using FlowHub.Map.Application;
using FlowHub.Map.Contracts;
using FlowHub.Map.Domain;
using FlowHub.Map.Infrastructure;

namespace FlowHub.Map.Tests;

/// <summary>
/// 残している途中（公開、高さ、下書き）でも、今の版とキャリアの高さを、書き終わるのを待たずに読めることのテスト（R9）。
/// 残す先が、合図があるまで戻らない偽物で確かめる。
/// </summary>
public class MapReadWhileWritingTests
{
    private static readonly PanelId A = new("A");
    private static readonly PanelId T = new("T");
    private static readonly DateTimeOffset T0 = new(2026, 12, 21, 9, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);

    /// <summary>決めた操作に入ったら、合図があるまで戻らない残す先。</summary>
    private sealed class BlockingRepository : IMapRepository
    {
        private readonly InMemoryMapRepository _inner = new();

        public ManualResetEventSlim Entered { get; } = new();

        public ManualResetEventSlim Release { get; } = new();

        public bool BlockSaveVersion { get; set; }

        public bool BlockWriteDraft { get; set; }

        public Task<StoredMap> LoadAsync(CancellationToken cancellationToken) => _inner.LoadAsync(cancellationToken);

        public void SaveVersion(int version, MapSnapshot snapshot)
        {
            BlockIf(BlockSaveVersion);
            _inner.SaveVersion(version, snapshot);
        }

        public void SaveCarrierHeight(PanelId panel, CarrierHeightChange change) => _inner.SaveCarrierHeight(panel, change);

        public MapDraftState ReadDraft() => _inner.ReadDraft();

        public void WriteDraft(MapDraftState state)
        {
            BlockIf(BlockWriteDraft);
            _inner.WriteDraft(state);
        }

        public Task<IReadOnlyList<int>> GetPublishedVersionsAsync(CancellationToken cancellationToken) =>
            _inner.GetPublishedVersionsAsync(cancellationToken);

        private void BlockIf(bool block)
        {
            if (block)
            {
                Entered.Set();
                Release.Wait(Wait);
            }
        }
    }

    private static MapSnapshot WithTransfer() =>
        MapSnapshot.Create(
            [new Panel(A, PanelType.Normal, false), new Panel(T, PanelType.Transfer, true)],
            [new Connection(A, T, 800, new Heading(0), OneWay: false)]).Snapshot!;

    [Fact]
    public async Task 公開を残している途中でも今の版と高さを待たずに読める()
    {
        var repository = new BlockingRepository();
        var service = new MapService(repository);
        await service.PublishAsync(WithTransfer(), TestContext.Current.CancellationToken);
        await service.SetCarrierHeightAsync(T, 120, T0, TestContext.Current.CancellationToken);
        repository.BlockSaveVersion = true;

        var publishing = Task.Run(() => service.PublishAsync(WithTransfer(), TestContext.Current.CancellationToken), TestContext.Current.CancellationToken);
        Assert.True(repository.Entered.Wait(Wait, TestContext.Current.CancellationToken));

        var read = Task.Run(() => (service.Current, service.CurrentVersion, service.CurrentProblems, service.CarrierHeightOf(T)), TestContext.Current.CancellationToken);
        var finished = await Task.WhenAny(read, Task.Delay(Wait, TestContext.Current.CancellationToken));

        repository.Release.Set();
        await publishing;
        Assert.Same(read, finished);
        var (current, version, problems, height) = await read;
        Assert.IsType<PublishedMap>(current);
        Assert.Equal(1, version); // 残し終えるまでは、前の版
        Assert.Empty(problems);
        Assert.Equal(120, Assert.IsType<CarrierHeightSetting>(height).HeightMm);
        Assert.Equal(2, service.CurrentVersion);
    }

    [Fact]
    public async Task 下書きを残している途中でも今の版と高さを待たずに設定できる()
    {
        var repository = new BlockingRepository();
        var service = new MapService(repository);
        await service.PublishAsync(WithTransfer(), TestContext.Current.CancellationToken);
        repository.BlockWriteDraft = true;

        var saving = Task.Run(() => service.SaveDraftAsync(0, new MapDraft(1000, [], []), T0, TestContext.Current.CancellationToken), TestContext.Current.CancellationToken);
        Assert.True(repository.Entered.Wait(Wait, TestContext.Current.CancellationToken));

        var set = Task.Run(() => service.SetCarrierHeightAsync(T, 130, T0, TestContext.Current.CancellationToken), TestContext.Current.CancellationToken);
        var finished = await Task.WhenAny(set, Task.Delay(Wait, TestContext.Current.CancellationToken));

        repository.Release.Set();
        await saving;
        Assert.Same(set, finished);
        Assert.Equal(CarrierHeightSaveResult.Saved, await set);
    }
}
