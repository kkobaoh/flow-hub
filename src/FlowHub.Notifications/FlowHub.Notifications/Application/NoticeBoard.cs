using FlowHub.Notifications.Contracts;

namespace FlowHub.Notifications.Application;

/// <summary>
/// 知らせを残す先（ポート）。決まりごと（番号の付け方、残す件数）は <see cref="NoticeBoard"/> が受け持ち、ここはそのとおりに読み書きするだけにする。
/// </summary>
internal interface INoticeRepository
{
    /// <summary>新しいほうから、決まった件数を読む（開いたとき）。</summary>
    Task<IReadOnlyList<Notice>> LoadRecentAsync(int count, CancellationToken cancellationToken);

    /// <summary>知らせを書き、番号が <paramref name="oldestToDrop"/> 以下の古い知らせを消す。</summary>
    Task AddAsync(Notice notice, long oldestToDrop, CancellationToken cancellationToken);
}

/// <summary>
/// 画面で知らせるメッセージの置き場。新しいほうから決まった件数だけ手元に持ち、知らせるたびに残す。
/// 手元には、残せたものだけを入れる。
/// </summary>
internal sealed class NoticeBoard : INoticeBoard
{
    private readonly INoticeRepository _repository;
    private readonly TimeProvider _timeProvider;
    private readonly int _capacity;
    private readonly IReadOnlySet<string>? _permissions;
    private readonly Lock _lock = new();
    private readonly List<Notice> _notices = []; // 新しい順
    private long _lastSequence;

    /// <param name="permissions">
    /// 見せる相手に使えるパーミッションの名前。知らない名前で知らせると、だれにも見えないので、知らせるときに例外にする。
    /// 渡さなければ、確かめない（パーミッションを持たないテストの置き場）。
    /// </param>
    public NoticeBoard(INoticeRepository repository, TimeProvider timeProvider, int capacity, IReadOnlySet<string>? permissions = null)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        _repository = repository;
        _timeProvider = timeProvider;
        _capacity = capacity;
        _permissions = permissions;
    }

    public IReadOnlyList<Notice> Recent
    {
        get
        {
            lock (_lock)
            {
                return [.. _notices];
            }
        }
    }

    /// <summary>新しいほうから決まった件数を読み、手元に入れる（開いたとき）。</summary>
    internal async Task LoadAsync(CancellationToken cancellationToken)
    {
        foreach (var notice in await _repository.LoadRecentAsync(_capacity, cancellationToken).ConfigureAwait(false))
        {
            Keep(notice);
        }
    }

    public async Task<Notice> PostAsync(string title, string detail, NoticeAudience audience, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(audience);
        if (_permissions is not null && audience.TryGetPermission(out var permission) && !_permissions.Contains(permission))
        {
            throw new ArgumentException($"知らないパーミッションの人には知らせられません（{permission}）。", nameof(audience));
        }

        Notice notice;
        lock (_lock)
        {
            notice = new Notice(_lastSequence + 1, _timeProvider.GetUtcNow(), title, detail) { Audience = audience };
            _lastSequence = notice.Sequence;
        }

        await _repository.AddAsync(notice, notice.Sequence - _capacity, cancellationToken).ConfigureAwait(false);
        Keep(notice);
        return notice;
    }

    /// <summary>知らせを手元に入れる。番号の順に並べ、決まった件数より古いものは捨てる。</summary>
    private void Keep(Notice notice)
    {
        lock (_lock)
        {
            var index = _notices.FindIndex(n => n.Sequence < notice.Sequence);
            _notices.Insert(index < 0 ? _notices.Count : index, notice);
            if (_notices.Count > _capacity)
            {
                _notices.RemoveRange(_capacity, _notices.Count - _capacity);
            }

            _lastSequence = Math.Max(_lastSequence, notice.Sequence);
        }
    }
}
