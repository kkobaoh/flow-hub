using FlowHub.HostLink.Contracts;
using FlowHub.HostLink.Domain;

namespace FlowHub.HostLink.Tests;

/// <summary>
/// 上位との通信が切れているかの判断（docs/domain/host-link.md「上位との通信の方式」）：報告か確かめが届いたかで決める。
/// 起動してすぐは、まだ何も送っていないので「まだわからない」から始め、最初の結果で決める。
/// </summary>
public sealed class HostReachRulesTests
{
    [Fact]
    public void 届いたかで次の様子と知らせることを決める()
    {
        (HostReach Current, bool Delivered, HostReachChange Expected)[] table =
        [
            (HostReach.Unconfirmed, true, new(HostReach.Reachable, HostReachNotice.None)), // 起動してから初めて届いた：戻ったのではないので、知らせない
            (HostReach.Unconfirmed, false, new(HostReach.Unreachable, HostReachNotice.Lost)), // 起動してから初めて送って届かない：すぐ切れているにする
            (HostReach.Reachable, true, new(HostReach.Reachable, HostReachNotice.None)),
            (HostReach.Reachable, false, new(HostReach.Unreachable, HostReachNotice.Lost)),
            (HostReach.Unreachable, true, new(HostReach.Reachable, HostReachNotice.Restored)),
            (HostReach.Unreachable, false, new(HostReach.Unreachable, HostReachNotice.None)), // 切れたことは、1回だけ知らせる
        ];

        Assert.All(table, row => Assert.Equal(row.Expected, HostReachRules.After(row.Current, row.Delivered)));
    }

    [Fact]
    public void 決めていない値の様子は断る()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => HostReachRules.After((HostReach)99, delivered: true));
    }
}
