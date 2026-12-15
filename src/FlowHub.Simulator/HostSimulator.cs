using FlowHub.HostLink.Contracts;
using FlowHub.Works.Contracts;

namespace FlowHub.Simulator;

/// <summary>
/// 仮の上位（上位システムの代わり。docs/domain/host-link.md「上位システムとの連携のモード（スタンダード、コネクテッド、インテグレーテッド）」）。
/// 上位へ報告を送るポートの仮の実装として、上位の URL の代わりに、プロセスの中で報告を受けて、新しいほうから決めた件数だけ覚える。
/// 開発のとき、画面なしでも搬送を頼めるように、上位の代わりに頼みを出す入り口を持つ（上位との連携の窓口へ、そのまま渡す）。
/// </summary>
/// <remarks>
/// <see cref="Fail"/> にすると、届かない上位の代わりをする（報告は、報告の帳面にたまる）。
/// 頼みを出したあとは、本物の HTTP の窓口と同じく、組み立ての後始末（イベントを届けて、画面へ様子を送る）を呼ぶ。
/// </remarks>
public sealed class HostSimulator : IHostReportSink
{
    /// <summary>覚えておく報告の件数。</summary>
    public const int Kept = 1000;

    private readonly Lock _lock = new();
    private readonly Queue<HostReport> _received = new();
    private int _attempts;
    private int _checks;
    private Attached? _attached;

    /// <summary>届かないことにするか。</summary>
    public bool Fail { get; set; }

    /// <summary>報告を送ろうとした回数（届かなかったものも）。</summary>
    public int Attempts => Volatile.Read(ref _attempts);

    /// <summary>中身のない確かめを送ろうとした回数（届かなかったものも）。</summary>
    public int Checks => Volatile.Read(ref _checks);

    /// <summary>届いた報告（届いた順。新しいほうから <see cref="Kept"/> 件まで）。</summary>
    public IReadOnlyList<HostReport> Received
    {
        get
        {
            lock (_lock)
            {
                return [.. _received];
            }
        }
    }

    /// <summary>頼みを渡す先（上位との連携の窓口）と、頼みのあとの後始末をつなぐ（窓口は、このポートを受け取って作るので、あとからつなぐ）。</summary>
    /// <exception cref="InvalidOperationException">もうつないであるとき。</exception>
    public void Attach(IHostWorkLink link, Func<CancellationToken, Task> afterWork)
    {
        ArgumentNullException.ThrowIfNull(link);
        ArgumentNullException.ThrowIfNull(afterWork);
        if (Interlocked.CompareExchange(ref _attached, new Attached(link, afterWork), null) is not null)
        {
            throw new InvalidOperationException("仮の上位は、もう上位との連携の窓口につないであります。");
        }
    }

    public Task SendAsync(HostReport report, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(report);
        Interlocked.Increment(ref _attempts);
        ThrowIfFailing();
        lock (_lock)
        {
            _received.Enqueue(report);
            while (_received.Count > Kept)
            {
                _received.Dequeue();
            }
        }

        return Task.CompletedTask;
    }

    public Task CheckAsync(CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _checks);
        ThrowIfFailing();
        return Task.CompletedTask;
    }

    /// <summary>上位の代わりに、搬送を頼む。</summary>
    /// <exception cref="InvalidOperationException">まだ窓口につないでいないとき。</exception>
    public Task<HostRequestAnswer> RequestTransportAsync(HostWorkTransportRequest request, CancellationToken cancellationToken) =>
        AskAsync(link => link.RequestTransportAsync(request, cancellationToken), cancellationToken);

    /// <summary>上位の代わりに、搬送の取りやめを頼む。</summary>
    /// <exception cref="InvalidOperationException">まだ窓口につないでいないとき。</exception>
    public Task<HostCancelResult> CancelAsync(HostCommandId command, CancellationToken cancellationToken) =>
        AskAsync(link => link.CancelAsync(command, cancellationToken), cancellationToken);

    /// <summary>上位の代わりに、ワークがシステムの外へ出たと知らせる。</summary>
    /// <exception cref="InvalidOperationException">まだ窓口につないでいないとき。</exception>
    public Task<HostTakenOutResult> ReportTakenOutAsync(WorkId work, CancellationToken cancellationToken) =>
        AskAsync(link => link.ReportTakenOutAsync(work, cancellationToken), cancellationToken);

    private async Task<T> AskAsync<T>(Func<IHostWorkLink, Task<T>> ask, CancellationToken cancellationToken)
    {
        var attached = Volatile.Read(ref _attached) ?? throw new InvalidOperationException("仮の上位を、まだ上位との連携の窓口につないでいません。");
        try
        {
            return await ask(attached.Link).ConfigureAwait(false);
        }
        finally
        {
            // 頼みが途中で切れても、受け付けた処理のイベントは届ける（HTTP の窓口と同じ）
            await attached.AfterWork(CancellationToken.None).ConfigureAwait(false);
        }
    }

    private void ThrowIfFailing()
    {
        if (Fail)
        {
            throw new IOException("仮の上位に、届かないことにしてあります。");
        }
    }

    private sealed record Attached(IHostWorkLink Link, Func<CancellationToken, Task> AfterWork);
}
