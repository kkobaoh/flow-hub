namespace FlowHub.Notifications.Contracts;

/// <summary>
/// 画面で知らせるメッセージの置き場。新しいほうから決まった件数だけ残す。
/// </summary>
/// <remarks>
/// どのコンテキストにも依存しない。何を知らせるか（イベントを文にすること）は、組み立て（FlowHub.Api）の購読者が決める。
/// </remarks>
public interface INoticeBoard
{
    /// <summary>残している知らせ（新しい順。最大で、決まった件数）。</summary>
    IReadOnlyList<Notice> Recent { get; }

    /// <summary>知らせを残す。次の番号と今の時刻を付ける。</summary>
    /// <param name="audience">だれに見せるか。</param>
    Task<Notice> PostAsync(string title, string detail, NoticeAudience audience, CancellationToken cancellationToken);
}
