using FlowHub.HostLink.Contracts;

namespace FlowHub.Api.Composition;

/// <summary>上位との通信の様子（画面の頭に出す）。</summary>
internal enum HostConnectionState
{
    /// <summary>上位と連携していない（切れているかを、見ていない）。</summary>
    NotLinked,

    /// <summary>上位へ報告が届いている（最後に送ったとき。起動してすぐの、まだわからないあいだも、画面にはこれを出す）。</summary>
    Connected,

    /// <summary>上位との通信が切れている（報告か、中身のない確かめが届かなかった）。</summary>
    Disconnected,
}

/// <summary>上位との連携の窓口が持つ様子を、画面の頭に出す様子にする。</summary>
internal static class HostConnectionStateExtensions
{
    /// <summary>
    /// 起動してすぐの、まだわからないあいだは、画面には「届いている」と同じに出す（「切れている」を出さない。
    /// 最初に届いたときに、画面の様子を変わったことにしない）。
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">決めていない値のとき。</exception>
    public static HostConnectionState ToConnectionState(this HostReach reach) => reach switch
    {
        HostReach.Unconfirmed or HostReach.Reachable => HostConnectionState.Connected,
        HostReach.Unreachable => HostConnectionState.Disconnected,
        _ => throw new ArgumentOutOfRangeException(nameof(reach), reach, "知らない、上位との通信の様子です。"),
    };
}
