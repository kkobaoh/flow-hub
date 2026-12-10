using FlowHub.Notifications.Contracts;

namespace FlowHub.Notifications.Application;

/// <summary>
/// どこまで見たかを残す先（ポート）。
/// </summary>
internal interface ISeenMarkRepository
{
    /// <summary>どこまで見たか。まだ残していなければ 0。</summary>
    Task<long> LoadAsync(NoticeReader reader, CancellationToken cancellationToken);

    /// <summary>
    /// どこまで見たかを、その番号まで進めて残す。前より小さければ前のままにする（同時に届いても、大きいほうが残る）。
    /// </summary>
    /// <returns>残した、どこまで見たか。</returns>
    Task<long> AdvanceAsync(NoticeReader reader, long upTo, CancellationToken cancellationToken);
}

/// <summary>
/// 画面のメッセージを、見る人ごとにどこまで見たか。まだ知らせていない番号までは進めない。
/// </summary>
internal sealed class NoticeSeenMarks(ISeenMarkRepository repository, INoticeBoard board) : INoticeSeenMarks
{
    public Task<long> SeenUpToAsync(NoticeReader reader, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reader);
        return repository.LoadAsync(reader, cancellationToken);
    }

    public async Task<SeenAdvanceResult> AdvanceAsync(NoticeReader reader, long upTo, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentOutOfRangeException.ThrowIfNegative(upTo);
        if (upTo > LatestPosted())
        {
            return new SeenAdvanceResult.NotYetPosted();
        }

        return new SeenAdvanceResult.Advanced(await repository.AdvanceAsync(reader, upTo, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>いちばん新しい知らせの番号（まだなければ 0）。</summary>
    private long LatestPosted()
    {
        var recent = board.Recent; // 新しい順
        return recent.Count == 0 ? 0 : recent[0].Sequence;
    }
}
