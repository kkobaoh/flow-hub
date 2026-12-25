using FlowHub.Notifications.Application;
using FlowHub.Notifications.Contracts;
using Microsoft.Extensions.Time.Testing;

namespace FlowHub.Notifications.Tests;

public sealed class NoticeBoardTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 24, 9, 0, 0, TimeSpan.Zero);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 知らせに番号を1から順に付け今の時刻を入れて新しい順に出す()
    {
        var clock = new FakeTimeProvider(T0);
        var board = InMemoryNotices.Create(clock, capacity: 10);

        var first = await board.PostAsync(new("搬送を中断しました", "搬送を中断しました"), new("搬送 #11", "搬送 #11"), NoticeAudience.Administrators, Token);
        clock.Advance(TimeSpan.FromMinutes(5));
        await board.PostAsync(new("予約が取れずに止まっています", "予約が取れずに止まっています"), new("AG0001", "AG0001"), NoticeAudience.Administrators, Token);

        Assert.Equal(1, first.Sequence);
        Assert.Equal(T0, first.At);
        Assert.Equal([2L, 1L], board.Recent.Select(n => n.Sequence));
        Assert.Equal(T0.AddMinutes(5), board.Recent[0].At);
    }

    [Fact]
    public async Task 残すのは新しいほうから決まった件数まで()
    {
        var board = InMemoryNotices.Create(new FakeTimeProvider(T0), capacity: 2);

        for (var i = 1; i <= 3; i++)
        {
            await board.PostAsync(new($"知らせ{i}", $"知らせ{i}"), LocalizedText.Empty, NoticeAudience.Administrators, Token);
        }

        Assert.Equal(["知らせ3", "知らせ2"], board.Recent.Select(n => n.Title.Japanese));
    }

    [Fact]
    public async Task 待ちの知らせは起きたことの知らせに押し出されず番号の順に混ぜて出す()
    {
        var board = InMemoryNotices.Create(new FakeTimeProvider(T0), capacity: 2);

        await board.PostAsync(new("起きた1", "起きた1"), LocalizedText.Empty, NoticeAudience.Administrators, Token);
        var waiting = await board.PostWaitingAsync(new("待ち2", "待ち2"), new("中身", "中身"), NoticeAudience.WithPermission("viewWorks"), Token);
        for (var i = 3; i <= 5; i++)
        {
            await board.PostAsync(new($"起きた{i}", $"起きた{i}"), LocalizedText.Empty, NoticeAudience.Administrators, Token);
        }

        Assert.Equal(["起きた5", "起きた4", "待ち2"], board.Recent.Select(n => n.Title.Japanese));
        Assert.Equal((2L, T0, "中身", NoticeKind.Waiting, NoticeAudience.WithPermission("viewWorks")), (waiting.Sequence, waiting.At, waiting.Detail.Japanese, waiting.Kind, waiting.Audience));
    }

    [Fact]
    public async Task 待ちの知らせも決まった件数までで起きたことの知らせを押し出さない()
    {
        var board = InMemoryNotices.Create(new FakeTimeProvider(T0), capacity: 2);

        await board.PostAsync(new("起きた1", "起きた1"), LocalizedText.Empty, NoticeAudience.Administrators, Token);
        for (var i = 2; i <= 4; i++)
        {
            await board.PostWaitingAsync(new($"待ち{i}", $"待ち{i}"), LocalizedText.Empty, NoticeAudience.Administrators, Token);
        }

        Assert.Equal(["待ち4", "待ち3", "起きた1"], board.Recent.Select(n => n.Title.Japanese));
    }

    /// <summary>決めた番号の知らせだけ、残すのに失敗する保存先。</summary>
    private sealed class FailingRepository(long failingSequence) : INoticeRepository
    {
        public List<long> Added { get; } = [];

        public Task<IReadOnlyList<Notice>> LoadRecentAsync(NoticeKind kind, int count, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<Notice>>([]);

        public Task AddAsync(Notice notice, long oldestToDrop, CancellationToken cancellationToken)
        {
            if (notice.Sequence == failingSequence)
            {
                throw new InvalidOperationException("残せない");
            }

            Added.Add(notice.Sequence);
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task 知らないパーミッションの人への知らせは残さず例外にする()
    {
        var repository = new FailingRepository(failingSequence: -1);
        var board = new NoticeBoard(repository, new FakeTimeProvider(T0), capacity: 10, new HashSet<string> { "viewMap" });

        await Assert.ThrowsAsync<ArgumentException>(
            () => board.PostAsync(new("知らせ1", "知らせ1"), LocalizedText.Empty, NoticeAudience.WithPermission("viewmap"), Token));
        await Assert.ThrowsAsync<ArgumentException>(
            () => board.PostWaitingAsync(new("待ち1", "待ち1"), LocalizedText.Empty, NoticeAudience.WithPermission("viewmap"), Token));
        await board.PostAsync(new("知らせ2", "知らせ2"), LocalizedText.Empty, NoticeAudience.WithPermission("viewMap"), Token);
        await board.PostAsync(new("知らせ3", "知らせ3"), LocalizedText.Empty, NoticeAudience.Administrators, Token);

        Assert.Equal(["知らせ3", "知らせ2"], board.Recent.Select(n => n.Title.Japanese));
        Assert.Equal([1, 2], repository.Added); // 断った知らせは、番号も使わない
    }

    [Fact]
    public async Task 残せなかった知らせは手元に入れず番号は欠番にして次へ進む()
    {
        var repository = new FailingRepository(failingSequence: 2);
        var board = new NoticeBoard(repository, new FakeTimeProvider(T0), capacity: 10);
        await board.PostAsync(new("知らせ1", "知らせ1"), LocalizedText.Empty, NoticeAudience.Administrators, Token);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => board.PostAsync(new("知らせ2", "知らせ2"), LocalizedText.Empty, NoticeAudience.Administrators, Token));
        var afterFailure = board.Recent.Select(n => n.Title.Japanese).ToArray();
        var next = await board.PostAsync(new("知らせ3", "知らせ3"), LocalizedText.Empty, NoticeAudience.Administrators, Token);

        Assert.Equal(["知らせ1"], afterFailure);
        Assert.Equal(3, next.Sequence);
        Assert.Equal([3L, 1L], board.Recent.Select(n => n.Sequence));
        Assert.Equal([1L, 3L], repository.Added);
    }

    [Fact]
    public void 件数は1以上()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => InMemoryNotices.Create(TimeProvider.System, capacity: 0));
    }

    [Fact]
    public void 知らせの番号は1以上で見出しは空にできない()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new Notice(0, T0, new("見出し", "Title"), LocalizedText.Empty));
        Assert.Throws<ArgumentException>(() => new Notice(1, T0, new(" ", "Title"), LocalizedText.Empty));
        Assert.Throws<ArgumentException>(() => new Notice(1, T0, new("見出し", " "), LocalizedText.Empty));
    }

    [Fact]
    public void 長すぎる見出しと中身は切り詰めて最後を三点リーダーにする()
    {
        var notice = new Notice(1, T0, Both(new string('あ', Notice.MaxTitleLength + 1)), Both(new string('い', Notice.MaxDetailLength + 50)));
        var fits = new Notice(2, T0, Both(new string('あ', Notice.MaxTitleLength)), Both(new string('い', Notice.MaxDetailLength)));

        Assert.Equal(new string('あ', Notice.MaxTitleLength - 1) + "…", notice.Title.English);
        Assert.Equal(Both(new string('い', Notice.MaxDetailLength - 1) + "…"), notice.Detail);
        Assert.Equal((Notice.MaxTitleLength, Notice.MaxDetailLength), (fits.Title.Japanese.Length, fits.Detail.Japanese.Length)); // ちょうどの長さは、そのまま
        Assert.DoesNotContain('…', fits.Title.Japanese + fits.Detail.Japanese);
    }

    [Fact]
    public void 切り詰めるところが絵文字などの2つ組の文字の途中なら手前で切る()
    {
        var title = new string('あ', Notice.MaxTitleLength - 2) + "😀😀"; // 上限の1つ手前から、2つ組の文字が始まる

        var notice = new Notice(1, T0, Both(title), LocalizedText.Empty);

        Assert.Equal(new string('あ', Notice.MaxTitleLength - 2) + "…", notice.Title.Japanese);
    }

    private static LocalizedText Both(string text) => new(text, text);
}
