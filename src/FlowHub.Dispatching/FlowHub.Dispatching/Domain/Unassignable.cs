using FlowHub.Dispatching.Contracts;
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
/// 割り当て待ちの搬送に、運べる AGV がいるかを決める（docs/domain.md「配車」。基本の原則5）。副作用のない計算。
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
}
