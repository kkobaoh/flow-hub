using FlowHub.Dispatching.Contracts;
using FlowHub.HostLink.Contracts;
using FlowHub.Works.Contracts;

namespace FlowHub.HostLink.Domain;

/// <summary>待たせている頼みを、配車へ頼むか、待たせ続けるかの判断（わけを添える）。</summary>
/// <param name="Command">判断した頼み。</param>
/// <param name="Why">判断のわけ（ログに残す。基本の原則5）。</param>
internal abstract record HostHoldDecision(HostCommand Command, string Why)
{
    /// <summary>配車へ頼む。</summary>
    /// <param name="TakesAcceptance">搬送先の装置の「受け入れできる」の知らせを、この頼みのために押さえるか。</param>
    internal sealed record Release(HostCommand Command, bool TakesAcceptance, string Why) : HostHoldDecision(Command, Why);

    /// <summary>待たせる（配車へ頼まない）。</summary>
    /// <param name="Reason">待っているわけ。</param>
    internal sealed record Wait(HostCommand Command, HostWaitingReason Reason, string Why) : HostHoldDecision(Command, Why);
}

/// <summary>
/// ワークのコネクテッドの「手前で待たせる」判断（副作用のない計算。docs/domain.md「ワークのモード」の「コネクテッドの中身」）。
/// 装置の知らせを正にして、搬送元の装置の加工が終わっていない頼みと、搬送先の装置が受け入れできない頼みを、配車へ頼まずに待たせる。
/// 知らせを一度も受けていない装置と、ローダーについては、待たせない（スタンダードと同じに運ぶ）。
/// </summary>
internal static class HostHoldRules
{
    /// <summary>
    /// 待たせている頼みを、先に運ぶ順（優先度、必要時刻、受けた順、コマンド ID）に判断する。
    /// 搬送先の装置の「受け入れできる」の知らせは、1回で1個なので、先の頼みが押さえたら、あとの頼みは次の知らせを待つ。
    /// </summary>
    /// <param name="held">待たせている頼み（まだ配車へ頼んでいないもの）。</param>
    /// <param name="book">装置とローダーの知らせの覚え。</param>
    /// <param name="promised">「受け入れできる」の知らせを、運ぶ途中の搬送がもう押さえている装置。</param>
    /// <returns>頼みごとの判断（判断した順）。</returns>
    /// <exception cref="ArgumentException">待たせていない頼みが混ざっているとき。</exception>
    public static IReadOnlyList<HostHoldDecision> Decide(IEnumerable<HostCommand> held, HostEquipmentBook book, IReadOnlyCollection<WorkAcceptor> promised)
    {
        ArgumentNullException.ThrowIfNull(held);
        ArgumentNullException.ThrowIfNull(book);
        ArgumentNullException.ThrowIfNull(promised);

        var ordered = held
            .Select(command => (Command: command, Plan: command.Dispatch is HostDispatch.Held { Plan: var plan }
                ? plan
                : throw new ArgumentException($"コマンド {command.Request.Command} は、待たせている頼みではありません。", nameof(held))))
            .OrderBy(h => RankOf(h.Plan.Priority))
            .ThenBy(h => h.Plan.NeededBy)
            .ThenBy(h => h.Command.AcceptedAt)
            .ThenBy(h => h.Command.Request.Command.Value, StringComparer.Ordinal);

        HashSet<WorkAcceptor> taken = [.. promised];
        List<HostHoldDecision> decisions = [];
        foreach (var (command, _) in ordered)
        {
            decisions.Add(DecideOne(command, book, taken));
        }

        return decisions;
    }

    private static HostHoldDecision DecideOne(HostCommand command, HostEquipmentBook book, HashSet<WorkAcceptor> taken)
    {
        var work = command.Request.Work;

        // 積む側：装置の知らせを正にして、加工が終わるまで待つ
        if (command.Source is DeviceAcceptor { SerialNumber: var source } && book.TryFind(command.Source, out var from) && !from.Works.Contains(work))
        {
            return new HostHoldDecision.Wait(command, HostWaitingReason.SourceNotFinished, $"搬送元の装置 {source} から、ワーク {work} の「加工が終わった」がまだ来ていません。");
        }

        // 降ろす側：装置が「受け入れできる」と知らせるまで、積まずに待つ
        var destination = command.Request.Destination;
        if (destination is not DeviceAcceptor { SerialNumber: var device })
        {
            return new HostHoldDecision.Release(command, false, "搬送先がローダーなので、待たせません。");
        }

        if (!book.TryFind(destination, out var to))
        {
            return new HostHoldDecision.Release(command, false, $"搬送先の装置 {device} からは、知らせを一度も受けていないので、待たせません。");
        }

        if (to.Acceptance is not HostAcceptance.Open { Since: var since })
        {
            return new HostHoldDecision.Wait(command, HostWaitingReason.DestinationNotAccepting, $"搬送先の装置 {device} が、「受け入れできる」と知らせていません。");
        }

        if (!taken.Add(destination))
        {
            return new HostHoldDecision.Wait(
                command, HostWaitingReason.DestinationNotAccepting, $"搬送先の装置 {device} の「受け入れできる」の知らせは、先に運ぶ搬送が使います（次の知らせを待ちます）。");
        }

        return new HostHoldDecision.Release(command, true, $"搬送先の装置 {device} の「受け入れできる」の知らせ（{since:HH:mm:ss}）を使います。");
    }

    /// <summary>優先度の並び（一番先、順位の小さい順、順位なし）。</summary>
    private static long RankOf(TransportPriority priority) => priority switch
    {
        FirstTransportPriority => 0,
        RankedTransportPriority { Rank: var rank } => rank,
        UnrankedTransportPriority => long.MaxValue,
        _ => throw new ArgumentOutOfRangeException(nameof(priority), priority, "知らない優先度です。"),
    };
}
