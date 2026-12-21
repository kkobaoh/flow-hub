using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.Map.Contracts;
using FlowHub.Works.Contracts;

namespace FlowHub.WorkPlanning.Tests;

/// <summary>公開されたイベントを、出た順に覚える。</summary>
internal sealed class RecordingPublisher : IEventPublisher
{
    public List<IIntegrationEvent> Published { get; } = [];

    public Task PublishAsync<TEvent>(TEvent integrationEvent, CancellationToken cancellationToken)
        where TEvent : IIntegrationEvent
    {
        Published.Add(integrationEvent);
        return Task.CompletedTask;
    }
}

/// <summary>頼まれた搬送を覚える配車。距離は、載せていなければ 1000 mm、null なら行けない。</summary>
internal sealed class FakeDispatching : IDispatchingService
{
    private long _nextId = 1;
    private int _requests;

    public Dictionary<PanelId, int?> DistancesTo { get; } = [];

    public bool IsRunning { get; set; } = true;

    public bool FailRequests { get; set; }

    /// <summary>何本目の頼みから失敗するか（1 が最初。決めなければ、<see cref="FailRequests"/> だけで決まる）。</summary>
    public int FailFromRequest { get; set; } = int.MaxValue;

    /// <summary>距離を見積もる前に呼ぶ（選んでいる途中で、ワークや知らせが変わる場面を作る）。</summary>
    public Func<Task> BeforeEstimate { get; set; } = () => Task.CompletedTask;

    public List<(TransportId Id, TransportOrder Order)> Orders { get; } = [];

    /// <summary>1件ずつ頼まれた距離の数。</summary>
    public int SingleDistanceRequests { get; private set; }

    /// <summary>まとめて頼まれた距離の、頼みごとの件数。</summary>
    public List<int> DistanceBatches { get; } = [];

    public async Task<TravelDistance> EstimateDistanceAsync(DistanceStart from, PanelId destination, CancellationToken cancellationToken)
    {
        SingleDistanceRequests++;
        await BeforeEstimate();
        return DistanceTo(destination);
    }

    public async Task<IReadOnlyList<TravelDistance>> EstimateDistancesAsync(IReadOnlyList<DistanceRequest> requests, CancellationToken cancellationToken)
    {
        DistanceBatches.Add(requests.Count);
        await BeforeEstimate();
        return [.. requests.Select(r => DistanceTo(r.To))];
    }

    private TravelDistance DistanceTo(PanelId destination)
    {
        var distance = DistancesTo.TryGetValue(destination, out var known) ? known : 1000;
        return distance is { } mm ? TravelDistance.Of(mm) : TravelDistance.Unreachable;
    }

    public Task<TransportId> RequestTransportAsync(TransportOrder order, CancellationToken cancellationToken)
    {
        if (FailRequests || ++_requests >= FailFromRequest)
        {
            throw new IOException("配車に頼めません。");
        }

        var id = new TransportId(_nextId++);
        Orders.Add((id, order));
        return Task.FromResult(id);
    }

    public Task<AgvTransportRequestResult> RequestTransportFromAgvAsync(AgvTransportOrder order, CancellationToken cancellationToken) => throw new NotSupportedException();

    public List<TransportId> Canceled { get; } = [];

    /// <summary>取りやめを頼まれたときに返す結果（null なら、例外にする）。</summary>
    public TransportCancelResult? CancelResult { get; set; } = TransportCancelResult.Canceled;

    public Task<TransportCancelResult> CancelAsync(TransportId id, TransportCancelScope scope, CancellationToken cancellationToken)
    {
        Canceled.Add(id);
        return CancelResult is { } result ? Task.FromResult(result) : throw new IOException("取りやめを頼めません。");
    }

    public TransferReadiness TransferReadinessOf(TransportId id) => throw new NotSupportedException();

    /// <summary>受け渡しを終えた搬送（ワークの受け渡しが伝えてくる。運び終える場面で使う）。</summary>
    public List<TransportId> TransfersCompleted { get; } = [];

    public Task<TransferCompletionResult> ReportTransferCompletedAsync(TransportId id, CancellationToken cancellationToken)
    {
        TransfersCompleted.Add(id);
        return Task.FromResult(TransferCompletionResult.Accepted);
    }
}

/// <summary>
/// 受け渡しの許可をいつも受け取り、加工のリクエストをいつも受ける、装置とローダーの代わり（運び終える場面で使う）。
/// 受け取った許可と加工のリクエストのワークの ID を覚える（相手は、許可で伝えられた ID で完了を知らせる）。
/// </summary>
internal sealed class AcceptingPartners : ITransferDesk, IWorkProcessingGateway
{
    public List<(TransportId Transport, TransferSide Side, WorkId Work)> Grants { get; } = [];

    public List<WorkId> ProcessingRequests { get; } = [];

    public Task GrantAsync(string requester, TransferPartner partner, TransportId transport, TransferSide side, TransferContents contents, CancellationToken cancellationToken)
    {
        Grants.Add((transport, side, ((WorkTransferContents)contents).Work));
        return Task.CompletedTask;
    }

    public Task<TransferReportResult> ReportTransferCompletedAsync(TransportId transport, TransferSide side, TransferredItems transferred, CancellationToken cancellationToken) =>
        throw new NotSupportedException("テストは、完了をワークの受け渡しに直接渡します。");

    public Task<ProcessingAnswer> RequestProcessingAsync(DeviceSerialNumber device, WorkId work, DeviceDataName deviceData, CancellationToken cancellationToken)
    {
        ProcessingRequests.Add(work);
        return Task.FromResult(ProcessingAnswer.Accepted);
    }
}
