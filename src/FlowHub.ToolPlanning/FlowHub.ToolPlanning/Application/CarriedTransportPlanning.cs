using System.Globalization;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Consumables.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.ToolPlanning.Contracts;
using FlowHub.ToolPlanning.Domain;

namespace FlowHub.ToolPlanning.Application;

/// <summary>
/// 積み込んだあとに取りやめて、AGV に積んだまま止まっているものの搬送の計画（docs/domain/consumables.md「配車」）。
/// 行き先を決めるのは <see cref="CarriedPlanner"/> と <see cref="StationChooser"/>。プレートは <see cref="PlateTransportPlanning"/> に任せる。
/// </summary>
/// <remarks><see cref="ToolPlanningService"/> のロックの中で呼ぶ。</remarks>
internal sealed class CarriedTransportPlanning(
    TripBook trips,
    NeedClock clock,
    TransportRequests requests,
    PlateTransportPlanning plateTransports,
    IConsumablesStock stock,
    IPlateTransports plates,
    IDispatchingService dispatching)
{
    /// <summary>
    /// 積んだまま止まっている AGV のものの行き先を決める。届けられるものが装置で必要なら、不足の必要時刻が一番早い装置にだけ、
    /// 必要なものを届ける（残りがあれば、届けたあとに返す）。必要な装置がなければ、すぐにステーションへ返す。
    /// </summary>
    /// <param name="picking">ステーションに出す消耗品を頼んでいる途中の、届ける往復（もう手当てした不足として引く）。</param>
    public async Task PlanAsync(PlateCarrier plateCarrier, IReadOnlyCollection<Trip> picking, DateTimeOffset now, CancellationToken cancellationToken)
    {
        foreach (var loadedBy in trips.Held)
        {
            if (trips.HasCarriedTripFor(loadedBy))
            {
                continue; // 割り当て済みの要求がある
            }

            if (plates.TryGetPlateLoadedBy(loadedBy, out var plate))
            {
                await plateTransports.PlanHeldAsync(plateCarrier, loadedBy, plate, now, cancellationToken).ConfigureAwait(false);
                continue;
            }

            var carried = stock.GetCarried(loadedBy).Where(c => c.ReservedFor is NoDeviceTarget).ToArray();
            if (carried.Length == 0)
            {
                trips.ReleaseHeld(loadedBy);
                continue;
            }

            // 前の AGV のぶんの予約で変わるので、AGV ごとに写す
            var snapshot = stock.ReadPlanningSnapshot();
            var shortages = ConsumableNeeds.Shortages(snapshot, picking, clock, now);
            var decision = CarriedPlanner.Decide(carried, shortages, ConsumableNeeds.FreeSlots(snapshot, picking: []));
            if (decision is CarriedDecision.ReturnAll)
            {
                // 返す先の候補は、積んでいるものの種類をすべて扱うステーション（種類のわからないものは、候補を狭めない）。
                // そのうち、積んでいるものをいちばん多く出したステーション。同じ数なら AGV から近いほう。出したステーションが候補になければ、AGV から一番近いところ。
                // 運ぶのは積んでいる AGV なので、距離はその AGV で測る（消耗品の種類がわからなくても、キャリアの種類を推し量らない）
                var kinds = stock.KindsOf([.. carried.Select(c => c.Id)]).Distinct().ToArray();
                var handling = StationChooser.HandlingAll(kinds, snapshot.Stations, snapshot.StationsHandling);
                if (kinds.Length > 0 && handling.Count == 0)
                {
                    // 積んでいる種類（1種類でも）をすべて扱うステーションがないので、積んだまま待つ（2026-12-10 に推奨で決定）
                    await stock.NotifyTransportWaitingAsync([.. carried.Select(c => c.Id)], TransportWaitReason.NoStationForAllKinds, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                var station = await CarriedReturnStationAsync(
                    [.. carried.Select(c => snapshot.OriginOf(c.Id))],
                    handling,
                    snapshot,
                    DistanceStart.FromAgvHolding(loadedBy),
                    new DistanceCache(dispatching),
                    cancellationToken).ConfigureAwait(false);
                if (station is null)
                {
                    // 行けるステーションがないので、積んだまま待つ
                    await stock.NotifyTransportWaitingAsync([.. carried.Select(c => c.Id)], TransportWaitReason.ReturnStationUnreachable, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                if (await requests.RequestCarriedAsync(new CarriedTrip(loadedBy, carried.Select(c => c.Id).ToArray(), CarriedDestination.Return), snapshot.StationEndpoint(station.Station), now, cancellationToken).ConfigureAwait(false)
                    is not AgvTransportRequestResult.Requested { Transport: var returned })
                {
                    // どこで止まるかわからないと、配車が断った。積んだまま待つ（わかったら、次の判断で頼む）
                    await stock.NotifyTransportWaitingAsync([.. carried.Select(c => c.Id)], TransportWaitReason.HoldingAgvStopUnknown, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                await requests.DecidedAsync(
                    CorrelationIds.Of("transport", returned),
                    Text($"搬送 #{returned}：搬送 #{loadedBy} で積んだまま止まった {carried.Length}個を {station.Station} へ返す"),
                    station.Reason,
                    cancellationToken).ConfigureAwait(false);
                continue;
            }

            if (decision is not CarriedDecision.DeliverTo deliver)
            {
                throw new InvalidOperationException($"知らない行き先の決め方です（{decision}）。");
            }

            stock.ReserveForDelivery(deliver.Device, deliver.Picks);
            var trip = new CarriedTrip(loadedBy, deliver.Picks, new CarriedDestination.Deliver(deliver.Device, deliver.CargoRemains));
            if (await requests.RequestCarriedAsync(trip, snapshot.Devices.Single(d => d.Device == deliver.Device).Endpoint, deliver.NeededBy, cancellationToken).ConfigureAwait(false) is not AgvTransportRequestResult.Requested)
            {
                // どこで止まるかわからないと、配車が断った。届ける予約を戻して、積んだまま待つ（わかったら、次の判断で頼む）
                stock.ReleaseReservations(deliver.Picks);
                await stock.NotifyTransportWaitingAsync([.. carried.Select(c => c.Id)], TransportWaitReason.HoldingAgvStopUnknown, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>積んだまま止まった AGV のものを返すステーションを選ぶ（<see cref="StationChooser.ReturnCarriedTo"/>）。</summary>
    private static async Task<StationChoice?> CarriedReturnStationAsync(
        IReadOnlyCollection<ConsumableOrigin> origins, IReadOnlyList<StationSerialNumber> handling, PlanningSnapshot snapshot, DistanceStart from, DistanceCache distances, CancellationToken cancellationToken)
    {
        await distances.PrefetchAsync(from, handling.Select(station => snapshot.StationEndpoint(station).Panel), cancellationToken).ConfigureAwait(false);
        return StationChooser.ReturnCarriedTo(origins, handling, station => distances.Of(from, snapshot.StationEndpoint(station).Panel));
    }

    private static string Text(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}
