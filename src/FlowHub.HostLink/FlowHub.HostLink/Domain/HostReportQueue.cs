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

/// <summary>出来事（配車とワークの管理のイベント）を、上位への報告にする決まり（副作用のない計算）。</summary>
internal static class HostEventReports
{
    /// <summary>所在の変化の報告。上位に答える形（ローダー、装置、AGV の中、所在不明）で変わっていなければ、報告しない（null）。</summary>
    public static HostWorkLocationReport? LocationChange(WorkId work, WorkLocation before, WorkLocation after)
    {
        ArgumentNullException.ThrowIfNull(work);
        var (from, to) = (HostWorkPlace.Of(before), HostWorkPlace.Of(after));
        return from == to ? null : new HostWorkLocationReport(work, from, to);
    }

    /// <summary>
    /// 所在の変化から読める、搬送の進み具合：AGV の中になったら、その搬送で「積んだ」。AGV の中からローダーか装置の上になったら、その搬送で「降ろした」。
    /// ほか（所在不明にした、人が直した、など）は、進み具合ではない（null）。
    /// </summary>
    public static (TransportId Transport, HostTransportProgress Progress)? ProgressOf(WorkLocation before, WorkLocation after) => (before, after) switch
    {
        (not InAgv, InAgv { LoadedBy: var transport }) => (transport, HostTransportProgress.Loaded),
        (InAgv { LoadedBy: var transport }, OnLoader or OnDevice) => (transport, HostTransportProgress.Unloaded),
        _ => null,
    };

    /// <summary>入れ物の所在の変化の報告（決まりはワークと同じ）。上位に答える形で変わっていなければ、報告しない（null）。</summary>
    public static HostContainerLocationReport? LocationChange(ContainerId container, ContainerLocation before, ContainerLocation after)
    {
        ArgumentNullException.ThrowIfNull(container);
        var (from, to) = (HostWorkPlace.Of(before), HostWorkPlace.Of(after));
        return from == to ? null : new HostContainerLocationReport(container, from, to);
    }

    /// <summary>入れ物の所在の変化から読める、搬送の進み具合（決まりはワークと同じ：AGV の中になったら「積んだ」、AGV の中から出たら「降ろした」）。</summary>
    public static (TransportId Transport, HostTransportProgress Progress)? ProgressOf(ContainerLocation before, ContainerLocation after) => (before, after) switch
    {
        (not ContainerInAgv, ContainerInAgv { LoadedBy: var transport }) => (transport, HostTransportProgress.Loaded),
        (ContainerInAgv { LoadedBy: var transport }, ContainerAt) => (transport, HostTransportProgress.Unloaded),
        _ => null,
    };

    /// <summary>配車の「運べる AGV がいないわけ」を、上位に報告する「待っているわけ」にする。</summary>
    /// <exception cref="ArgumentOutOfRangeException">知らないわけのとき。</exception>
    public static HostWaitingReason WaitingOf(UnassignableReason reason) => reason switch
    {
        UnassignableReason.NoAgvForCarrier => HostWaitingReason.NoAgvForCarrier,
        UnassignableReason.NoAgvForSpecialTransfer => HostWaitingReason.NoAgvForSpecialTransfer,
        UnassignableReason.NoRoute => HostWaitingReason.NoRoute,
        _ => throw new ArgumentOutOfRangeException(nameof(reason), reason, "知らない、運べる AGV がいないわけです。"),
    };

    /// <summary>配車の取りやめの結果を、上位に返す結果にする（画面の取りやめと同じ決まり）。配車がもう覚えていない搬送は、取りやめられない。</summary>
    /// <exception cref="ArgumentOutOfRangeException">知らない結果のとき。</exception>
    public static HostCancelResult CancelResultOf(TransportCancelResult result) => result switch
    {
        TransportCancelResult.Canceled => HostCancelResult.Canceled,
        TransportCancelResult.Canceling => HostCancelResult.StoppingAfterTransfer,
        TransportCancelResult.Completing => HostCancelResult.CompletingTransport,
        TransportCancelResult.NotCancelable or TransportCancelResult.UnknownTransport => HostCancelResult.NotCancelable,
        _ => throw new ArgumentOutOfRangeException(nameof(result), result, "知らない取りやめの結果です。"),
    };

    /// <summary>
    /// AGV の一覧の1台ぶん（上位に答える形）。交通整理が公開している AGV の様子から、ID・位置・状態・コントロールステータス・充電残量・充電しているか・
    /// 通信が切れているおそれを写す。
    /// </summary>
    public static HostAgvStatus AgvStatusOf(AgvView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        return new HostAgvStatus(view.Id, view.Position, view.State, view.Control, view.Battery, view.Charging, view.ContactMaybeLost);
    }

    /// <summary>AGV が「異常」になった（位置リセットが必要）ことの警報。</summary>
    public static HostAlarmReport AgvError(AgvSerialNumber agv)
    {
        ArgumentNullException.ThrowIfNull(agv);
        return new HostAlarmReport(HostAlarm.AgvError, $"AGV {agv} が異常になりました（位置リセットが必要です）。");
    }

    /// <summary>AGV が緊急停止中になった（緊急停止、または位置はずれていない種類のエラー）ことの警報。</summary>
    public static HostAlarmReport AgvEmergencyStopped(AgvSerialNumber agv)
    {
        ArgumentNullException.ThrowIfNull(agv);
        return new HostAlarmReport(HostAlarm.AgvEmergencyStopped, $"AGV {agv} が緊急停止中になりました（アラームクリアで、続きを走れます）。");
    }

    /// <summary>AGV との通信が切れているおそれがあることの警報（最後に通信が来た時刻を、UTC で添える）。</summary>
    public static HostAlarmReport AgvContactLost(AgvSerialNumber agv, DateTimeOffset lastContactAt)
    {
        ArgumentNullException.ThrowIfNull(agv);
        return new HostAlarmReport(
            HostAlarm.AgvContactLost,
            string.Create(CultureInfo.InvariantCulture, $"AGV {agv} との通信が切れているおそれがあります（最後に通信が来たのは {lastContactAt.UtcDateTime:yyyy-MM-dd HH:mm:ss} UTC）。"));
    }
}
