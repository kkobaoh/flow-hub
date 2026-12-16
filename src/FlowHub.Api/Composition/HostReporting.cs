using FlowHub.Gateway.HostSystem;
using FlowHub.HostLink.Application;
using FlowHub.HostLink.Contracts;
using FlowHub.Simulator;

namespace FlowHub.Api.Composition;

/// <summary>
/// 上位への報告の送り先（設定した上位の URL へ送る本物か、仮の上位）と、報告の帳面の持ち主。上位とつなぐ窓口（ワークの搬送の頼みの窓口かセルとしての窓口と、
/// 消耗品の搬送の頼みの窓口）は、この1つを分け合う（上位の URL は1つなので、連番を1つにつなげる。docs/domain/host-link.md「消耗品のスタンダード」の 9）。
/// 組み立てが、窓口を開く前に1つだけ開き、窓口を閉じたあとで閉じる。
/// </summary>
/// <param name="sink">上位へ報告を送るポート。</param>
/// <param name="channel">報告の帳面。</param>
internal sealed class HostReporting(IHostReportSink sink, HostReportChannel channel) : IDisposable
{
    /// <summary>報告の帳面（窓口へ渡す）。</summary>
    public HostReportChannel Channel => channel;

    /// <summary>上位との通信の様子（画面の頭に出す）。</summary>
    public HostConnectionState Connection => HostConnectionStates.From(channel.Reach);

    /// <summary>仮の上位（届いた報告を覚え、上位の代わりに頼みを出せる）。</summary>
    /// <exception cref="InvalidOperationException">仮の上位を使っていない（設定した上位の URL へ送っている）とき。</exception>
    public HostSimulator SimulatedHost => sink as HostSimulator ?? throw new InvalidOperationException("仮の上位を使っていません（設定の Simulator:UseHost）。");

    /// <summary>仮の上位を使っているか。</summary>
    public bool Simulated => sink is HostSimulator;

    /// <summary>裏で送っている報告を、送り終えるまで待つ（テストと、時刻を手で進めるとき）。</summary>
    public Task WhenIdleAsync() => channel.WhenIdleAsync();

    /// <summary>
    /// 上位へ報告を送るポートを作る：設定した上位の URL へ HTTP で送る本物か、プロセスの中の仮の上位。
    /// </summary>
    /// <param name="callTimeout">上位の返事を待つ時間（外部との通信の決まりと同じ）。</param>
    /// <exception cref="ArgumentOutOfRangeException">報告を送らない（上位とつながない）とき。組み込まないので、ここには来ない。</exception>
    public static IHostReportSink CreateSink(HostReportRoute route, TimeSpan callTimeout, TimeProvider timeProvider) => route switch
    {
        HostReportRoute.Http { Url: var url } => new HttpHostReportSink(url, callTimeout, timeProvider),
        HostReportRoute.Simulated => new HostSimulator(),
        _ => throw new ArgumentOutOfRangeException(nameof(route), route, "上位へ報告を送る先がありません。"),
    };

    /// <summary>先に、報告を送るのを止める（帳面を閉じる）。そのあと、送り先を閉じる。</summary>
    public void Dispose()
    {
        channel.Dispose();
        (sink as IDisposable)?.Dispose();
    }
}
