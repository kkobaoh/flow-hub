using FlowHub.BuildingBlocks;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Consumables.Contracts;
using FlowHub.Consumables.Domain;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.Map.Contracts;

namespace FlowHub.Consumables.Application;

/// <summary>
/// 受け渡しの許可と完了。配車から頼まれた許可の中身を決めて窓口（<see cref="ITransferDesk"/>）へ出し、完了の知らせで所在を変えて配車に伝える。
/// </summary>
/// <remarks>
/// 装置のストッカーとの受け渡しはここで決め、プレートの受け渡しは <see cref="PlateLogistics"/>、ステーションとの受け渡しは <see cref="StationDesk"/> に任せる。
/// ロックの中では許可を決めて通信をためるだけにし、通信はロックを外してから送る。
/// </remarks>
internal sealed class TransferPermissions(ConsumablesState state, ConsumablesOutbound outbound, IDispatchingService dispatching, ITransferDesk transfers, StationDesk stationDesk, PlateLogistics plates)
{
    /// <summary>
    /// 配車から、搬送の許可を出してほしいと頼まれた。消耗品の搬送なら、装置やステーションに許可を出す。
    /// 装置で降ろすときは、空いているうち番号が一番小さいスロットを入れ先に決めて渡す。
    /// </summary>
    internal async Task OnTransferPermissionRequestedAsync(TransferPermissionRequested requested, CancellationToken cancellationToken)
    {
        if (requested.Requester != ConsumablesTransports.Requester)
        {
            return; // ほかのコンテキストが頼んだ搬送
        }

        // ロックの中では、状態を進めて出す許可を決めるだけにし、通信はロックを外してから行う
        var outbox = new List<OutboundCall>();
        var refused = await state.LockedAsync(
            () => state.HandledPermissionRequests.Add((requested.Transport, requested.Side))
                ? DecidePermission(requested, outbox)
                : null, // 同じ頼みが重なって届いた。許可（または断り）はもう決めてあるので、何もしない（基本の原則3）
            cancellationToken).ConfigureAwait(false);

        await outbound.SendAsync(outbox, CorrelationIds.Of("transport", requested.Transport), cancellationToken).ConfigureAwait(false);
        if (refused is not null)
        {
            await outbound.PublishAsync(refused, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 許可を断った搬送の、許可を判断し直す（画面から。ユーザーがストッカーを直したあと）。許可できれば装置へ出す。
    /// また断っても、画面の通知は重ねて出さず、結果で返す（docs/domain/consumables.md「許可を断ったあとの頼み直し」）。
    /// </summary>
    public async Task<PermissionRetryResult> RetryTransferPermissionAsync(TransportId transport, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(transport);
        var outbox = new List<OutboundCall>();
        var result = await state.LockedAsync(() =>
        {
            // 配車の状態は、ロックの中で読む（読んでから判断するまでに変わらないように。ロックの順は、消耗品の管理 → 配車）
            var readiness = state.Refused.ContainsKey(transport) ? dispatching.TransferReadinessOf(transport) : TransferReadiness.NotTransferring;
            switch (readiness)
            {
                case TransferReadiness.NotTransferring:
                    return PermissionRetryResult.NotRefused;
                case TransferReadiness.SystemStopped or TransferReadiness.Paused or TransferReadiness.Interrupted:
                    return PermissionRetryResult.NotNow(readiness); // 停止中・一時停止・中断中は、許可を出さない
                case TransferReadiness.Ready:
                    var again = DecidePermission(state.Refused[transport].Requested, outbox);
                    return again is null ? PermissionRetryResult.Granted : PermissionRetryResult.RefusedAgain(again.Reason, again.Consumables);
                default:
                    throw new InvalidOperationException($"知らない受け渡しの状態です：{readiness}");
            }
        }, cancellationToken).ConfigureAwait(false);

        await outbound.SendAsync(outbox, CorrelationIds.Of("transport", transport), cancellationToken).ConfigureAwait(false);
        return result;
    }

    /// <summary>受け渡しの許可を断ったまま、受け渡し待ちの搬送（搬送の番号の順）。</summary>
    public IReadOnlyList<RefusedTransfer> RefusedTransfers() => state.Locked(() =>
        state.Refused.Values.Select(r => r.Refusal).OrderBy(r => r.Transport.Value).ToArray());

    /// <summary>
    /// 受け渡しの許可を決める（ロックの中で呼ぶ）。許可するなら、出す許可を <paramref name="outbox"/> にためる。
    /// 断ったら、断ったことを覚え（頼み直せるように）、断った知らせを返す。許可したら、断ったことを忘れる。
    /// </summary>
    private TransferPermissionRefused? DecidePermission(TransferPermissionRequested requested, List<OutboundCall> outbox)
    {
        TransferPermissionRefused? refused = null;
        {
            var (device, station) = Endpoints.Parse(requested.Endpoint);
            if (requested.CargoRefs is [var placedRef] && PlacedPlateCargo.TryParse(placedRef, out var plateDevice, out var platePlace))
            {
                plates.GrantPlateRecoveryTransfer(requested, plateDevice, platePlace, outbox);
            }
            else if (requested.CargoRefs is [var only] && PlateCargo.TryParse(only, out var plate))
            {
                plates.GrantPlateTransfer(requested, plate, outbox);
            }
            else
            {
                var cargo = requested.CargoRefs.Select(value => new ConsumableId(value)).ToArray();
                if (device is { } deviceId)
                {
                    switch (SlotPlanner.Decide(state.Layout(deviceId), requested.Side, cargo, state.Ledger.Items, state.Pending.Values))
                    {
                        case SlotsDecided { Slots: var slots }:
                            state.Pending[requested.Transport] = new PendingTransfer(new TransferEnd.Stocker(deviceId, slots.ToDictionary(s => s.Consumable, s => s.Slot)), requested.Side, cargo);
                            outbox.Add(new OutboundCall(new DevicePartner(deviceId), ExternalCall.TransferPermission, ct => transfers.GrantAsync(ConsumablesTransports.Requester, TransferPartner.Device(deviceId), requested.Transport, requested.Side, new StockerTransferContents(slots), ct)));
                            break;
                        case SlotsRefused refusal:
                            // 許可を出さない（搬送は受け渡し待ちのまま止まる）
                            refused = new TransferPermissionRefused(
                                EventMetadata.CreateRoot(CorrelationIds.Of("transport", requested.Transport), state.Time), requested.Transport, deviceId, refusal.Reason, refusal.Consumables);
                            break;
                        default:
                            throw new InvalidOperationException("想定していないスロットの決め方の結果です。");
                    }
                }
                else
                {
                    stationDesk.GrantTransfer(requested, station!, requested.Side, cargo, plate: null, outbox);
                }
            }
        }

        if (refused is null)
        {
            state.Refused.Remove(requested.Transport);
        }
        else
        {
            state.Refused[requested.Transport] = (requested, new RefusedTransfer(refused.Transport, refused.Device, refused.Reason, refused.Consumables));
        }

        return refused;
    }

    /// <summary>
    /// 配車から、割り当てたあとの搬送を取りやめたと知らされた。受け渡しの途中で中断した搬送を取りやめたなら
    /// （装置やステーションが、どこまで出し入れしたかわからない）、受け渡しの許可を打ち切り、その消耗品を所在不明にする。
    /// 消耗品の搬送でなければ扱わない。
    /// </summary>
    internal async Task OnTransportCanceledAsync(TransportCanceled canceled, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(canceled);
        if (canceled.Requester != ConsumablesTransports.Requester)
        {
            return;
        }

        await state.LockedAsync(() => state.Refused.Remove(canceled.Transport), cancellationToken).ConfigureAwait(false); // 取りやめたので、もう頼み直せない
        if (canceled.CargoLost)
        {
            await AbandonTransferAsync(canceled.Transport, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 受け渡しの途中で中断した搬送を取りやめた（装置やステーションが、どこまで出し入れしたかわからない）。受け渡しの許可を打ち切り、
    /// その受け渡しの消耗品を所在不明にする。許可を出していない（断った、もう打ち切った）なら、何もしない。
    /// 取りやめの知らせを受けた消耗品の管理と搬送計画の、どちらが先に呼んでも同じ結果になる（購読の登録の順に頼らないため）。
    /// </summary>
    public async Task AbandonTransferAsync(TransportId transport, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(transport);
        var abandoned = await state.LockedAsync(() =>
        {
            state.Refused.Remove(transport);
            if (!state.Pending.Remove(transport, out var pending))
            {
                return false; // 許可を出していない（断った、など）か、もう打ち切った
            }

            foreach (var id in pending.Expected.Where(state.Ledger.Contains))
            {
                state.MarkLost(id);
            }

            plates.AbandonPlateTransfer(pending);
            plates.AbandonPlateRecoveryTransfer(pending);
            return true;
        }, cancellationToken).ConfigureAwait(false);

        if (abandoned)
        {
            await outbound.PublishStockChangedAsync(CorrelationIds.Of("transport", transport), cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 装置やステーションから、受け渡しの完了の通知が来た。通知の ID を正として所在を更新し、配車に伝える。
    /// </summary>
    /// <param name="transferred">出し入れした消耗品の ID。</param>
    public Task<TransferReport> ReportTransferCompletedAsync(
        TransportId transport, IReadOnlyList<ConsumableId> transferred, CancellationToken cancellationToken) =>
        ReportTransferCompletedAsync(transport, side: null, transferred, cancellationToken);

    /// <summary>
    /// 受け渡しの窓口（Equipment）から、受け渡しの完了が届いた（同じ完了は、届け直されることがある）。向きも見て、重なった知らせを捨てる
    /// （積み込みの完了が、降ろしの許可を出したあとに届け直されても、降ろしの完了としない）。
    /// </summary>
    /// <param name="side">完了した受け渡しの向き。null なら向きを確かめない。</param>
    public async Task<TransferReport> ReportTransferCompletedAsync(
        TransportId transport, TransferSide? side, IReadOnlyList<ConsumableId> transferred, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(transferred);

        var completed = await state.LockedAsync(() =>
        {
            if (!state.Pending.TryGetValue(transport, out var pending) || (side is { } reportedSide && pending.Side != reportedSide))
            {
                if (state.CompletedTransfers.Contains(transport))
                {
                    // 同じ知らせが重なって届いた（届け直された）。もう所在を更新してあるので、記録は変えない（配車へまだ伝えていなければ、下で伝え直す）
                    return (TransferReport?)null;
                }

                throw new InvalidOperationException($"搬送 {transport} には、{(side is null ? "" : $"{side} の")}受け渡しの許可を出していません。");
            }

            var unknown = transferred.Where(id => !state.Ledger.Contains(id)).ToArray();
            var known = transferred.Except(unknown).ToArray();

            // できる前に積んだプレートは、積んだものが中身（食い違いにはしない）
            var expected = pending.Plate is not null && pending.Side == TransferSide.Load && pending.Expected.Count == 0 ? transferred : pending.Expected;

            // 所在とプレートの記録を変えて、その場で1つの束で DB に残す。残せなければ、状態を戻して例外を返す。許可は出したままなので、
            // 同じ完了がもう一度届いたら、はじめから扱う（2026-12-10 に決定）。プレートの記録も、完了を受けた印より先に残す（R8 の #33。2026-12-21）
            state.SaveOrRollBack(() =>
            {
                foreach (var id in known)
                {
                    var location = pending.LocationAfter(transport, id);
                    state.Put(state.Ledger[id] with { Location = location });
                    state.NoteArrival(id, location);
                    if (pending.IsAtDevice)
                    {
                        state.Ledger.ForgetAfterDeviceTransfer(pending.Side, id);
                    }
                }

                plates.CompletePlateTransfer(pending, transferred);
                plates.CompletePlateRecoveryTransfer(pending);
                return known.Length;
            });

            // ステーションで降ろしたら、在庫が増えたので、また頼める（所在を残せたあとで）
            foreach (var id in known)
            {
                state.NoteStockArrivedAt(pending.LocationAfter(transport, id));
            }

            state.Pending.Remove(transport);
            state.CompletedTransfers.Add(transport);
            state.UnrelayedTransfers.Add(transport); // 配車へ伝えられたら消す
            return new TransferReport(
                Missing: expected.Except(transferred).ToArray(),
                Unexpected: transferred.Except(unknown).Except(expected).ToArray(),
                UnknownIds: unknown);
        }, cancellationToken).ConfigureAwait(false);

        if (completed is not { } report)
        {
            // 届け直された完了：配車へまだ伝えていなければ、伝え直す（記録は変えない）
            if (await state.LockedAsync(() => state.UnrelayedTransfers.Contains(transport), cancellationToken).ConfigureAwait(false))
            {
                await RelayAsync(transport, cancellationToken).ConfigureAwait(false);
            }

            return new TransferReport([], [], []);
        }

        try
        {
            await RelayAsync(transport, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            // 所在は変わったので、配車へ伝えられなくても、計画と画面には知らせる
            await outbound.PublishStockChangedAsync(CorrelationIds.Of("transport", transport), cancellationToken).ConfigureAwait(false);
            if (report.HasMismatch)
            {
                await outbound.PublishAsync(
                    new TransferMismatched(EventMetadata.CreateRoot(CorrelationIds.Of("transport", transport), state.Time), transport, report.Missing, report.Unexpected, report.UnknownIds),
                    cancellationToken).ConfigureAwait(false);
            }
        }

        return report;
    }

    /// <summary>
    /// 配車へ「受け渡しが済んだ」と伝える。伝えられたら、伝えていない印を消す。伝えられなければ、印を残したまま知らせて、例外をそのまま返す
    /// （受け渡しの窓口が同じ完了を届け直したら、伝え直す。R8 の #33。2026-12-21 にユーザーが決定）。
    /// </summary>
    private async Task RelayAsync(TransportId transport, CancellationToken cancellationToken)
    {
        try
        {
            await dispatching.ReportTransferCompletedAsync(transport, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is not OutOfMemoryException and not OperationCanceledException)
        {
            await outbound.PublishAsync(new TransferCompletionNotRelayed(EventMetadata.CreateRoot(CorrelationIds.Of("transport", transport), state.Time), transport, failure.Message), cancellationToken).ConfigureAwait(false);
            throw;
        }

        await state.LockedAsync(() => state.UnrelayedTransfers.Remove(transport), cancellationToken).ConfigureAwait(false);
    }
}
