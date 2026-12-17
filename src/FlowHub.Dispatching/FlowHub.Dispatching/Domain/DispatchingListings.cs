using FlowHub.Dispatching.Contracts;
using FlowHub.Traffic.Contracts;

namespace FlowHub.Dispatching.Domain;

/// <summary>
/// 画面などへ出す一覧（AGV ごとの割り当て、搬送の一覧）と、受け渡しの許可を出してよいかを、台帳と待ち行列から作る。副作用のない計算。
/// </summary>
internal static class DispatchingListings
{
    /// <summary>AGV に割り当てている搬送（中断したものも含む）を、AGV の ID の順に返す。</summary>
    public static IReadOnlyList<AgvAssignment> Assignments(AgvLedger agvs)
    {
        ArgumentNullException.ThrowIfNull(agvs);
        return [.. agvs.Assigned
            .OrderBy(agv => agv.Id.Value, StringComparer.Ordinal)
            .Select(agv => AssignmentOf(agv.Id, agv.Active!))];
    }

    /// <summary>
    /// 搬送の一覧（割り当て待ちのものと、AGV に割り当てているもの。中断したものも含む）を、搬送の番号の順に返す。
    /// 終わった搬送と、取りやめた搬送は出さない。
    /// </summary>
    public static IReadOnlyList<TransportListing> Transports(AgvLedger agvs, IEnumerable<Transport> waiting)
    {
        ArgumentNullException.ThrowIfNull(agvs);
        ArgumentNullException.ThrowIfNull(waiting);
        var assigned = agvs.Assigned.Select(agv => ListingOf(agv.Active!, AssignmentOf(agv.Id, agv.Active!)));
        var queued = waiting.Select(transport => ListingOf(transport, null));
        return [.. assigned.Concat(queued).OrderBy(listing => listing.Transport.Value)];
    }

    /// <summary>
    /// まだ終わっていない搬送（割り当て待ちも、割り当てたあとも、中断したものも）のどれかが、その受け渡しの相手を搬送元か搬送先にしているか。
    /// </summary>
    public static bool AnyWith(IEnumerable<TransportListing> transports, string endpoint)
    {
        ArgumentNullException.ThrowIfNull(transports);
        ArgumentNullException.ThrowIfNull(endpoint);
        return transports.Any(t => t.DestinationEndpoint == endpoint || t.Source is SourceTransferPoint { Endpoint: var source } && source == endpoint);
    }

    /// <summary>その搬送の受け渡しの許可を、いま出してよいか。AGV に割り当てていなければ、受け渡しの段階ではない。</summary>
    /// <param name="running">運転状態がスタートか。</param>
    public static TransferReadiness ReadinessOf(AgvLedger agvs, TransportId transport, bool running)
    {
        ArgumentNullException.ThrowIfNull(agvs);
        if (agvs.HolderOf(transport) is not { Active: { } active } holder)
        {
            return TransferReadiness.NotTransferring;
        }

        var assignment = AssignmentOf(holder.Id, active);
        return TransferReadinessRule.Of(running, new AssignedTo(assignment.Agv, assignment.Stage, assignment.Paused));
    }

    /// <summary>AGV に割り当てている搬送の、画面への形。</summary>
    /// <exception cref="InvalidOperationException">割り当て済みの段階でないとき。</exception>
    public static AgvAssignment AssignmentOf(AgvSerialNumber agv, Transport transport)
    {
        ArgumentNullException.ThrowIfNull(transport);
        var request = transport.Request;
        var stage = transport.Stage switch
        {
            TransportStage.MovingToSource => AssignedTransportStage.MovingToSource,
            TransportStage.LoweringAtSource => AssignedTransportStage.LoweringAtSource,
            TransportStage.TransferringAtSource => AssignedTransportStage.TransferringAtSource,
            TransportStage.RaisingAtSource => AssignedTransportStage.RaisingAtSource,
            TransportStage.MovingToDestination => AssignedTransportStage.MovingToDestination,
            TransportStage.LoweringAtDestination => AssignedTransportStage.LoweringAtDestination,
            TransportStage.TransferringAtDestination => AssignedTransportStage.TransferringAtDestination,
            TransportStage.RaisingAtDestination => AssignedTransportStage.RaisingAtDestination,
            TransportStage.Interrupted when transport.InterruptedDuringTransfer => AssignedTransportStage.InterruptedDuringTransfer,
            TransportStage.Interrupted => AssignedTransportStage.Interrupted,
            TransportStage.RaisingForRetry => AssignedTransportStage.RaisingForRetry,
            _ => throw new InvalidOperationException($"搬送 {transport.Id} は割り当て済みの段階ではありません（{transport.Stage}）。"),
        };
        return new AgvAssignment(agv, transport.Id, SourceOf(request), request.Destination.Panel, request.Destination.Endpoint, stage, transport.IsPaused);
    }

    private static TransportListing ListingOf(Transport transport, AgvAssignment? assignment)
    {
        var request = transport.Request;
        TransportProgress progress = assignment is null ? new WaitingForAgv() : new AssignedTo(assignment.Agv, assignment.Stage, assignment.Paused);
        return new TransportListing(transport.Id, request.Requester, [.. request.CargoRefs], SourceOf(request), request.Destination.Panel, request.Destination.Endpoint, request.NeededBy, progress);
    }

    /// <summary>搬送元（受け渡しをする場所か、ものを積んだまま止まっている AGV 自身）。</summary>
    private static AssignmentSource SourceOf(TransportRequest request) =>
        request.FromAgv is { } holder ? new SourceAgv(holder) : new SourceTransferPoint(request.Source.Panel, request.Source.Endpoint);
}
