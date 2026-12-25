namespace FlowHub.Notifications.Contracts;

/// <summary>
/// 画面に出す文を、画面で選べる言語（日本語、英語）ごとに持つ。両方を必ず書く（片方を書き忘れると、ビルドで見つかる）。
/// </summary>
/// <remarks>
/// 知らせは、知らせるときに両方の文を作って残す（画面で言語を切り替えると、残っている知らせもその言語で出る。2026-12-25 に推奨で決定）。
/// 英語の文には、日本語だけの自由な文（通信の失敗のわけなど）を混ぜず、サーバーのログを見るように書く。
/// </remarks>
public sealed record LocalizedText
{
    public LocalizedText(string Japanese, string English)
    {
        ArgumentNullException.ThrowIfNull(Japanese);
        ArgumentNullException.ThrowIfNull(English);
        this.Japanese = Japanese;
        this.English = English;
    }

    /// <summary>空の文。</summary>
    public static LocalizedText Empty { get; } = new(string.Empty, string.Empty);

    public string Japanese { get; }

    public string English { get; }

    /// <summary>どちらの言語の文も、同じように変える。</summary>
    public LocalizedText Select(Func<string, string> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        return new LocalizedText(change(Japanese), change(English));
    }
}
