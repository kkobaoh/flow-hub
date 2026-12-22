using System.Globalization;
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
    /// <param name="Basis">配車へ頼むことにしたもと（待っていた知らせが来た、待たせる期限を過ぎた）。</param>
    internal sealed record Release(HostCommand Command, bool TakesAcceptance, HostReleaseBasis Basis, string Why) : HostHoldDecision(Command, Why);

    /// <summary>待たせる（配車へ頼まない）。</summary>
    /// <param name="Reason">待っているわけ。</param>
    internal sealed record Wait(HostCommand Command, HostWaitingReason Reason, string Why) : HostHoldDecision(Command, Why);
}

/// <summary>
/// ワークのコネクテッドの「手前で待たせる」判断（副作用のない計算。docs/domain/host-link.md「コネクテッドの中身」）。
/// 装置の知らせを正にして、搬送元の装置の加工が終わっていない頼みと、搬送先の装置が受け入れできない頼みを、配車へ頼まずに待たせる。
/// 待たせるかは、知らせの種類ごとに見る：「加工が終わった」を一度も受けていない装置から積む頼みと、「受け入れできる」を一度も受けていない装置へ運ぶ頼みは、
/// 待たせない（送ってくる種類の知らせだけを待つ。知らせがなければ、スタンダードと同じに動く）。ローダーについても、待たせない。
/// 待たせる時間には期限があり（頼みを受けた時刻から数える）、期限を過ぎた頼みは、知らせを待たずに、スタンダードと同じに運ぶ
/// （知らせがなければ、スタンダードと同じに動く。docs/domain/host-link.md「待たせる期限」）。
/// </summary>
internal static class HostHoldRules
{
    /// <summary>
    /// 待たせている頼みを、先に運ぶ順（優先度、必要時刻、受けた順、コマンド ID）に判断する。
    /// 搬送先の装置の「受け入れできる」の知らせは、1回で1個なので、先の頼みが押さえたら、あとの頼みは次の知らせを待つ。
    /// 待たせる期限を過ぎた頼み（受けた時刻 ＋ 期限が、今ちょうどか、今より前）は、待たせずに配車へ頼む。知らせは、空いていれば押さえ、
    /// なければ（まだ知らせていない、ほかの搬送が使う）押さえずに運ぶ。
    /// </summary>
    /// <param name="held">待たせている頼み（まだ配車へ頼んでいないもの）。</param>
    /// <param name="book">装置とローダーの知らせの覚え。</param>
    /// <param name="promised">「受け入れできる」の知らせを、運ぶ途中の搬送がもう押さえている装置。</param>
    /// <param name="now">今の時刻。</param>
    /// <param name="holdLimit">待たせる期限（頼みを受けた時刻から数える）。</param>
    /// <returns>頼みごとの判断（判断した順）。</returns>
    /// <exception cref="ArgumentException">待たせていない頼みが混ざっているとき。</exception>
    /// <exception cref="ArgumentOutOfRangeException">期限が 0 以下のとき。</exception>
    public static IReadOnlyList<HostHoldDecision> Decide(
        IEnumerable<HostCommand> held, HostEquipmentBook book, IReadOnlyCollection<WorkAcceptor> promised, DateTimeOffset now, TimeSpan holdLimit)
    {
        ArgumentNullException.ThrowIfNull(held);
        ArgumentNullException.ThrowIfNull(book);
        ArgumentNullException.ThrowIfNull(promised);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(holdLimit, TimeSpan.Zero);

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
            decisions.Add(DecideOne(command, book, taken, now, holdLimit));
        }

