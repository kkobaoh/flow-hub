namespace FlowHub.Notifications.Contracts;

/// <summary>
/// 画面で知らせるメッセージ（docs/screens.md「メッセージの列」）。番号は、知らせた順に 1 から付ける。
/// </summary>
public sealed record Notice
{
    public Notice(long sequence, DateTimeOffset at, string title, string detail)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sequence);
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        ArgumentNullException.ThrowIfNull(detail);
        Sequence = sequence;
        At = at;
        Title = title;
        Detail = detail;
    }

    /// <summary>だれに見せるか。</summary>
    public NoticeAudience Audience { get; init; } = NoticeAudience.Administrators;

    /// <summary>知らせた順の番号（1 から）。画面は、どこまで見たかをこの番号で覚える。</summary>
    public long Sequence { get; }

    /// <summary>知らせた時刻。</summary>
    public DateTimeOffset At { get; }

    /// <summary>何が起きたか（短い見出し）。</summary>
    public string Title { get; }

    /// <summary>くわしい中身（どの AGV、どの搬送など）。</summary>
    public string Detail { get; }
}

/// <summary>
/// メッセージをだれに見せるか。
/// </summary>
public abstract record NoticeAudience
{
    /// <summary>利用者を管理できる人（管理者）だけ。見せる相手を決めていない知らせ。</summary>
    public static NoticeAudience Administrators { get; } = new AdministratorsAudience();

    /// <summary>そのパーミッションを持つ人。</summary>
    public static NoticeAudience WithPermission(string permission) => new PermissionAudience(permission);
}

/// <summary>利用者を管理できる人（管理者）だけに見せる。</summary>
public sealed record AdministratorsAudience : NoticeAudience;

/// <summary>そのパーミッションを持つ人に見せる。</summary>
public sealed record PermissionAudience : NoticeAudience
{
    public PermissionAudience(string Permission)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(Permission);
        this.Permission = Permission;
    }

    public string Permission { get; }
}
