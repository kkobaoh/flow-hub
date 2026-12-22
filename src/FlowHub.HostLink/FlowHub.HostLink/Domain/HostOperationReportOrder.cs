using FlowHub.HostLink.Contracts;

namespace FlowHub.HostLink.Domain;

/// <summary>
/// 運転状態（スタートと停止）の報告の順番の覚え（docs/domain/host-link.md「上位への報告」の全体の状態）。起きた順に、1回ずつ報告する。
/// 上位とつなぐ窓口（ワークの窓口、消耗品の窓口、セルとしての窓口）が、それぞれ1つ持ち、窓口のロックの中で使う。
/// </summary>
/// <remarks>
/// スタートは、配車の知らせ（イベント）で知り、停止は、止めた側（画面の停止を受けた組み立て、上位からの停止）から直に伝えられる。
/// イベントを届けるのが遅れると、停止のほうが先に伝わるので、そのときは、先に「スタート → 停止」と報告し、
/// 遅れて届いたスタートの知らせでは、報告を重ねない（停止 → スタートの順で届くと、上位は運転中と思ってしまう。基本の原則5）。
/// </remarks>
internal sealed class HostOperationReportOrder
{
    private static readonly HostOperationReport Started = new(HostOperationState.Started);
    private static readonly HostOperationReport Stopped = new(HostOperationState.Stopped);

    /// <summary>今のスタートを、もう報告したか（起動のときは停止なので、まだ）。</summary>
    private bool _startReported;

    /// <summary>スタートの知らせが届く前に停止になったので、先に「スタート → 停止」と報告したスタートの数（遅れて届いた知らせは、この数だけ、報告を重ねない）。</summary>
    private int _startsReportedAhead;

    /// <summary>配車が、運転のスタートを知らせた。先に報告してあるスタートの知らせなら、何も報告しない。</summary>
    public IReadOnlyList<HostOperationReport> OnStarted()
    {
        if (_startsReportedAhead > 0)
        {
            _startsReportedAhead--;
            return [];
        }

        _startReported = true;
        return [Started];
    }

    /// <summary>
    /// 運転状態を停止にした（画面の停止、上位からの停止）。スタートから停止に変わったときだけ報告する。
    /// スタートの知らせがまだ届いていなければ、先にスタートを報告してから、停止を報告する。
    /// </summary>
    /// <param name="wasRunning">停止にする前に、スタートしていたか。</param>
    public IReadOnlyList<HostOperationReport> OnStopped(bool wasRunning)
    {
        if (!wasRunning)
        {
            return []; // もう停止だった：何も変わらない
        }

        if (_startReported)
        {
            _startReported = false;
            return [Stopped];
        }

        _startsReportedAhead++;
        return [Started, Stopped];
    }

    /// <summary>起動したときに、運転状態を停止にした（いつも停止から始める）。停止を報告する。</summary>
    public IReadOnlyList<HostOperationReport> OnStoppedOnLaunch()
    {
        _startReported = false;
        return [Stopped];
    }
}
