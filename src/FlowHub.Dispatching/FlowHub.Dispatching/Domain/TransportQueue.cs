using System.Diagnostics.CodeAnalysis;
using FlowHub.Map;
using FlowHub.Map.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Traffic;
using FlowHub.Traffic.Contracts;

namespace FlowHub.Dispatching.Domain;

/// <summary>
/// 割り当てた搬送と、そのときに頼むこと。
/// </summary>
/// <param name="Released">急ぎの搬送へ付け替えたときに、AGV を外して割り当て待ちに戻した搬送。付け替えでなければ null。</param>
internal sealed record Assignment(Transport Transport, IReadOnlyList<TransportAction> Actions, Transport? Released = null);

/// <summary>
/// 頼まれた搬送の置き場と、割り当て待ちの搬送の待ち行列。優先度の順、同じなら必要時刻が早い順、それも同じなら頼まれた順に並べる。
/// </summary>
/// <remarks>
/// 搬送は、この置き場の1か所にだけ持つ（R7。2026-12-21）。割り当て待ちかどうかは、搬送の段階（<see cref="TransportStage.Waiting"/>）で決まる。
/// 終わった搬送も、忘れる（<see cref="Forget"/>）までは持つ。
/// </remarks>
/// <param name="nextId">次に付ける搬送の番号（再起動のあとも続きから数えるため、保存しておいた番号を渡す）。</param>
internal sealed class TransportQueue(long nextId = 1)
{
    /// <summary>同じ搬送元の受け渡しパネルへ、同時に向かわせる（受け渡し中を含む）AGV の台数の上限。受け渡し中の1台と、次の1台。</summary>
    public const int MaxAgvsPerSource = 2;

    /// <summary>
    /// 同じ搬送先の受け渡しパネルへ、同時に運ぶ AGV の台数の上限。積みに行くあいだも数えるので、搬送元の上限より多くする。
    /// </summary>
    public const int MaxAgvsPerDestination = 4;

    private readonly Dictionary<TransportId, Transport> _transports = [];
    private long _nextId = nextId >= 1 ? nextId : throw new ArgumentOutOfRangeException(nameof(nextId), nextId, "搬送の番号は 1 以上です。");

    /// <summary>次に付ける搬送の番号（付けたら、保存場所へ残すため）。</summary>
    public long NextId => _nextId;

    /// <summary>置き場にある搬送（終わったものも、忘れるまでは含む）。</summary>
    public IReadOnlyCollection<Transport> All => _transports.Values;

    /// <summary>番号から搬送を探す。</summary>
    public bool TryGet(TransportId id, [NotNullWhen(true)] out Transport? transport) => _transports.TryGetValue(id, out transport);

    /// <summary>終わった搬送を忘れる（知らない搬送として扱うようになる）。</summary>
    public void Forget(TransportId id) => _transports.Remove(id);

    /// <summary>割り当て待ちの搬送（並べた順）。</summary>
    public IReadOnlyList<Transport> Waiting =>
        _transports.Values
            .Where(t => t.Stage == TransportStage.Waiting)
            .OrderBy(t => t.Request.Priority, TransportPriorityOrder.Comparer)
            .ThenBy(t => t.Request.NeededBy)
            .ThenBy(t => t.Id.Value)
            .ToArray();

    /// <summary>
    /// 搬送を頼まれた。番号を付けて待ち行列に入れる。
    /// </summary>
    /// <param name="requestedAt">頼まれた時刻（割り当てまでの時間を測るもと）。</param>
    public Transport Add(TransportRequest request, DateTimeOffset requestedAt)
    {
        ArgumentNullException.ThrowIfNull(request);

        var transport = new Transport(new TransportId(_nextId++), request) { RequestedAt = requestedAt };
        _transports.Add(transport.Id, transport);
        return transport;
    }

    /// <summary>
    /// その搬送の搬送元か搬送先の受け渡しパネルへ、もう上限（<see cref="MaxAgvsPerSource"/>、<see cref="MaxAgvsPerDestination"/>）まで AGV が向かっているか。
    /// 受け渡しパネルには1台ずつしか入れないので、それより多く向かわせても、待つ AGV がほかのパネルを塞ぐだけになるため
    /// （docs/domain/dispatching.md「AGV の割り当て」）。AGV 自身が搬送元の搬送は、もう積んでいるので待たせない。
    /// </summary>
    public bool IsCrowded(Transport transport)
    {
        ArgumentNullException.ThrowIfNull(transport);
        return transport.Request.FromAgv is null && CrowdAt(transport).IsFullWithout(released: null);
    }

    /// <summary>その搬送の搬送元と搬送先へ向かう搬送を数える（外したときの混み具合を、数え直さずに求めるため）。</summary>
    private PanelCrowd CrowdAt(Transport transport)
    {
        var (toSource, toDestination) = (0, 0);
        var (source, destination) = (transport.Request.Source.Panel, transport.Request.Destination.Panel);
        foreach (var other in _transports.Values)
        {
            toSource += HeadsForSource(other, source) ? 1 : 0;
            toDestination += HeadsForDestination(other, destination) ? 1 : 0;
        }

        return new PanelCrowd(source, destination, toSource, toDestination);
    }

    private static bool HeadsForSource(Transport transport, PanelId source) => IsBoundForSource(transport.Stage) && transport.Request.Source.Panel == source;

    private static bool HeadsForDestination(Transport transport, PanelId destination) => IsBoundForDestination(transport.Stage) && transport.Request.Destination.Panel == destination;

