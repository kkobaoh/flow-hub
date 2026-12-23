using System.Globalization;
using FlowHub.Consumables.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.HostLink.Contracts;
using FlowHub.Traffic.Contracts;
using FlowHub.Works.Contracts;

namespace FlowHub.HostLink.Domain;

/// <summary>出来事（配車とワークの管理のイベント）を、上位への報告にする決まり（副作用のない計算）。</summary>
internal static class HostEventReports
{
    /// <summary>所在の変化の報告。上位に答える形（ローダー、装置、AGV の中、所在不明）で変わっていなければ、報告しない（null）。</summary>
    public static HostWorkLocationReport? LocationChange(WorkId work, WorkLocation before, WorkLocation after)
    {
        ArgumentNullException.ThrowIfNull(work);
        var (from, to) = (HostPlace.Of(before), HostPlace.Of(after));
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
        var (from, to) = (HostPlace.Of(before), HostPlace.Of(after));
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

    /// <summary>受け渡しの完了の知らせが来ないまま、時間を過ぎたことの警報。</summary>
    /// <param name="subject">どの頼みか（「搬送 1」「コマンド C1」など。文の頭に付ける）。</param>
    public static HostAlarmReport TransferOverdue(string subject, TransferOverdue overdue)
    {
        ArgumentNullException.ThrowIfNull(overdue);
        var side = overdue.Side == TransferSide.Load ? "積み込み" : "降ろし";
        return new HostAlarmReport(
            HostAlarm.TransferOverdue,
            string.Create(CultureInfo.InvariantCulture, $"{subject}：{TransferPartnerReference.DisplayName(overdue.Endpoint)} との受け渡し（{side}）が、{overdue.Waited.TotalSeconds:0} 秒を過ぎても終わりません。"));
    }

    /// <summary>ワークの受け渡しの許可を出さなかったことの警報。</summary>
    /// <param name="subject">どの頼みか（文の頭に付ける）。</param>
    public static HostAlarmReport WorkTransferNotGranted(string subject, WorkTransferNotGranted notGranted)
    {
        ArgumentNullException.ThrowIfNull(notGranted);
        return new HostAlarmReport(
            HostAlarm.TransferNotGranted,
            $"{subject}：ワーク {notGranted.Cargo} の、{TransferPartnerReference.DisplayName(notGranted.Partner)} との受け渡しの許可を出しませんでした（{RefusalText(notGranted.Reason)}）。");
    }

    /// <summary>ワークの受け渡しの許可を、相手に送れなかったことの警報。</summary>
    /// <param name="subject">どの頼みか（文の頭に付ける）。</param>
    public static HostAlarmReport WorkTransferGrantFailed(string subject, WorkTransferGrantFailed failed)
    {
        ArgumentNullException.ThrowIfNull(failed);
        return new HostAlarmReport(HostAlarm.TransferGrantFailed, $"{subject}：ワーク {failed.Work} の受け渡しの許可を、{failed.Partner} へ送れませんでした（{failed.Error}）。");
    }

    private static string RefusalText(WorkTransferRefusal reason) => reason switch
    {
        WorkTransferRefusal.RequestUnreadable => "頼みを読めない",
        WorkTransferRefusal.WorkNotFound => "ワークが記録にない",
        WorkTransferRefusal.WorkNotThere => "ワークが、受け渡しの相手のところにない",
        _ => throw new ArgumentOutOfRangeException(nameof(reason), reason, "知らない、許可を出さなかったわけです。"),
    };
}
