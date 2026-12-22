namespace FlowHub.Works.Contracts;

/// <summary>運ぶ先の「受け入れできる」の知らせを使う口（ワークのために予約する、予約を解く、すべて捨てる）。</summary>
public interface IWorkReservations
{
    /// <summary>
    /// 搬送を頼む前に、運ぶ先の知らせをワークのために予約する（ワークは運ぶ予定になり、ほかのワークはその知らせを使えない）。
    /// ワークは、変わらない内部の番号で指す（選んだあとに ID を直されても、同じワークを指す）。
    /// </summary>
    Task<ReservationResult> ReserveAsync(WorkNumber work, WorkAcceptor acceptor, CancellationToken cancellationToken);

    /// <summary>予約を解く（搬送を頼めなかった、割り当て前に取りやめた）。予約がなければ何もしない。ワークは、変わらない内部の番号で指す。</summary>
    Task ReleaseAsync(WorkNumber work, CancellationToken cancellationToken);

    /// <summary>
    /// まだ使っていない「受け入れできる」の知らせを、すべて捨てる（ワークの搬送のモードを変えて再起動したとき。docs/domain/host-link.md「モードを変えたとき」）。
    /// ワークの記録（所在、レシピ、終わった工程の数など）は変えない。
    /// </summary>
    /// <returns>捨てた知らせの数（なければ 0）。</returns>
    Task<int> ForgetAcceptancesAsync(CancellationToken cancellationToken);
}
