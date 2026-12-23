using System.Globalization;
using FlowHub.Consumables.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.HostLink.Contracts;
using FlowHub.Traffic.Contracts;
using FlowHub.Works.Contracts;

namespace FlowHub.HostLink.Domain;

/// <summary>
/// 報告の帳面の中身：最後に付けた連番と、まだ上位へ届いていない報告（連番の順）。docs/domain/host-link.md「上位への報告」。
/// 変え方は、副作用のない計算（DB に残すのと、送るのは Application）。
/// </summary>
/// <param name="LastSequence">最後に付けた連番（まだ付けていなければ 0。届いても、捨てても、戻さない）。</param>
/// <param name="Pending">まだ届いていない報告（連番の順。古いものから送る）。</param>
internal sealed record HostReportQueue(long LastSequence, IReadOnlyList<HostReport> Pending)
{
    public static HostReportQueue Empty { get; } = new(0, []);

    /// <summary>次に送る報告（一番古いもの。なければ null）。</summary>
    public HostReport? Oldest => Pending.Count == 0 ? null : Pending[0];

    /// <summary>
    /// 報告を足す。渡した順に、続きの連番と、今の時刻を付ける。ためる上限を超えたら、古いものから捨てる（足したものまで超えたら、足したものも）。
    /// </summary>
    /// <param name="capacity">ためる上限（1 以上）。</param>
    /// <exception cref="ArgumentOutOfRangeException">上限が 1 未満のとき。</exception>
    public HostReportAppend Append(IReadOnlyList<HostReportContent> contents, DateTimeOffset now, int capacity)
    {
        ArgumentNullException.ThrowIfNull(contents);
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        HostReport[] added = [.. contents.Select((content, index) => new HostReport(LastSequence + index + 1, now, content))];
        HostReport[] all = [.. Pending, .. added];
        var overflow = Math.Max(0, all.Length - capacity);
        HostReport[] dropped = all[..overflow];
        HostReport[] kept = all[overflow..];
        return new HostReportAppend(
            new HostReportQueue(LastSequence + added.Length, kept),
            [.. added.Where(a => a.Sequence > (dropped.Length == 0 ? 0 : dropped[^1].Sequence))],
            dropped);
    }

    /// <summary>届いた報告を消す（もうなければ、何も変えずにこの帳面をそのまま返す）。</summary>
    public HostReportQueue Without(long sequence) =>
        Pending.Any(r => r.Sequence == sequence) ? this with { Pending = [.. Pending.Where(r => r.Sequence != sequence)] } : this;
}

/// <summary>報告を足した結果。</summary>
/// <param name="Next">足したあとの帳面。</param>
/// <param name="Added">足して、残した報告（DB に残す）。</param>
/// <param name="Dropped">上限を超えたので捨てた報告（古い順。DB から消し、捨てたことを知らせる）。</param>
internal sealed record HostReportAppend(HostReportQueue Next, IReadOnlyList<HostReport> Added, IReadOnlyList<HostReport> Dropped);
