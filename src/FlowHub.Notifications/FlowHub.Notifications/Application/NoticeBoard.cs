using FlowHub.Notifications.Contracts;

namespace FlowHub.Notifications.Application;

/// <summary>
/// 知らせを残す先（ポート）。決まりごと（番号の付け方、残す件数）は <see cref="NoticeBoard"/> が受け持ち、ここはそのとおりに読み書きするだけにする。
/// </summary>
internal interface INoticeRepository
{
    /// <summary>その種類の知らせを、新しいほうから決まった件数だけ読む（開いたとき）。</summary>
    Task<IReadOnlyList<Notice>> LoadRecentAsync(NoticeKind kind, int count, CancellationToken cancellationToken);

    /// <summary>知らせを書き、同じ種類で、番号が <paramref name="dropUpTo"/> 以下の古い知らせを消す（0 なら、何も消さない）。</summary>
    Task AddAsync(Notice notice, long dropUpTo, CancellationToken cancellationToken);
}

/// <summary>
/// 画面で知らせるメッセージの置き場。種類ごとに、新しいほうから決まった件数だけ手元に持ち、知らせるたびに残す。
/// 手元には、残せたものだけを入れる。
/// </summary>
internal sealed class NoticeBoard : INoticeBoard
{
    private readonly INoticeRepository _repository;
    private readonly TimeProvider _timeProvider;
    private readonly int _capacity;
    private readonly IReadOnlySet<string>? _permissions;
    private readonly Lock _lock = new();
    private readonly List<Notice> _notices = []; // どの種類も混ぜて、新しい順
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

    /// <summary>種類ごとに、新しいほうから決まった件数を読み、手元に入れる（開いたとき）。</summary>
    internal async Task LoadAsync(CancellationToken cancellationToken)
    {
        foreach (var kind in Enum.GetValues<NoticeKind>())
        {
            foreach (var notice in await _repository.LoadRecentAsync(kind, _capacity, cancellationToken).ConfigureAwait(false))
            {
                Keep(notice);
            }
        }
    }

    public Task<Notice> PostAsync(LocalizedText title, LocalizedText detail, NoticeAudience audience, CancellationToken cancellationToken) =>
        PostAsync(NoticeKind.Occurrence, title, detail, audience, cancellationToken);

    public Task<Notice> PostWaitingAsync(LocalizedText title, LocalizedText detail, NoticeAudience audience, CancellationToken cancellationToken) =>
        PostAsync(NoticeKind.Waiting, title, detail, audience, cancellationToken);

    private async Task<Notice> PostAsync(NoticeKind kind, LocalizedText title, LocalizedText detail, NoticeAudience audience, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(audience);
        if (_permissions is not null && audience.TryGetPermission(out var permission) && !_permissions.Contains(permission))
        {
            throw new ArgumentException($"知らないパーミッションの人には知らせられません（{permission}）。", nameof(audience));
        }

        Notice notice;
        long dropUpTo;
        lock (_lock)
        {
            notice = new Notice(_lastSequence + 1, _timeProvider.GetUtcNow(), title, detail) { Audience = audience, Kind = kind };
            _lastSequence = notice.Sequence;
            dropUpTo = DropUpTo(kind);
        }

        await _repository.AddAsync(notice, dropUpTo, cancellationToken).ConfigureAwait(false);
        Keep(notice);
        return notice;
    }

    /// <summary>この種類の知らせを1件足すと、決まった件数を超えて消すことになる番号（それ以下を消す。超えなければ 0）。ロックの中で呼ぶ。</summary>
    private long DropUpTo(NoticeKind kind) =>
        _notices.Where(n => n.Kind == kind).Skip(_capacity - 1).FirstOrDefault()?.Sequence ?? 0;

    /// <summary>知らせを手元に入れる。番号の順に並べ、同じ種類で決まった件数より古いものは捨てる。</summary>
    private void Keep(Notice notice)
    {
        lock (_lock)
        {
            var index = _notices.FindIndex(n => n.Sequence < notice.Sequence);
            _notices.Insert(index < 0 ? _notices.Count : index, notice);
            if (_notices.Count(n => n.Kind == notice.Kind) > _capacity)
            {
                _notices.RemoveAt(_notices.FindLastIndex(n => n.Kind == notice.Kind));
            }

            _lastSequence = Math.Max(_lastSequence, notice.Sequence);
        }
    }
}
