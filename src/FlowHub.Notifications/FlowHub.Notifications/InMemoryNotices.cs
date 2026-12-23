using FlowHub.Notifications.Application;
using FlowHub.Notifications.Contracts;
using FlowHub.Notifications.Infrastructure;

namespace FlowHub.Notifications;

/// <summary>
/// DB に残さない知らせの置き場を作る（テストと、DB を使わない組み立てのため）。DB に残すものは <see cref="NotificationsDatabase.OpenAsync"/> で開く。
/// </summary>
public static class InMemoryNotices
{
    /// <summary>残す件数の既定値（知らせの種類ごと）。</summary>
    public const int DefaultCapacity = 200;

    /// <summary>まだ何も知らせていない、DB に残さない置き場。</summary>
    /// <exception cref="ArgumentOutOfRangeException">残す件数が 1 未満のとき。</exception>
    public static INoticeBoard Create(TimeProvider timeProvider, int capacity = DefaultCapacity) =>
        new NoticeBoard(new InMemoryNoticeRepository(), timeProvider, capacity);
}
