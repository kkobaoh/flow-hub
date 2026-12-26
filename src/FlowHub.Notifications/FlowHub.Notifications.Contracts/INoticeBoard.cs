namespace FlowHub.Notifications.Contracts;

/// <summary>
/// 画面で知らせるメッセージの置き場。種類（<see cref="NoticeKind"/>）ごとに、新しいほうから決まった件数だけ残す。
/// </summary>
/// <remarks>
/// どのコンテキストにも依存しない。何を知らせるか（イベントを文にすること）は、組み立て（FlowHub.Api）の購読者が決める。
/// </remarks>
public interface INoticeBoard
{
    /// <summary>残している知らせ（どの種類も混ぜて、新しい順。種類ごとに、最大で決まった件数）。</summary>
    IReadOnlyList<Notice> Recent { get; }

    /// <summary>起きたことの知らせを残す。次の番号と今の時刻を付ける。</summary>
    /// <param name="audience">だれに見せるか。</param>
    Task<Notice> PostAsync(LocalizedText title, LocalizedText detail, NoticeAudience audience, CancellationToken cancellationToken);

    /// <summary>
    /// 待ちの知らせを残す（待ちはじめや、期限を過ぎたときに1回だけ出すもの）。起きたことの知らせがいくら届いても、押し出されない。
    /// </summary>
    /// <param name="audience">だれに見せるか。</param>
    Task<Notice> PostWaitingAsync(LocalizedText title, LocalizedText detail, NoticeAudience audience, CancellationToken cancellationToken);
}