        return decisions;
    }

    /// <summary>
    /// 待たせている頼みのうち、最後に見直した時刻より後に期限が来る、一番早い時刻（なければ null）。この時刻に、待たせている頼みを見直す。
    /// 期限を過ぎてから見直したのに待たせたままの頼み（配車へ頼めなかった）の期限は、数えない（その頼みは、次の見直しでやり直す。
    /// 過ぎた時刻にタイマーを掛け直し続けないため）。
    /// </summary>
    /// <param name="reviewedAt">待たせている頼みを、最後に見直した時刻。</param>
    /// <exception cref="ArgumentOutOfRangeException">期限が 0 以下のとき。</exception>
    public static DateTimeOffset? NextDeadline(IEnumerable<HostCommand> held, TimeSpan holdLimit, DateTimeOffset reviewedAt)
    {
        ArgumentNullException.ThrowIfNull(held);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(holdLimit, TimeSpan.Zero);
        DateTimeOffset? next = null;
        foreach (var command in held)
        {
            var deadline = command.AcceptedAt + holdLimit;
            if (deadline > reviewedAt && (next is not { } earliest || deadline < earliest))
            {
                next = deadline;
            }
        }

        return next;
    }

    private static HostHoldDecision DecideOne(HostCommand command, HostEquipmentBook book, HashSet<WorkAcceptor> taken, DateTimeOffset now, TimeSpan holdLimit)
    {
        var work = command.Request.Work;
        var overdue = now >= command.AcceptedAt + holdLimit;

        // 期限を過ぎて、待たずに運ぶことにした知らせ（なければ、待っていた知らせは、どれも来ている）
        List<string> passedOver = [];

        // 積む側：装置の知らせを正にして、加工が終わるまで待つ（「加工が終わった」を一度も受けていない装置は、待たない）
        if (command.Source is DeviceAcceptor { SerialNumber: var source }
            && book.TryFind(command.Source, out var from) && from.Signals.IncludesWork() && !from.Works.Contains(work))
        {
            var notFinished = $"搬送元の装置 {source} から、ワーク {work} の「加工が終わった」がまだ来ていません。";
            if (!overdue)
            {
                return new HostHoldDecision.Wait(command, HostWaitingReason.SourceNotFinished, notFinished);
            }

            passedOver.Add(notFinished);
        }

        // 降ろす側：装置が「受け入れできる」と知らせるまで、積まずに待つ
        var destination = command.Request.Destination;
        if (destination is not DeviceAcceptor { SerialNumber: var device })
        {
            return Release(command, false, passedOver, "搬送先がローダーなので、待たせません。", holdLimit);
        }

        if (!book.TryFind(destination, out var to) || !to.Signals.IncludesAcceptance())
        {
            return Release(command, false, passedOver, $"搬送先の装置 {device} からは、「受け入れできる」の知らせを一度も受けていないので、待たせません。", holdLimit);
        }

        if (to.Acceptance is not HostAcceptance.Open { Since: var since })
        {
            var notAccepting = $"搬送先の装置 {device} が、「受け入れできる」と知らせていません。";
            return overdue
                ? Release(command, false, [.. passedOver, notAccepting], "受け渡しの許可を装置が出さなければ、そこで待ちます。", holdLimit)
                : new HostHoldDecision.Wait(command, HostWaitingReason.DestinationNotAccepting, notAccepting);
        }

        if (taken.Contains(destination))
        {
            var takenByOther = $"搬送先の装置 {device} の「受け入れできる」の知らせは、先に運ぶ搬送が使います（次の知らせを待ちます）。";
            return overdue
                ? Release(command, false, [.. passedOver, takenByOther], "受け渡しの許可を装置が出さなければ、そこで待ちます。", holdLimit)
                : new HostHoldDecision.Wait(command, HostWaitingReason.DestinationNotAccepting, takenByOther);
        }

        taken.Add(destination);
        return Release(command, true, passedOver, string.Create(CultureInfo.InvariantCulture, $"搬送先の装置 {device} の「受け入れできる」の知らせ（{since:HH:mm:ss}）を使います。"), holdLimit);
    }

    /// <summary>
    /// 配車へ頼む判断を作る。待たずに運ぶことにした知らせがあれば、期限を過ぎたことをもとにして、わけに、期限と、待っていた知らせを添える。
    /// </summary>
    private static HostHoldDecision.Release Release(HostCommand command, bool takesAcceptance, List<string> passedOver, string why, TimeSpan holdLimit) =>
        passedOver.Count == 0
            ? new HostHoldDecision.Release(command, takesAcceptance, HostReleaseBasis.SignalsReady, why)
            : new HostHoldDecision.Release(
                command,
                takesAcceptance,
                HostReleaseBasis.HoldLimitPassed,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"待たせる期限（頼みを受けてから {holdLimit.TotalMinutes:0.##} 分）を過ぎたので、装置の知らせを待たずに、スタンダードと同じに運びます。待っていた知らせ：{string.Concat(passedOver)}{why}"));

    /// <summary>優先度の並び（一番先、順位の小さい順、順位なし）。</summary>
    private static long RankOf(TransportPriority priority) => priority switch
    {
        FirstTransportPriority => 0,
        RankedTransportPriority { Rank: var rank } => rank,
        UnrankedTransportPriority => long.MaxValue,
        _ => throw new ArgumentOutOfRangeException(nameof(priority), priority, "知らない優先度です。"),
    };
}
