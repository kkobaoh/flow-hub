using FlowHub.Dispatching.Contracts;
using FlowHub.Map.Contracts;
using FlowHub.Traffic.Contracts;

namespace FlowHub.Dispatching.Domain;

/// <summary>
/// 割り当てを考えるときの、1台の AGV の様子（空いているかにかかわらず）。
/// </summary>
/// <param name="SystemControlled">システムが動かせるか（運転状態がスタートで、オートか割り当て停止）。</param>
/// <param name="Reach">搬送元へ行けるか（位置がわからなければ、わからない）。</param>
internal sealed record AgvReach(AgvSerialNumber Id, CarrierTypeId Carrier, bool SystemControlled, bool CanTravelSpecialTransfer, ReachToSource Reach);

/// <summary>AGV の今いるところから、搬送元へ行けるか。</summary>
internal enum ReachToSource
{
    /// <summary>行ける。</summary>
    Reachable,

    /// <summary>経路がない。</summary>
    NoRoute,

    /// <summary>位置がわからないので、わからない（決めつけない。基本の原則2）。</summary>
    PositionUnknown,
}

/// <summary>割り当て待ちの搬送が、なにを待っているか。</summary>
internal abstract record WaitingFor
{
    private WaitingFor()
    {
    }

    /// <summary>運べる AGV はいる（空くのを待つ、充電の回復を待つ、など。知らせない）。</summary>
    public static WaitingFor AgvToBeFree { get; } = new FreeAgv();

    /// <summary>運べる AGV はいる。</summary>
    public sealed record FreeAgv : WaitingFor
    {
        internal FreeAgv()
        {
        }
    }

    /// <summary>運べる AGV がいない（知らせる）。</summary>
    public sealed record NoCapableAgv(UnassignableReason Reason) : WaitingFor;
}

/// <summary>
/// 割り当て待ちの搬送に、運べる AGV がいるかを決める（docs/domain/dispatching.md「AGV の割り当て」。基本の原則5）。副作用のない計算。
/// </summary>
internal static class Unassignable
{
    /// <summary>
    /// そのキャリアの種類で、システムが動かせる AGV が1台もいないか（特殊消耗品受け渡しパネルを通るなら、走れるもの）、
    /// いても、位置のわかる AGV のどれからも搬送元へ行けなければ、運べる AGV がいない。位置のわからない AGV がいれば、行けないとは決めつけない。
    /// </summary>
    public static WaitingFor Of(AssignmentRequest request, IEnumerable<AgvReach> agvs)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(agvs);

        var sameCarrier = agvs.Where(a => a.SystemControlled && a.Carrier == request.Carrier).ToArray();
        if (sameCarrier.Length == 0)
        {
            return new WaitingFor.NoCapableAgv(UnassignableReason.NoAgvForCarrier);
        }

        var capable = request.RequiresSpecialTransfer ? sameCarrier.Where(a => a.CanTravelSpecialTransfer).ToArray() : sameCarrier;
        if (capable.Length == 0)
        {
            return new WaitingFor.NoCapableAgv(UnassignableReason.NoAgvForSpecialTransfer);
        }

        return capable.All(a => a.Reach == ReachToSource.NoRoute)
            ? new WaitingFor.NoCapableAgv(UnassignableReason.NoRoute)
            : WaitingFor.AgvToBeFree;
    }

    /// <summary>
    /// AGV の今いるところから、搬送元へ行けるか。位置がわからなければ、わからない。
    /// 割り当てで移動コストを求めていれば、その結果（向きも含む）で決め、求めていなければ、マップのつながりだけで決める。
    /// </summary>
    /// <param name="reachable">AGV の止まる位置から行けるパネル（位置がわからなければ null）。</param>
    /// <param name="estimatedReachable">割り当てで求めた移動コストで行けたか（求めていなければ null）。</param>
    public static ReachToSource ReachOf(IReadOnlySet<PanelId>? reachable, PanelId source, bool? estimatedReachable) =>
        reachable is null ? ReachToSource.PositionUnknown
        : estimatedReachable is { } estimated ? (estimated ? ReachToSource.Reachable : ReachToSource.NoRoute)
        : reachable.Contains(source) ? ReachToSource.Reachable : ReachToSource.NoRoute;
}

/// <summary>
/// 運べる AGV がいないと知らせた、割り当て待ちの搬送と、そのわけ。待ちはじめに1回知らせ、わけが変わったら、また知らせる。
/// </summary>
internal sealed class UnassignableNotices
{
    private readonly Dictionary<TransportId, UnassignableReason> _noticed = [];

    /// <summary>
    /// その搬送が待っているものから、いま知らせるかを決める。運べる AGV がいなければ、前に同じわけで知らせていないときだけ知らせる。
    /// 運べる AGV がいれば知らせず、覚えていたわけを忘れる（また運べなくなったら、知らせる）。
    /// </summary>
    public bool ShouldNotify(TransportId transport, WaitingFor waiting)
    {
        ArgumentNullException.ThrowIfNull(transport);
        switch (waiting)
        {
            case WaitingFor.NoCapableAgv { Reason: var reason }:
                if (_noticed.TryGetValue(transport, out var noticed) && noticed == reason)
                {
                    return false;
                }

                _noticed[transport] = reason;
                return true;
            case WaitingFor.FreeAgv:
                _noticed.Remove(transport);
                return false;
            default:
                throw new InvalidOperationException("知らない待ち方です。");
        }
    }

    /// <summary>まだ割り当て待ちの搬送のほかは忘れる（割り当てたか、取りやめた）。</summary>
    public void KeepOnly(IEnumerable<TransportId> waiting)
    {
        ArgumentNullException.ThrowIfNull(waiting);
        var still = waiting.ToHashSet();
        foreach (var id in _noticed.Keys.Where(id => !still.Contains(id)).ToArray())
        {
            _noticed.Remove(id);
        }
    }

    /// <summary>その搬送を忘れる（終わった搬送を忘れるとき）。</summary>
    public void Forget(TransportId transport) => _noticed.Remove(transport);
}
