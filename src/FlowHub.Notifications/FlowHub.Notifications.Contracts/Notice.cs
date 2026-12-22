using System.Diagnostics.CodeAnalysis;

namespace FlowHub.Notifications.Contracts;

/// <summary>
/// 画面で知らせるメッセージ（docs/screens.md「メッセージの列」）。番号は、知らせた順に 1 から付ける。
/// </summary>
public sealed record Notice
{
    /// <summary>見出しの長さの上限（文字数）。DB の列の長さと同じ。</summary>
    public const int MaxTitleLength = 200;

    /// <summary>中身の長さの上限（文字数）。DB の列の長さと同じ。</summary>
    public const int MaxDetailLength = 1000;

    /// <summary>
    /// 見出しと中身が上限より長ければ、切り詰めて最後を「…」にする（長い文のせいで、知らせそのものが残らないことがないように。
    /// 2026-12-09 に決定。全文は、知らせる側がログに残している）。
    /// </summary>
    public Notice(long sequence, DateTimeOffset at, string title, string detail)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sequence);
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        ArgumentNullException.ThrowIfNull(detail);
        Sequence = sequence;
        At = at;
        Title = Fit(title, MaxTitleLength);
        Detail = Fit(detail, MaxDetailLength);
    }

    /// <summary>上限に収める。切るところが、2つ組の文字（サロゲートペア）の途中なら、手前で切る。</summary>
    private static string Fit(string text, int max)
    {
        if (text.Length <= max)
        {
            return text;
        }

        var keep = max - 1;
        if (char.IsHighSurrogate(text[keep - 1]))
        {
            keep--;
        }

        return string.Concat(text.AsSpan(0, keep), "…");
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

    /// <summary>見るのに要るパーミッション。管理者だけに見せるなら false。</summary>
    public bool TryGetPermission([NotNullWhen(true)] out string? permission)
    {
        permission = this switch
        {
            PermissionAudience { Permission: var name } => name,
            AdministratorsAudience => null,
            _ => throw new InvalidOperationException($"知らない見せる相手です（{this}）。"),
        };
        return permission is not null;
    }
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
