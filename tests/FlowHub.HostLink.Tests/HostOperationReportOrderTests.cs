using FlowHub.HostLink.Contracts;
using FlowHub.HostLink.Domain;

namespace FlowHub.HostLink.Tests;

/// <summary>
/// 運転状態（スタートと停止）の報告の順番（docs/domain/host-link.md「上位への報告」の全体の状態）：起きた順に、1回ずつ報告する。
/// スタートは、配車の知らせ（イベント）で知り、停止は、止めた側から直に伝えられるので、知らせが遅れると、停止のほうが先に伝わる。
/// そのときは、先に「スタート → 停止」と報告し、遅れて届いたスタートの知らせでは、重ねない。
/// 上位とつなぐ窓口（ワークの窓口、消耗品の窓口、セルとしての窓口）が、同じ覚えを使う。
/// </summary>
public sealed class HostOperationReportOrderTests
{
    private static readonly HostOperationReport Started = new(HostOperationState.Started);
    private static readonly HostOperationReport Stopped = new(HostOperationState.Stopped);

    [Fact]
    public void スタートの知らせが届いてから停止したらそれぞれのときに報告する()
    {
        var order = new HostOperationReportOrder();

        Assert.Equal([Started], order.OnStarted());
        Assert.Equal([Stopped], order.OnStopped(wasRunning: true));
    }

    [Fact]
    public void スタートの知らせが届く前に停止したら先にスタートと停止を報告し遅れて届いた知らせでは重ねない()
    {
        var order = new HostOperationReportOrder();

        Assert.Equal([Started, Stopped], order.OnStopped(wasRunning: true));
        Assert.Empty(order.OnStarted()); // 遅れて届いた、さっきのスタートの知らせ

        // 次のスタートは、知らせが届いたときに報告する
        Assert.Equal([Started], order.OnStarted());
        Assert.Equal([Stopped], order.OnStopped(wasRunning: true));
    }

    [Fact]
    public void スタートと停止を2回続けたあとに知らせが2つ遅れて届いても重ねない()
    {
        var order = new HostOperationReportOrder();

        Assert.Equal([Started, Stopped], order.OnStopped(wasRunning: true));
        Assert.Equal([Started, Stopped], order.OnStopped(wasRunning: true));
        Assert.Empty(order.OnStarted());
        Assert.Empty(order.OnStarted());
        Assert.Equal([Started], order.OnStarted());
    }

    [Fact]
    public void もう停止だったときの停止は報告しない()
    {
        var order = new HostOperationReportOrder();

        Assert.Empty(order.OnStopped(wasRunning: false));
        Assert.Equal([Started], order.OnStarted()); // 先に報告したスタートはないので、届いた知らせを報告する
    }

    [Fact]
    public void 起動のときの停止はいつも停止だけを報告する()
    {
        var order = new HostOperationReportOrder();

        Assert.Equal([Stopped], order.OnStoppedOnLaunch());
        Assert.Equal([Started], order.OnStarted()); // 設定で、起動してすぐスタートにした
        Assert.Equal([Stopped], order.OnStopped(wasRunning: true));
    }
}
