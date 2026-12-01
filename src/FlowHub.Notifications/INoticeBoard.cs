using FlowHub.Notifications.Application;
using FlowHub.Notifications.Infrastructure;

namespace FlowHub.Notifications;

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
    Task<Notice> PostAsync(string title, string detail, CancellationToken cancellationToken, string? requiredPermission = null);
}

/// <summary>
/// DB に残さない知らせの置き場を作る（テストと、DB を使わない組み立てのため）。DB に残すものは <see cref="NotificationsDatabase.OpenAsync"/> で開く。
/// </summary>
public static class InMemoryNotices
{
    /// <summary>残す件数の既定値。</summary>
    public const int DefaultCapacity = 200;

    /// <summary>まだ何も知らせていない、DB に残さない置き場。</summary>
    /// <exception cref="ArgumentOutOfRangeException">残す件数が 1 未満のとき。</exception>
    public static INoticeBoard Create(TimeProvider timeProvider, int capacity = DefaultCapacity) =>
        new NoticeBoard(new InMemoryNoticeRepository(), timeProvider, capacity);
}
