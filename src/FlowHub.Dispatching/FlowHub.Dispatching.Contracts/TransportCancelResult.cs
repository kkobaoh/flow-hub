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

    /// <summary>中断した、または終えた搬送なので、取りやめられない。</summary>
    NotCancelable,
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
