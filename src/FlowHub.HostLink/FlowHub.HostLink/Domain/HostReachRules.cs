using FlowHub.HostLink.Contracts;

namespace FlowHub.HostLink.Domain;

/// <summary>上位との通信の様子が変わったときに、知らせること。</summary>
internal enum HostReachNotice
{
    /// <summary>知らせない（変わらない。起動してから初めて届いた）。</summary>
    None,

    /// <summary>切れた。</summary>
    Lost,

    /// <summary>戻った。</summary>
    Restored,
}

/// <summary>報告か確かめを送った結果の、次の様子と、知らせること。</summary>
internal sealed record HostReachChange(HostReach Next, HostReachNotice Notice);

/// <summary>上位との通信が切れているかの判断（副作用のない計算）。</summary>
internal static class HostReachRules
{
    /// <summary>
    /// 報告か確かめを送った結果から、次の様子と、知らせることを決める。届かなければ「切れている」、届けば「届いている」。
    /// 知らせるのは、変わったときだけ（起動してから初めて届いたときは、戻ったのではないので、知らせない。初めて届かなかったときは、切れたと知らせる）。
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">決めていない値の様子のとき。</exception>
    public static HostReachChange After(HostReach current, bool delivered) => (current, delivered) switch
    {
        (HostReach.Unconfirmed or HostReach.Reachable, true) => new(HostReach.Reachable, HostReachNotice.None),
        (HostReach.Unreachable, true) => new(HostReach.Reachable, HostReachNotice.Restored),
        (HostReach.Unconfirmed or HostReach.Reachable, false) => new(HostReach.Unreachable, HostReachNotice.Lost),
        (HostReach.Unreachable, false) => new(HostReach.Unreachable, HostReachNotice.None),
        _ => throw new ArgumentOutOfRangeException(nameof(current), current, "決めていない値の、上位との通信の様子です。"),
    };
}
