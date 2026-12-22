using FlowHub.Consumables.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.ToolPlanning.Contracts;
using FlowHub.ToolPlanning.Domain;

namespace FlowHub.ToolPlanning.Application;

/// <summary>
/// 出した消耗品の搬送の要求の取りやめ：割り当て前のものを出し直すため、要らなくなったため、人が記録を変えるため。
/// 要らなくなったかを決めるのは <see cref="UnneededRequests"/>。
/// </summary>
/// <remarks>どれも、<see cref="ToolPlanningService"/> のロックの中で呼ぶ。</remarks>
internal sealed class RequestCleanup(TripBook trips, TransportRequests requests, IConsumablesStock stock)
{
    /// <summary>
    /// 割り当て前の要求を取りやめ、予約を解く（ステーションが ID を返した届ける要求は除く）。割り当てたあとのものは、そのまま運ぶ（まるごと要らなくなったものは、別に取りやめる）。
    /// </summary>
    public async Task CancelWaitingAsync(CancellationToken cancellationToken)
    {
        // ステーションが ID を返した届ける要求は、出し直さない（同じ不足で、ステーションへ何度も頼まないため。基本の原則3）。
        // 要らなくなったときだけ、CancelUnneededAsync で取りやめる
        foreach (var (id, trip) in trips.Requests.Where(r => r.Trip.Kind != TripKind.Delivery))
        {
            if (await requests.CancelBeforeAssignmentAsync(id, cancellationToken).ConfigureAwait(false))
            {
                stock.ReleaseReservations(trip.Cargo);
                trips.ForgetRequest(id);
            }
        }

        foreach (var (id, carried) in trips.CarriedTrips)
        {
            if (await requests.CancelBeforeAssignmentAsync(id, cancellationToken).ConfigureAwait(false))
            {
                stock.ReleaseReservations(carried.Cargo);
                trips.ForgetCarriedTrip(id);
            }
        }
    }

    /// <summary>
    /// 割り当て済みの要求が、まるごと要らなくなっていたら取りやめる（取りやめの知らせを受けて、予約を解いて判断をやり直す）。
    /// 届ける要求は、運んでいるどの品種も、その装置で不足していないとき（その要求のぶんは数えずに判断する）。
    /// 回収する要求は、運んでいるどの消耗品も回収が要らなくなったとき。積み込んだあとの回収は、ステーションへ運んでいる途中なので取りやめない。
    /// </summary>
    public async Task CancelUnneededAsync(CancellationToken cancellationToken)
    {
        foreach (var (id, trip) in trips.Requests)
        {
            // 積み込んだあとの回収と、装置で降ろし終えた届ける要求は、取りやめない（UnneededRequests.Check）
            if (!IsUnneeded(trip.Kind, trip.Device, trip.Cargo, checkStage: true))
            {
                continue;
            }

            // 割り当て前（出し直さずに残した届ける要求）なら、取りやめの知らせは来ないので、ここで予約を解いて忘れる
            if (await requests.CancelBeforeAssignmentAsync(id, cancellationToken).ConfigureAwait(false))
            {
                stock.ReleaseReservations(trip.Cargo);
                trips.ForgetRequest(id);
            }
            else
            {
                await requests.CancelAtAnyStageAsync(id, cancellationToken).ConfigureAwait(false);
            }
        }

        foreach (var (id, carried) in trips.CarriedTrips)
        {
            if (carried.Destination is CarriedDestination.Deliver { Device: var device } && IsUnneeded(TripKind.Delivery, device, carried.Cargo, checkStage: false))
            {
                await requests.CancelAtAnyStageAsync(id, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// 消耗品が入っている要求を、割り当て前なら取りやめて予約を解く。
    /// </summary>
    /// <returns>入っている要求がないか、取りやめたら true。割り当て済みなら false。</returns>
    public async Task<bool> CancelRequestContainingAsync(ConsumableId id, CancellationToken cancellationToken)
    {
        if (trips.RequestContaining(id) is not { } request)
        {
            return true;
        }

        if (!await requests.CancelBeforeAssignmentAsync(request.Transport, cancellationToken).ConfigureAwait(false))
        {
            return false;
        }

        stock.ReleaseReservations(request.Trip.Cargo);
        trips.ForgetRequest(request.Transport);
        return true;
    }

    /// <summary>
    /// その要求が、まるごと要らなくなったか（<see cref="UnneededRequests"/>）。判断に要る様子（その要求のぶんの予約を外した判断と、運ぶものの所在と品種）は、
    /// 消耗品の管理から1回で写す（予約を解いて付け直すあいだに、予約のない在庫がほかから見えないように）。
    /// </summary>
    /// <param name="checkStage">積み込んだあとの回収と、降ろし終えた届ける要求を、取りやめないものとするか（<see cref="UnneededRequests.Check"/>）。</param>
    private bool IsUnneeded(TripKind kind, DeviceSerialNumber device, IReadOnlyList<ConsumableId> cargo, bool checkStage)
    {
        var view = stock.EvaluateWithoutRequest(device, cargo);
        RequestCargoState StateOf(ConsumableId id) => view.Cargo.First(c => c.Id == id);
        if (checkStage && UnneededRequests.Check(kind, cargo, id => StateOf(id).Location) != RequestCheck.Evaluate)
        {
            return false;
        }

        return !UnneededRequests.IsStillNeeded(kind, cargo, view.Needs, id => StateOf(id).Variety);
    }
}
