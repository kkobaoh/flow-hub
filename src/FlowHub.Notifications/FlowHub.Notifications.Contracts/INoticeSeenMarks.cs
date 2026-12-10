namespace FlowHub.Notifications.Contracts;

/// <summary>
/// 画面のメッセージを、見る人ごとにどこまで見たか（メッセージの番号）。どの端末でも同じにし、再起動しても残す
/// （docs/screens.md「メッセージの列」）。
/// </summary>
public interface INoticeSeenMarks
{
    /// <summary>どこまで見たか（メッセージの番号）。まだ残していなければ 0（残っているものは、すべて「まだ見ていない」）。</summary>
    Task<long> SeenUpToAsync(NoticeReader reader, CancellationToken cancellationToken);

    /// <summary>
    /// どこまで見たかを、その番号まで進める。前より小さい番号なら、戻さずに前のままにする（ほかの端末の古い頼みが、あとから届いても崩れないため）。
    /// </summary>
    /// <param name="upTo">見たメッセージの番号（0 以上）。</param>
    /// <exception cref="ArgumentOutOfRangeException">番号が負のとき。</exception>
    Task<SeenAdvanceResult> AdvanceAsync(NoticeReader reader, long upTo, CancellationToken cancellationToken);
}

/// <summary>どこまで見たかを進めた結果。</summary>
public abstract record SeenAdvanceResult
{
    private SeenAdvanceResult() { }

    /// <summary>進めた（前より小さければ、前のまま）。</summary>
    /// <param name="SeenUpTo">残した、どこまで見たか。</param>
    public sealed record Advanced(long SeenUpTo) : SeenAdvanceResult;

    /// <summary>まだ知らせていない番号なので、進めなかった。</summary>
    public sealed record NotYetPosted : SeenAdvanceResult;
}

/// <summary>メッセージを見る人（利用者の ID）。空にはできない。</summary>
public sealed record NoticeReader
{
    public NoticeReader(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        Value = value;
    }

    public string Value { get; }

    public override string ToString() => Value;
}