    /// <summary>搬送元と搬送先へ向かう搬送の数。</summary>
    private readonly record struct PanelCrowd(PanelId Source, PanelId Destination, int ToSource, int ToDestination)
    {
        /// <summary>その搬送を外しても（null なら、何も外さずに）、どちらかの受け渡しパネルが上限に達しているか。</summary>
        public bool IsFullWithout(Transport? released) =>
            ToSource - (released is not null && HeadsForSource(released, Source) ? 1 : 0) >= MaxAgvsPerSource
            || ToDestination - (released is not null && HeadsForDestination(released, Destination) ? 1 : 0) >= MaxAgvsPerDestination;
    }

    /// <summary>搬送元へ向かっているか、搬送元で受け渡し中（積み終えてキャリアを上げるまで）。</summary>
    private static bool IsBoundForSource(TransportStage stage) =>
        stage is TransportStage.MovingToSource or TransportStage.LoweringAtSource or TransportStage.TransferringAtSource or TransportStage.RaisingAtSource;

    /// <summary>これから搬送先へ行くか、搬送先で受け渡し中（割り当ててから、降ろし終えてキャリアを上げるまで）。</summary>
    private static bool IsBoundForDestination(TransportStage stage) =>
        IsBoundForSource(stage)
        || stage is TransportStage.MovingToDestination or TransportStage.LoweringAtDestination or TransportStage.TransferringAtDestination or TransportStage.RaisingAtDestination;

    /// <summary>
    /// 割り当て待ちの搬送に、並べた順に AGV を割り当てる。1台の AGV には1つの搬送だけを割り当てる。
    /// AGV が空いたとき、充電残量が変わったとき、新しい要求が来たときに呼ぶ。
    /// </summary>
    /// <param name="costOf">AGV の今の位置から、搬送元の受け渡しパネルまでの移動コスト。経路が見つからなければ null。</param>
    /// <param name="isSpecialTransfer">特殊消耗品受け渡しパネルか（搬送元か搬送先がそうなら、走れる AGV にだけ割り当てる）。</param>
    /// <param name="active">搬送中の AGV と、その搬送（急ぎの搬送へ付け替える候補。docs/domain/dispatching.md「急ぎの搬送への付け替え」）。省略したら付け替えない。</param>
    public IReadOnlyList<Assignment> AssignWaiting(
        IEnumerable<AgvCandidate> candidates,
        Func<AgvCandidate, PanelId, TimeSpan?> costOf,
        Func<PanelId, bool>? isSpecialTransfer = null,
        IReadOnlyDictionary<AgvSerialNumber, Transport>? active = null)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(costOf);

        var all = candidates.ToList();
        var available = all.ToList();
        var assignments = new List<Assignment>();
        var busy = active is null ? [] : all.Where(c => active.ContainsKey(c.Id)).Select(c => (Agv: c, Transport: active[c.Id])).ToList();

        foreach (var transport in Waiting)
        {
            // AGV 自身が搬送元なら、その AGV にだけ割り当てる
            if (transport.Request.FromAgv is { } fromAgv)
            {
                if (available.SingleOrDefault(candidate => candidate.Id == fromAgv) is { CanTakeTransport: true })
                {
                    assignments.Add(new Assignment(transport, transport.Assign(fromAgv)));
                    available.RemoveAll(candidate => candidate.Id == fromAgv);
                }

                continue;
            }

            var source = transport.Request.Source.Panel;
            var special = isSpecialTransfer is not null && (isSpecialTransfer(source) || isSpecialTransfer(transport.Request.Destination.Panel));
            var request = new AssignmentRequest(source, transport.Request.Carrier, special);
            if (IsCrowded(transport) || AgvAssigner.Choose(request, available, candidate => costOf(candidate, source)) is not { } agv)
            {
                // 待機中の AGV で割り当てられなければ、まだ積んでいない AGV を付け替えられるか確かめる
                // （受け渡しパネルが混んでいるなら、外せば上限に収まる搬送の AGV だけ）
                var crowd = CrowdAt(transport);
                var releasable = busy.Where(pair => !crowd.IsFullWithout(pair.Transport));
                if (UrgentReassignment.Choose(transport.Request.Priority, request, releasable, candidate => costOf(candidate, source)) is { } chosen)
                {
                    chosen.Transport.Release();
                    busy.Remove(chosen);
                    assignments.Add(new Assignment(transport, transport.Assign(chosen.Agv.Id), chosen.Transport));
                }

                continue;
            }

            assignments.Add(new Assignment(transport, transport.Assign(agv)));
            available.RemoveAll(candidate => candidate.Id == agv);
        }

        return assignments;
    }

    /// <summary>
    /// AGV 自身が搬送元の、割り当て待ちの搬送のうち、その AGV がもうそのものを積んでいないものを取りやめて、待ち行列から外す
    /// （積んでいない AGV を、運び出す搬送で走らせないため）。
    /// </summary>
    /// <param name="stillHolds">AGV 自身が搬送元の頼みで、その AGV がまだそのものを積んだまま止まっているか。</param>
    /// <returns>取りやめた搬送（並べた順）。</returns>
    public IReadOnlyList<Transport> CancelUnheld(Func<TransportRequest, bool> stillHolds)
    {
        ArgumentNullException.ThrowIfNull(stillHolds);
        var unheld = Waiting.Where(t => t.Request.FromAgv is not null && !stillHolds(t.Request)).ToArray();
        foreach (var transport in unheld)
        {
            Cancel(transport.Id);
        }

        return unheld;
    }

    /// <summary>
    /// 割り当て前の搬送を取りやめる。
    /// </summary>
    public void Cancel(TransportId id)
    {
        if (!_transports.TryGetValue(id, out var transport) || transport.Stage != TransportStage.Waiting)
        {
            throw new InvalidOperationException($"搬送 {id} は割り当て待ちの中にありません。");
        }

        transport.Cancel();
    }
}
