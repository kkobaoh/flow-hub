using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Dispatching.Domain;
using FlowHub.Map.Contracts;
using FlowHub.Traffic.Contracts;

namespace FlowHub.Dispatching.Application;

/// <summary>
/// 寄せておく頼みの調整（docs/domain/host-link.md「コネクテッドの中身」の「先回り」）。空の AGV を1台、受け渡しパネルの手前のパネルへ寄せ、
/// 寄せた AGV を使えなくなったら（搬送を割り当てた、充電が要る、異常、オートでなくなった、運転が停止、寄せた先にいなくなった）、頼んだ側へ知らせる。
/// 寄せる先と寄せる AGV の選び方は <see cref="AgvApproachRules"/>（Domain）が持つ。
/// </summary>
/// <remarks>
/// <para>ロックは持たない。配車の窓口（<see cref="DispatchingService"/>）のロックの中から呼ぶ。交通整理を呼ぶ（配車 → 交通整理の順）。</para>
/// <para>
/// 寄せた AGV は、搬送の割り当ての候補のまま（寄せている途中でも）。交通整理には「搬送がある」と知らせないので、通り道を塞いだら、交通整理が待機パネルへどかす。
/// どかしたことは配車に知らせが来ないので、次に寄せておく頼みを見直すとき（割り当てのやり直し、見積もり、頼み、取りやめ）に、寄せた先にいないことで気づく。
/// </para>
/// </remarks>
/// <param name="isRunning">システムの運転状態がスタートか。</param>
internal sealed class ApproachCoordinator(
    AgvLedger agvs,
    ITrafficService traffic,
    IMapReader mapReader,
    DispatchingNotices notices,
    Func<bool> isRunning)
{
    private readonly AgvApproachBook _book = new();

    /// <summary>その AGV を寄せている途中か（寄せ終えた AGV は、ふつうの待機中なので、含めない）。走っていても、搬送の割り当ての候補にする。</summary>
    public bool IsOnTheWay(AgvSerialNumber agv) => _book.OfAgv(agv) is { Arrived: false };

    /// <summary>いま頼めば寄せる AGV が、寄せる先まで動く時間を見積もる。</summary>
    public async Task<ApproachEstimate> EstimateAsync(ApproachOrder order, CancellationToken cancellationToken)
    {
        await EndLostAsync(cancellationToken).ConfigureAwait(false);
        return Decide(order) switch
        {
            Decision.Refuse { Reason: var reason } => new ApproachUnavailable(reason),
            Decision.Go { Choice.Cost: var cost } => new ApproachTravelTime(cost),
            var unknown => throw new InvalidOperationException($"知らない、寄せるかの判断です（{unknown}）。"),
        };
    }

    /// <summary>空の AGV を1台寄せる。同じ要求元の、同じパネルへの頼みが続いていれば、その寄せを答える。</summary>
    public async Task<ApproachRequestResult> RequestAsync(ApproachOrder order, CancellationToken cancellationToken)
    {
        await EndLostAsync(cancellationToken).ConfigureAwait(false);
        if (_book.Find(order) is { } going)
        {
            return new ApproachStarted(going.Id, going.Agv, going.Spot, $"もう {going.Agv} を {going.Spot} へ寄せています。");
        }

        switch (Decide(order))
        {
            case Decision.Refuse { Reason: var reason, Why: var why }:
                return new ApproachNotStarted(reason, why);
            case Decision.Go { Choice: var choice }:
                var spot = choice.Spot;
                var approach = _book.Start(order, choice.Agv, spot);
                if (spot == order.Near)
                {
                    // もう受け渡しパネルにいる AGV は、動かさない（寄せ終えたものとして覚える）
                    approach.OnArrived(spot);
                    return new ApproachStarted(approach.Id, choice.Agv, spot, choice.Why);
                }

                var correlationId = CorrelationIds.Of("approach", approach.Id);
                var result = await traffic.MoveAgvAsync(choice.Agv, spot, MoveDeadline.None, correlationId, cancellationToken).ConfigureAwait(false); // 搬送のない移動
                switch (result)
                {
                    case MoveResult.Started:
                        break;
                    case MoveResult.AlreadyThere:
                        approach.OnArrived(spot);
                        break;
                    case MoveResult.Waiting:
                        await notices.PublishAsync(correlationId, m => new MoveBlocked(m, choice.Agv, spot), cancellationToken).ConfigureAwait(false);
                        break;
                    case MoveResult.NoRoute:
                        // 交通整理が受け付けなかった（向かっていない）。寄せない
                        _book.End(approach.Id);
                        return new ApproachNotStarted(ApproachRefusal.NoFreeAgv, $"{choice.Agv} を {spot} へ寄せようとしましたが、経路がありませんでした。");
                    case MoveResult.NotSystemControlled:
                        // マニュアルなどに切り替わった（入れ違い）。寄せず、わけを残す
                        _book.End(approach.Id);
                        var control = traffic.GetAgv(choice.Agv).Control;
                        await notices.PublishAsync(correlationId, m => new AgvMoveRefused(m, choice.Agv, spot, control), cancellationToken).ConfigureAwait(false);
                        return new ApproachNotStarted(ApproachRefusal.NoFreeAgv, $"{choice.Agv} は {control} に切り替わったので、システムの判断では動かせないため、寄せませんでした。");
                    default:
                        throw new InvalidOperationException($"知らない移動の結果です：{result}");
                }

                return new ApproachStarted(approach.Id, choice.Agv, spot, choice.Why);
            case var unknown:
                throw new InvalidOperationException($"知らない、寄せるかの判断です（{unknown}）。");
        }
    }

    /// <summary>頼んだ側が取りやめた。寄せている途中なら AGV を止める。知らせは出さない。</summary>
    public async Task<ApproachCancelResult> CancelAsync(ApproachId id, CancellationToken cancellationToken)
    {
        await EndLostAsync(cancellationToken).ConfigureAwait(false);
        if (!_book.TryGet(id, out var approach))
        {
            return ApproachCancelResult.AlreadyEnded;
        }

        _book.End(id);
        await StopIfOnTheWayAsync(approach, cancellationToken).ConfigureAwait(false);
        return ApproachCancelResult.Canceled;
    }

    /// <summary>AGV がパネルに着いた。寄せる先なら、寄せ終えた（寄せは続く）。</summary>
    public void OnArrived(AgvSerialNumber agv, PanelId panel) => _book.OfAgv(agv)?.OnArrived(panel);

    /// <summary>
    /// その AGV の寄せを、配車の側のわけで終えて、頼んだ側へ知らせる（寄せていなければ、何もしない）。
    /// </summary>
    /// <param name="stop">寄せている途中なら、AGV を止めるか（行き先をほかが決め直すとき、交通整理がもう行き先を捨てたときは、止めない）。</param>
    public async Task EndForAgvAsync(AgvSerialNumber agv, ApproachEndReason reason, bool stop, CancellationToken cancellationToken)
    {
        if (_book.OfAgv(agv) is not { } approach)
        {
            return;
        }

        await EndAsync(approach, reason, cancellationToken).ConfigureAwait(false);
        if (stop)
        {
            await StopIfOnTheWayAsync(approach, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>すべての寄せを終えて、頼んだ側へ知らせる（運転状態を停止にしたとき。AGV は、停止の決まりで止める）。</summary>
    public async Task EndAllAsync(ApproachEndReason reason, CancellationToken cancellationToken)
    {
        foreach (var approach in _book.All)
        {
            await EndAsync(approach, reason, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 知らせが来ないまま、寄せた AGV を使えなくなった頼みを終える：登録から外した AGV と、寄せ終えたのに寄せた先にいない AGV
    /// （通り道を塞いだので、交通整理が待機パネルへどかした、など）。
    /// </summary>
    public async Task EndLostAsync(CancellationToken cancellationToken)
    {
        foreach (var approach in _book.All)
        {
            if (!agvs.TryGet(approach.Agv, out _))
            {
                await EndAsync(approach, ApproachEndReason.AgvUnavailable, cancellationToken).ConfigureAwait(false);
            }
            else if (approach.Arrived && !(traffic.GetAgv(approach.Agv).StopsAt is KnownAgvPosition stopsAt && stopsAt.Panel == approach.Spot))
            {
                await EndAsync(approach, ApproachEndReason.Displaced, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private async Task EndAsync(AgvApproach approach, ApproachEndReason reason, CancellationToken cancellationToken)
    {
        _book.End(approach.Id);
        await notices.PublishAsync(
            CorrelationIds.Of("approach", approach.Id),
            m => new ApproachEnded(m, approach.Id, approach.Order.Requester, approach.Agv, reason),
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>寄せている途中なら、AGV を止める（渡した区間を走り終えたところで止まる）。システムが動かせない AGV は、交通整理がもう行き先を捨てている。</summary>
    private async Task StopIfOnTheWayAsync(AgvApproach approach, CancellationToken cancellationToken)
    {
        if (!approach.Arrived && agvs.TryGet(approach.Agv, out _) && traffic.GetAgv(approach.Agv).Control is ControlStatus.Auto or ControlStatus.AssignmentPaused)
        {
            await traffic.StopAgvAsync(approach.Agv, CorrelationIds.Of("approach", approach.Id), cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>寄せるか、寄せないか（今の様子を交通整理に聞いて、選び方は Domain に任せる）。</summary>
    private Decision Decide(ApproachOrder order)
    {
        ArgumentNullException.ThrowIfNull(order);
        if (!isRunning())
        {
            return new Decision.Refuse(ApproachRefusal.OperationStopped, "運転状態が停止のあいだは、寄せません。");
        }

        if (mapReader.Current is not PublishedMap { Snapshot: var map } || AgvApproachRules.SpotOf(map, order.Near) is not { } spot)
        {
            return new Decision.Refuse(ApproachRefusal.NoSpot, $"{order.Near} の手前のパネルを選べません（受け渡しパネルでないか、隣り合う通常パネルがありません）。");
        }

        var candidates = agvs.All.Select(agv => agv.CandidateFrom(traffic.GetAgv(agv.Id))).OfType<AgvCandidate>();
        return AgvApproachRules.Choose(order.Carrier, candidates, _book.Agvs, order.Near, spot, agv => DispatchingQueries.CostOf(traffic.EstimateMoveCost(agv.Id, spot))) switch
        {
            AgvApproachChoice.Chosen chosen => new Decision.Go(chosen),
            AgvApproachChoice.None { Why: var why } => new Decision.Refuse(ApproachRefusal.NoFreeAgv, why),
            var unknown => throw new InvalidOperationException($"知らない、寄せる AGV の選び方の結果です（{unknown}）。"),
        };
    }

    private abstract record Decision
    {
        public sealed record Refuse(ApproachRefusal Reason, string Why) : Decision;

        public sealed record Go(AgvApproachChoice.Chosen Choice) : Decision;
    }
}
