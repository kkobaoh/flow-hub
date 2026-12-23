using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.Works.Application;
using FlowHub.Works.Contracts;
using FlowHub.Works.Infrastructure;

namespace FlowHub.Works;

/// <summary>ワークの受け渡しの窓口（<see cref="WorkTransferService"/>）を作る入り口。</summary>
public static class WorkTransfers
{
    /// <summary>
    /// ワークの受け渡しの窓口を作る（出した許可はメモリーにだけ持つ。DB に残すワークの記録にも、DB に残さない記録にも使う）。
    /// </summary>
    /// <param name="ledger">ワークの記録（<see cref="InMemoryWorks.CreateLedger"/> か、<see cref="WorksDatabase.OpenLedgerAsync"/> で作ったもの）。</param>
    /// <param name="desk">受け渡しの窓口（Equipment。装置とローダーに許可を出し、完了を届ける）。</param>
    /// <param name="processing">装置に、加工をリクエストするポート。</param>
    /// <param name="externalCallTimeout">装置やローダーへ許可を送るときに待つ時間（省けば 10 秒）。</param>
    /// <exception cref="ArgumentException">ワークの管理が作ったワークの記録でないとき。</exception>
    public static WorkTransferService Create(
        IWorkLedger ledger, ITransferDesk desk, IWorkProcessingGateway processing, IDispatchingService dispatching, IEventPublisher publisher, TimeProvider timeProvider, TimeSpan? externalCallTimeout = null) =>
        CreateCore(ledger, desk, processing, dispatching, publisher, timeProvider, externalCallTimeout, hostRequester: null);

    private static WorkTransferService CreateCore(
        IWorkLedger ledger, ITransferDesk desk, IWorkProcessingGateway processing, IDispatchingService dispatching, IEventPublisher publisher, TimeProvider timeProvider, TimeSpan? externalCallTimeout, string? hostRequester)
    {
        ArgumentNullException.ThrowIfNull(desk);
        ArgumentNullException.ThrowIfNull(processing);
        ArgumentNullException.ThrowIfNull(dispatching);
        ArgumentNullException.ThrowIfNull(publisher);
        ArgumentNullException.ThrowIfNull(timeProvider);
        return ledger is WorkLedger own
            ? new WorkTransferService(own, desk, processing, dispatching, publisher, timeProvider) { ExternalCallTimeout = externalCallTimeout ?? TimeSpan.FromSeconds(10), HostRequester = hostRequester }
            : throw new ArgumentException("ワークの管理が作ったワークの記録を渡してください。", nameof(ledger));
    }

    /// <summary>
    /// ワークの受け渡しの窓口を作る。上位の頼みで運ぶ搬送（<paramref name="hostDirected"/> の要求元）の受け渡しも扱う
    /// （その搬送では、装置で降ろしたあとの加工のリクエストを出さず、装置の上のワークは加工中でも積ませる）。
    /// </summary>
    /// <exception cref="ArgumentException">ワークの管理が作ったワークの記録でないとき。</exception>
    public static WorkTransferService Create(
        IWorkLedger ledger, ITransferDesk desk, IWorkProcessingGateway processing, IDispatchingService dispatching, IEventPublisher publisher, TimeProvider timeProvider, HostDirectedTransports hostDirected, TimeSpan? externalCallTimeout = null)
    {
        ArgumentNullException.ThrowIfNull(hostDirected);
        return CreateCore(ledger, desk, processing, dispatching, publisher, timeProvider, externalCallTimeout, hostDirected.Requester);
    }
}
