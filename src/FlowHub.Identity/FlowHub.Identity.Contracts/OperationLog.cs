namespace FlowHub.Identity.Contracts;

/// <summary>画面の操作の1件（だれが、いつ、何をしたか。docs/domain/system.md「操作の記録」）。</summary>
/// <param name="At">操作を受けた時刻。</param>
/// <param name="UserId">操作した人のユーザー ID（ログインの失敗では、入れられた ID）。人を消しても残るように、文字のまま残す。</param>
/// <param name="Operation">操作の名前（日本語。画面では、画面の言語の名前にして出す）。</param>
/// <param name="Target">相手（ワークの ID、AGV のシリアルナンバーなど）。なければ空。</param>
/// <param name="Detail">送った中身（JSON。パスワードは除いてある）。なければ空。</param>
/// <param name="Succeeded">できたか（断ったものも残す）。</param>
/// <param name="Result">結果の符号（<c>saved</c>、<c>notFound</c> など。なければ HTTP の状態コード）。</param>
public sealed record OperationRecord(DateTimeOffset At, string UserId, string Operation, string Target, string Detail, bool Succeeded, string Result);

/// <summary>残してある操作。</summary>
/// <param name="Id">残した順の番号（あとのものほど大きい）。</param>
public sealed record OperationEntry(long Id, OperationRecord Record);

/// <summary>操作の記録の絞り込み。空の文字は、絞らない。</summary>
/// <param name="UserId">このユーザー ID のもの（ぴったり同じもの）。</param>
/// <param name="Text">操作の名前か相手に、この文字があるもの。</param>
/// <param name="From">この時刻から（ちょうどを含む）。</param>
/// <param name="Until">この時刻より前（ちょうどは含まない）。</param>
/// <param name="Before">この番号より前に残したもの（続きを読むとき）。</param>
/// <param name="Limit">多くて何件（1 以上）。</param>
public sealed record OperationQuery(string UserId, string Text, DateTimeOffset From, DateTimeOffset Until, long Before, int Limit)
{
    /// <summary><see cref="Text"/> で絞るとき、名前がこのどれかの操作も合うものとする（ほかの言語の名前で探すときに使う）。</summary>
    public IReadOnlyList<string> Operations { get; init; } = [];

    /// <summary>絞り込まない。</summary>
    public static OperationQuery Latest(int limit) => new(string.Empty, string.Empty, DateTimeOffset.MinValue, DateTimeOffset.MaxValue, long.MaxValue, limit);
}

/// <summary>読んだ記録（新しい順）と、まだ続きがあるか。</summary>
public sealed record OperationPage(IReadOnlyList<OperationEntry> Entries, bool HasMore);

/// <summary>画面の操作の記録。残したものは変えない（古いものを消すだけ）。</summary>
public interface IOperationLog
{
    Task AddAsync(OperationRecord record, CancellationToken cancellationToken);

    Task<OperationPage> FindAsync(OperationQuery query, CancellationToken cancellationToken);

    /// <summary>この時刻より前の記録を消す（ちょうどは残す）。</summary>
    Task PurgeAsync(DateTimeOffset before, CancellationToken cancellationToken);
}
