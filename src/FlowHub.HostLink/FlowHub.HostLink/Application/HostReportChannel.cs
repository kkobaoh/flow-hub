using FlowHub.BuildingBlocks.Contracts;
using FlowHub.HostLink.Contracts;

namespace FlowHub.HostLink.Application;

/// <summary>
/// 上位への報告の帳面を、窓口（ワークの搬送の頼みの窓口かセルとしての窓口と、消耗品の搬送の頼みの窓口）で分け合うための持ち主
/// （docs/domain/host-link.md「消耗品のスタンダード」の 9：報告の帳面は、ワークと同じ決まり）。
/// 上位の URL は1つなので、どの窓口の報告も、同じ帳面に、1つにつながった連番で足し、順番どおりに送る。上位との通信が切れているかも、1つで決まる。
/// </summary>
/// <remarks>
/// 組み立てが1つだけ開き（開くときに、残してある帳面を読んで、送りはじめる）、窓口へ渡し、最後に閉じる。窓口は、帳面を読み直したり閉じたりしない。
/// </remarks>
public sealed class HostReportChannel : IDisposable
{
    internal HostReportChannel(HostReportBook book)
    {
        ArgumentNullException.ThrowIfNull(book);
        Book = book;
    }

    internal HostReportBook Book { get; }

    /// <summary>上位へ報告か確かめが届いているか（起動してから、最初の結果が出るまでは、まだわからない）。</summary>
    public HostReach Reach => Book.Reach;

    /// <summary>まだ上位へ届いていない報告（連番の順）。</summary>
    public IReadOnlyList<HostReport> Pending => Book.Pending;

    /// <summary>報告を裏で送り終えたあとの、組み立ての後始末（知らせたイベントを届ける）をつなぐ。</summary>
    public void AttachAfterBackgroundWork(Func<CancellationToken, Task> afterBackgroundWork) => Book.AttachAfterBackgroundWork(afterBackgroundWork);

    /// <summary>裏で送っている報告を、送り終える（届くか、届かずに送り直しを待つ）まで待つ（テストと、時刻を手で進めるとき）。</summary>
    public Task WhenIdleAsync() => Book.WhenIdleAsync();

    public void Dispose() => Book.Dispose();

    /// <summary>報告の帳面を開く（残してある帳面を読み、間隔を待たずに、裏で送りはじめる）。</summary>
    internal static async Task<HostReportChannel> OpenAsync(
        IHostReportRepository repository, IHostReportSink sink, IEventPublisher publisher, TimeProvider timeProvider, HostReportSettings settings, CancellationToken cancellationToken)
    {
        var book = new HostReportBook(repository, sink, publisher, timeProvider, settings);
        await book.LoadAsync(cancellationToken).ConfigureAwait(false);
        return new HostReportChannel(book);
    }
}
