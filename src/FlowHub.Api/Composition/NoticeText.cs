using FlowHub.Notifications.Contracts;

namespace FlowHub.Api.Composition;

/// <summary>画面の知らせの文を作る部品。</summary>
internal static class NoticeText
{
    /// <summary>ID などを並べて書く（日本語は「、」、英語はカンマで区切る）。1つもなければ「なし」。</summary>
    public static LocalizedText List<T>(IEnumerable<T> items)
    {
        var written = items.Select(item => $"{item}").ToArray();
        return written.Length == 0 ? new LocalizedText("なし", "none") : new LocalizedText(string.Join("、", written), string.Join(", ", written));
    }

    /// <summary>品種と個数を並べて書く。</summary>
    public static LocalizedText Counts<T>(IEnumerable<(T Name, int Count)> items)
    {
        var written = items.ToArray();
        return new LocalizedText(
            string.Join("、", written.Select(item => $"{item.Name} が{item.Count}個")),
            string.Join(", ", written.Select(item => $"{item.Name} x{item.Count}")));
    }
}
