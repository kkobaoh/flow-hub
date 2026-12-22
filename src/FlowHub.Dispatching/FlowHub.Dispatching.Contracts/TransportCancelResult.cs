namespace FlowHub.Dispatching.Contracts;

/// <summary>
/// 搬送を取りやめた結果。
/// </summary>
public enum TransportCancelResult
{
    /// <summary>取りやめた（割り当て前なら待ち行列から外した。割り当てたあとなら AGV を止めて、取りやめを知らせた）。</summary>
    Canceled,

    /// <summary>取りやめを受け付けた。受け渡しの途中なので、キャリアを上げたところで止まり、取りやめを知らせる。</summary>
    Canceling,

    /// <summary>搬送先で受け渡しの許可を出したあとなので、最後まで終えて完了にする（ものが搬送先に届くため）。</summary>
    Completing,

    /// <summary>割り当て前だけを取りやめる頼み（<see cref="TransportCancelScope.BeforeAssignment"/>）で、もう割り当てていたので、取りやめずにそのまま運ぶ。</summary>
    AlreadyAssigned,

    /// <summary>中断した、または終えた搬送なので、取りやめられない。</summary>
    NotCancelable,

    /// <summary>
    /// 知らない搬送（終わってから決めた件数より古くなって忘れた搬送、再起動の前の搬送など）。遅れて届いた取りやめとして、何もせずに捨てる
    /// （ログに残し、画面には出さない。2026-12-11 に決定）。
    /// </summary>
    UnknownTransport,
}

/// <summary>取りやめる範囲。</summary>
public enum TransportCancelScope
{
    /// <summary>割り当て前のときだけ取りやめる（割り当てたあとなら、そのまま運ぶ）。</summary>
    BeforeAssignment,

    /// <summary>どの段階でも取りやめる（割り当てたあとは、AGV へのコマンドの単位で）。</summary>
    AnyStage,
}

/// <summary>受け渡しの完了を伝えた結果。</summary>
public enum TransferCompletionResult
{
    /// <summary>受け付けた（搬送を進めた。受け渡しの途中で中断した搬送なら、受け渡しは済んだと記録した）。</summary>
    Accepted,

    /// <summary>搬送の段階と合わない知らせなので、状態を変えずに知らせた（<see cref="TransportReportMismatched"/>）。</summary>
    Mismatched,

    /// <summary>
    /// 知らない搬送（終わってから決めた件数より古くなって忘れた搬送、再起動の前の搬送など）。遅れて届いた知らせとして、何もせずに捨てる
    /// （ログに残し、画面には出さない。2026-12-11 に決定）。
    /// </summary>
    UnknownTransport,
}

/// <summary>
/// 中断した搬送を、やり直した・取りやめた結果。断ったときは、何も変えていない。
/// </summary>
public enum InterruptedTransportResult
{
    /// <summary>やり直した（搬送元か搬送先へ向かう。キャリアが下がっていれば、先に上げる）。</summary>
    Resumed,

    /// <summary>取りやめた。</summary>
    Canceled,

    /// <summary>搬送先で降ろし終えていたので、完了にした。</summary>
    Completed,

    /// <summary>中断した搬送ではない。</summary>
    NotInterrupted,

    /// <summary>受け渡しの途中で中断したので、やり直せない（取りやめるだけ）。</summary>
    CannotRetryDuringTransfer,

    /// <summary>AGV が動かせない（位置リセットの前、コントロールステータスがオートでない）。</summary>
    AgvNotReady,
}
