using System.Globalization;
using FlowHub.BuildingBlocks;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Consumables.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.ToolPlanning.Contracts;
using FlowHub.ToolPlanning.Domain;

namespace FlowHub.ToolPlanning.Application;

/// <summary>配車に出す頼み1件と、その前後にすること。</summary>
/// <param name="Order">配車への頼み。</param>
/// <param name="Note">受け付けられたら、番号と一緒に覚える。</param>
internal sealed record PlannedRequest(TransportOrder Order, Action<TransportId> Note)
{
    /// <summary>頼む前に付ける予約（なければ null）。</summary>
    public Action? Reserve { get; init; }

    /// <summary>予約するもの（頼めなかったら、予約を戻す）。</summary>
    public IReadOnlyList<ConsumableId> Reserved { get; init; } = [];

    /// <summary>そう選んだわけ（残さないなら null）。</summary>
    public RequestDecision? Decision { get; init; }
}

/// <summary>頼んだものと、そう選んだわけ（ログに出す）。</summary>
internal sealed record RequestDecision(string What, string Reason);

/// <summary>
/// 決めた搬送を、配車に頼む・取りやめる（計画の「実行する」ところ）。頼んだものは台帳（<see cref="TripBook"/>）に覚え、選んだわけを残す。
/// </summary>
/// <remarks>どれも、<see cref="ToolPlanningService"/> のロックの中で呼ぶ。</remarks>
internal sealed class TransportRequests(
    TripBook trips,
    IConsumablesLayout layout,
    IConsumablesStock stock,
    IDispatchingService dispatching,
    IEventPublisher publisher,
    TimeProvider timeProvider)
{
    /// <summary>消耗品をキャリアで運ぶ往復の頼み。</summary>
    public PlannedRequest RequestOf(Trip trip)
    {
        var deviceEnd = layout.DeviceEndpoint(trip.Device);
        var stationEnd = layout.StationEndpoint(trip.Station);
        var delivery = trip.Kind == TripKind.Delivery;
        var (source, destination) = delivery ? (stationEnd, deviceEnd) : (deviceEnd, stationEnd);
        return new PlannedRequest(
            new TransportOrder(
                ConsumablesTransports.Requester,
                trip.Cargo.Select(c => c.Value).ToArray(),
                source.Panel,
                source.Endpoint,
                destination.Panel,
                destination.Endpoint,
                trip.Load.Carriage.Carrier,
                trip.Priority,
                trip.NeededBy),
            id => trips.NoteRequested(id, trip))
        {
            Reserve = delivery ? () => stock.ReserveForDelivery(trip.Device, trip.Cargo) : () => stock.ReserveForRecovery(trip.Cargo),
            Reserved = trip.Cargo,
            Decision = new RequestDecision(Text($"{source.Endpoint} から {destination.Endpoint} へ {trip.Cargo.Count}個を{(delivery ? "届ける" : "回収する")}"), trip.Reason),
        };
    }

    /// <summary>
    /// 要求を、まとめて1回で出す。消耗品を予約してから、配車に頼む。配車は、全部を受け付けるか、どれも受け付けない。
    /// 配車に頼めなかったら（例外）、束の全部の予約を戻してから、例外をそのまま返す（ワークの搬送計画と同じ。次の判断で、また頼む）。
    /// </summary>
    public async Task RequestAsync(IReadOnlyList<PlannedRequest> requests, CancellationToken cancellationToken)
    {
        if (requests.Count == 0)
        {
            return;
        }

        IReadOnlyList<TransportId> ids;
        try
        {
            foreach (var request in requests)
            {
                request.Reserve?.Invoke();
            }

            ids = await dispatching.RequestTransportsAsync([.. requests.Select(r => r.Order)], cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // 予約を残せなかったか、配車が受け付けていない（受け付けたあとの割り当ての失敗は、配車が成功として返す）。
            // 予約を戻して（ステーションに出す ID を頼んだときに付けた予約も）、例外はそのまま返す（推奨で決定。2026-12-21）
            stock.ReleaseReservations([.. requests.SelectMany(r => r.Reserved)]);
            throw;
        }

        // 知らせを出す前に、受け付けられた番号を全部覚える
        foreach (var (request, id) in requests.Zip(ids))
        {
            request.Note(id);
        }

        foreach (var (request, id) in requests.Zip(ids))
        {
            if (request.Decision is { } decision)
            {
                await DecidedAsync(CorrelationIds.Of("transport", id), Text($"搬送 #{id}：{decision.What}"), decision.Reason, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <param name="cargoRefs">配車に渡す、運ぶものの参照。省略したら、消耗品の ID。プレートなら、プレートの参照。</param>
    /// <returns>配車が受け付けたか（受け付けたら、頼んだ往復として覚える）。断られたら、何も覚えない（呼ぶ側が、わけを知らせて待つ）。</returns>
    public async Task<AgvTransportRequestResult> RequestCarriedAsync(
        CarriedTrip trip, TransferEndpoint destination, DateTimeOffset neededBy, CancellationToken cancellationToken, IReadOnlyList<string>? cargoRefs = null)
    {
        var result = await dispatching.RequestTransportFromAgvAsync(
            new AgvTransportOrder(ConsumablesTransports.Requester, cargoRefs ?? trip.Cargo.Select(c => c.Value).ToArray(), trip.LoadedBy, destination.Panel, destination.Endpoint, TransportPriority.First, neededBy)
            {
                CargoRemains = trip.CargoRemains,
            },
            cancellationToken).ConfigureAwait(false);
        switch (result)
        {
            case AgvTransportRequestResult.Requested { Transport: var id }:
                trips.NoteRequested(id, trip);
                break;
            case AgvTransportRequestResult.Refused:
                break;
            default:
                throw new InvalidOperationException($"知らない、AGV 自身を搬送元にした搬送の頼みの結果です（{result}）。");
        }

        return result;
    }

    /// <summary>
    /// 割り当て前の搬送だけを取りやめる。取りやめたら true、もう割り当てていたら false（そのまま運ぶ）。
    /// 頼んだ搬送を配車が知らないのは、こちらの覚えの誤りなので例外にする。
    /// </summary>
    public async Task<bool> CancelBeforeAssignmentAsync(TransportId transport, CancellationToken cancellationToken) =>
        await dispatching.CancelAsync(transport, TransportCancelScope.BeforeAssignment, cancellationToken).ConfigureAwait(false) switch
        {
            TransportCancelResult.Canceled => true,
            TransportCancelResult.AlreadyAssigned => false,
            TransportCancelResult.UnknownTransport => throw new InvalidOperationException($"搬送 {transport} はありません。"),
            var other => throw new InvalidOperationException($"割り当て前だけの取りやめで、思わない結果です（{other}）。"),
        };

    /// <summary>割り当てたあとでも取りやめる（配車からの取りやめの知らせを受けて、後始末をする）。</summary>
    public Task CancelAtAnyStageAsync(TransportId transport, CancellationToken cancellationToken) =>
        dispatching.CancelAsync(transport, TransportCancelScope.AnyStage, cancellationToken);

    /// <summary>頼んだものと、そう選んだわけを残す（ログに出すだけ）。</summary>
    public Task DecidedAsync(string correlationId, string decision, string reason, CancellationToken cancellationToken) =>
        publisher.PublishAsync(new PlanningDecided(EventMetadata.CreateRoot(correlationId, timeProvider), decision, reason), cancellationToken);

    private static string Text(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}
