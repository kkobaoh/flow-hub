using FlowHub.Notifications;
using FlowHub.Notifications.Contracts;

namespace FlowHub.Api.Composition.Screens;

/// <summary>
/// 画面へ送るメッセージの様子（残しているもの全部、新しい順）。変わるたびに番号を進め、画面は古い番号の様子を捨てる。
/// </summary>
/// <param name="Version">様子の番号。1から始まり、変わるたびに1つ進む。</param>
internal sealed record MessagesSnapshot(long Version, IReadOnlyList<MessageSnapshot> Messages);

/// <summary>画面へ送る、言語ごとの文（画面が、選んでいる言語の文を出す）。</summary>
/// <param name="Ja">日本語。</param>
/// <param name="En">英語。</param>
internal sealed record LocalizedTextView(string Ja, string En)
{
    public static LocalizedTextView From(LocalizedText text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return new LocalizedTextView(text.Japanese, text.English);
    }
}

/// <summary>
/// 画面へ送る1つのメッセージ。画面は、どこまで見たかを <paramref name="Sequence"/> で覚える。
/// </summary>
internal sealed record MessageSnapshot(long Sequence, DateTimeOffset At, LocalizedTextView Title, LocalizedTextView Detail)
{
    /// <summary>見せるのに要るパーミッション（管理者だけなら null。画面では、利用者を管理できる人だけに見せる）。</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string? RequiredPermission { get; init; }

    public static MessageSnapshot From(Notice notice)
    {
        ArgumentNullException.ThrowIfNull(notice);
        return new MessageSnapshot(notice.Sequence, notice.At, LocalizedTextView.From(notice.Title), LocalizedTextView.From(notice.Detail)) { RequiredPermission = notice.Audience.TryGetPermission(out var permission) ? permission : null };
    }
}
