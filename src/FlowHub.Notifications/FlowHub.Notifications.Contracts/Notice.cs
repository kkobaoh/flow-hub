namespace FlowHub.Notifications.Contracts;

/// <summary>知らせの種類。残す枠を分ける（ほかの種類の知らせには、押し出されない）。</summary>
public enum NoticeKind
{
    /// <summary>起きたこと（届くたびに知らせる）。</summary>
    Occurrence,

    /// <summary>待ち（待ちはじめや、期限を過ぎたときに1回だけ知らせる）。</summary>
    Waiting,
}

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
    /// 見出しと中身が（言語ごとに）上限より長ければ、切り詰めて最後を「…」にする（長い文のせいで、知らせそのものが残らないことがないように。
    /// 2026-12-09 に決定。全文は、知らせる側がログに残している）。
    /// </summary>
    public Notice(long sequence, DateTimeOffset at, LocalizedText title, LocalizedText detail)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sequence);
        ArgumentNullException.ThrowIfNull(title);
        ArgumentException.ThrowIfNullOrWhiteSpace(title.Japanese, nameof(title));
        ArgumentException.ThrowIfNullOrWhiteSpace(title.English, nameof(title));
        ArgumentNullException.ThrowIfNull(detail);
        Sequence = sequence;
        At = at;
        Title = title.Select(text => Fit(text, MaxTitleLength));
        Detail = detail.Select(text => Fit(text, MaxDetailLength));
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

    /// <summary>知らせの種類。</summary>
    public NoticeKind Kind { get; init; } = NoticeKind.Occurrence;

    /// <summary>知らせた順の番号（1 から）。画面は、どこまで見たかをこの番号で覚える。</summary>
    public long Sequence { get; }

    /// <summary>知らせた時刻。</summary>
    public DateTimeOffset At { get; }

    /// <summary>何が起きたか（短い見出し）。</summary>
    public LocalizedText Title { get; }

    /// <summary>くわしい中身（どの AGV、どの搬送など）。</summary>
    public LocalizedText Detail { get; }
}
