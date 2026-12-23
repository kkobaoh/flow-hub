using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Dispatching.Domain;
using FlowHub.Map.Contracts;
using FlowHub.Traffic.Contracts;

namespace FlowHub.Dispatching.Application;

/// <summary>
/// 充電の調整。充電ポートを探して向かわせ、なければ待たせて知らせる。空いた充電ポートを、待っている AGV に回す。
/// 充電に向かうか・戻すかの判断は <see cref="AgvCharging"/>、向かう充電ポートと探させる順は <see cref="ChargingPortSelector"/>（Domain）が持つ。
/// </summary>
/// <remarks>
/// ロックは持たない。配車の窓口（<see cref="DispatchingService"/>）のロックの中から呼ぶ。交通整理を呼ぶ（配車 → 交通整理の順）。
/// </remarks>
/// <param name="isSystemControlled">システムの判断で動かせる（運転状態がスタートで、AGV がオートか割り当て停止）か。</param>
internal sealed class ChargingCoordinator(
    AgvLedger agvs,
    ITrafficService traffic,
    IMapReader mapReader,
    DispatchingNotices notices,
    Func<AgvSerialNumber, bool> isSystemControlled)
{
    /// <summary>
    /// 一番近い、空いている充電ポートへ向かわせる。なければ待たせて知らせる。
    /// </summary>
    /// <remarks>マニュアル、ロック、切り離しの AGV と、停止中は動かさず、探している状態のまま待つ（オートか割り当て停止に戻したら、スタートしたら探す）。</remarks>
    public async Task SeekPortAsync(AgvSerialNumber id, CancellationToken cancellationToken)
    {
        if (!isSystemControlled(id))
        {
            return;
        }

        var charging = agvs.Get(id).Charging;
        var alreadyWaiting = charging.State == ChargingState.WaitingForPort; // 待っているあいだに探し直しても、また知らせることはしない
        var ports = DispatchingQueries.CurrentMap(mapReader).Panels.Where(p => p.HasChargingPin).Select(p => p.Id);
        var correlationId = CorrelationIds.Of("charge", id);

        // ほかの AGV が予約している、または向かっている充電ポートは、使っているものとみなす
        bool IsTaken(PanelId port) => traffic.IsReservedByOther(port, id) || agvs.IsPortTargetedByOther(id, port);

        if (ChargingPortSelector.Choose(ports, IsTaken, port => DispatchingQueries.CostOf(traffic.EstimateMoveCost(id, port))) is not { } chosen)
        {
            await WaitForPortAsync(charging, id, alreadyWaiting, correlationId, cancellationToken).ConfigureAwait(false);
            return;
        }

        charging.GoTo(chosen);
        var result = await traffic.MoveAgvAsync(id, chosen, MoveDeadline.None, correlationId, cancellationToken).ConfigureAwait(false); // 搬送のない移動
        switch (result)
        {
            case MoveResult.Started:
            case MoveResult.AlreadyThere:
                break;
            case MoveResult.Waiting:
                await notices.PublishAsync(correlationId, m => new MoveBlocked(m, id, chosen), cancellationToken).ConfigureAwait(false);
                break;
            case MoveResult.NoRoute:
                // 交通整理が受け付けなかった（向かっていない）。行ける充電ポートがないときと同じく、待たせて知らせる
                charging.OnRouteDiscarded();
                await WaitForPortAsync(charging, id, alreadyWaiting, correlationId, cancellationToken).ConfigureAwait(false);
                break;
            case MoveResult.NotSystemControlled:
                // マニュアルなどに切り替わった（入れ違い）。向かっていないので「充電ポートを探す」に戻し（また動かせるようになったら探す）、わけを残す
                charging.OnRouteDiscarded();
                await notices.PublishAsync(correlationId, m => new AgvMoveRefused(m, id, chosen, traffic.GetAgv(id).Control), cancellationToken).ConfigureAwait(false);
                break;
            default:
                throw new InvalidOperationException($"知らない移動の結果です：{result}");
        }
    }

    /// <summary>行ける充電ポートがないので、その場で待たせ（充電ポートが空いたら、また探す）、待ちはじめに1回だけ知らせる。</summary>
    private async Task WaitForPortAsync(AgvCharging charging, AgvSerialNumber id, bool alreadyWaiting, string correlationId, CancellationToken cancellationToken)
    {
        charging.WaitForPort();
        if (!alreadyWaiting)
        {
            await notices.PublishAsync(correlationId, m => new NoChargingPortAvailable(m, id), cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>その AGV が充電ポートを探しているか待っているなら、探させる（動かせるようになったとき）。</summary>
    public async Task SeekPortIfLookingAsync(AgvSerialNumber id, CancellationToken cancellationToken)
    {
        if (agvs.Get(id).Charging.IsLookingForPort)
        {
            await SeekPortAsync(id, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>充電ポートを探しているか待っている AGV のすべてに、登録した順に探させる（スタートにしたとき）。</summary>
    public async Task SeekPortsForAllLookingAsync(CancellationToken cancellationToken)
    {
        foreach (var agv in agvs.All.ToArray())
        {
            if (agv.Charging.IsLookingForPort)
            {
                await SeekPortAsync(agv.Id, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// 充電ポートが空いた。行ける充電ポートがなくて待っている AGV に、もう一度探させる（順は <see cref="ChargingPortSelector.OrderWaiting"/>）。
    /// 停止中は、探す処理が向かわせない（スタートしたときに探させる）。
    /// </summary>
    public async Task OnPortReleasedAsync(PanelId released, CancellationToken cancellationToken)
    {
        var waiting = ChargingPortSelector.OrderWaiting(agvs.All, id => traffic.EstimateMoveCost(id, released).DurationOrMax);
        foreach (var id in waiting)
        {
            await SeekPortAsync(id, cancellationToken).ConfigureAwait(false);
        }
    }
}
