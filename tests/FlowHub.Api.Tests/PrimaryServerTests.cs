using FlowHub.Api.Redundancy;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace FlowHub.Api.Tests;

/// <summary>2台が同時に主にならない守り（docs/domain/system.md）の、待つ・確かめる・やめるの決まりのテスト。DB は使わない。</summary>
public sealed class PrimaryServerTests
{
    private readonly FakeTimeProvider _time = new();
    private readonly MemoryStore _store = new();
    private int _standbys;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private Task<PrimaryServer> AcquireAsync(string holder) => PrimaryServer.AcquireAsync(
        _store, holder, () => { Interlocked.Increment(ref _standbys); return Task.CompletedTask; }, PrimaryTimings.Default, _time, NullLogger.Instance, Token);

    /// <summary>1秒ずつ進め、待っている処理が動き終えるのを待つ。</summary>
    private async Task AdvanceAsync(int seconds)
    {
        for (var i = 0; i < seconds; i++)
        {
            _time.Advance(TimeSpan.FromSeconds(1));
            await Task.Delay(20, Token);
        }
    }

    [Fact]
    public async Task 前の主がきちんと終わっていれば待たずに主になり世代を1つ進める()
    {
        await using (var first = await AcquireAsync("A"))
        {
            Assert.Equal((1L, "", true), (first.Generation, first.PreviousHolder, first.IsConfirmed));
        }

        await using var second = await AcquireAsync("B");

        Assert.Equal((2L, ""), (second.Generation, second.PreviousHolder));
        Assert.Equal(0, _standbys);
    }

    [Fact]
    public async Task 主が動いているあいだは控えのまま待つ()
    {
        await using var first = await AcquireAsync("A");
        var second = AcquireAsync("B");

        await AdvanceAsync(40);

        Assert.False(second.IsCompleted);
        Assert.Equal(1, _standbys); // 待ち始めたことは、1回だけ知らせる
        Assert.True(first.IsConfirmed);
        await first.DisposeAsync();
        await AdvanceAsync(1);
        await using var taken = await second;
        Assert.Equal(2, taken.Generation); // 主がやめたら、すぐに替わる
    }

    [Fact]
    public async Task 主がDBにつながらなくなったら5秒で受け付けをやめ控えは10秒たってから主になる()
    {
        await using var first = await AcquireAsync("A");
        await AdvanceAsync(2);
        var second = AcquireAsync("B");
        _store.BeatFails = true;

        await AdvanceAsync(4);
        Assert.True(first.IsConfirmed);
        await AdvanceAsync(2);
        Assert.False(first.IsConfirmed);
        Assert.False(second.IsCompleted); // 前の主が受け付けをやめてから替わる
        await AdvanceAsync(5);

        await using var taken = await second;
        Assert.Equal((2L, "A"), (taken.Generation, taken.PreviousHolder));
        Assert.Equal(2, _store.CutOffs);
        _store.BeatFails = false;
        await AdvanceAsync(2);
        Assert.True(first.Lost.IsCancellationRequested);
        Assert.False(first.IsConfirmed); // つながっても、もう主には戻らない
    }

    [Fact]
    public async Task DBが戻ったときにだれも主になっていなければそのまま主を続ける()
    {
        await using var primary = await AcquireAsync("A");
        _store.BeatFails = true;
        await AdvanceAsync(20);
        Assert.False(primary.IsConfirmed);

        _store.BeatFails = false;
        await AdvanceAsync(1);

        Assert.True(primary.IsConfirmed);
        Assert.False(primary.Lost.IsCancellationRequested);
        Assert.Equal(1, primary.Generation);
    }

    [Fact]
    public async Task 控えがDBを読めないあいだは主が止まったとはみなさない()
    {
        await using var first = await AcquireAsync("A");
        var second = AcquireAsync("B");
        await AdvanceAsync(1);
        (_store.BeatFails, _store.ReadFails) = (true, true);
        await AdvanceAsync(30);

        (_store.BeatFails, _store.ReadFails) = (false, false);
        await AdvanceAsync(5);

        Assert.False(second.IsCompleted);
        Assert.True(first.IsConfirmed);
        await first.DisposeAsync();
        await AdvanceAsync(1);
        await (await second).DisposeAsync();
    }

    [Fact]
    public async Task 前の主のつなぎを切れなければ主にならない()
    {
        _store.CutOffFails = true;

        await Assert.ThrowsAsync<InvalidOperationException>(() => AcquireAsync("A"));
    }

    [Fact]
    public async Task 主をやめたあとに前の世代がやめても今の主はやめたことにならない()
    {
        var first = await AcquireAsync("A");
        _store.BeatFails = true;
        var second = AcquireAsync("B");
        await AdvanceAsync(11);
        await using var taken = await second;

        await first.DisposeAsync();

        Assert.False((await _store.ReadAsync(Token)).Released);
    }

    private sealed class MemoryStore : IPrimaryServerStore
    {
        private readonly Lock _gate = new();
        private PrimaryServerState _state = new(0, string.Empty, 0, Released: true);

        public bool BeatFails { get; set; }

        public bool ReadFails { get; set; }

        public bool CutOffFails { get; set; }

        public int CutOffs { get; private set; }

        public Task<PrimaryServerState> ReadAsync(CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                return ReadFails ? throw new TimeoutException() : Task.FromResult(_state);
            }
        }

        public Task<bool> TryTakeAsync(PrimaryServerState seen, string holder, CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                if (_state != seen)
                {
                    return Task.FromResult(false);
                }

                _state = new(seen.Generation + 1, holder, seen.Beat + 1, Released: false);
                return Task.FromResult(true);
            }
        }

        public Task CutOffOthersAsync(CancellationToken cancellationToken)
        {
            CutOffs++;
            return CutOffFails ? Task.FromException(new InvalidOperationException()) : Task.CompletedTask;
        }

        public Task<bool> BeatAsync(long generation, CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                if (BeatFails)
                {
                    throw new TimeoutException();
                }

                if (_state.Generation != generation)
                {
                    return Task.FromResult(false);
                }

                _state = _state with { Beat = _state.Beat + 1 };
                return Task.FromResult(true);
            }
        }

        public Task ReleaseAsync(long generation, CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                if (_state.Generation == generation)
                {
                    _state = _state with { Released = true };
                }

                return Task.CompletedTask;
            }
        }
    }
}
