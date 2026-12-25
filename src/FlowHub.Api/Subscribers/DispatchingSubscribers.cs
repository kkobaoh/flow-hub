using FlowHub.Identity.Contracts;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Consumables.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Notifications.Contracts;

namespace FlowHub.Api;

// 配車（FlowHub.Dispatching）のイベントの購読者。登録は Subscriptions.cs の ApiSubscriptions.Register に書く。

/// <summary>搬送を中断した（AGV の異常、または経路が見つからない）。</summary>
internal sealed partial class TransportInterruptedNotifier(ILogger<TransportInterruptedNotifier> logger, INoticeBoard notices) : IEventSubscriber<TransportInterrupted>
{
    public Task HandleAsync(TransportInterrupted integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        Log(logger, integrationEvent.Transport.ToString(), integrationEvent.Requester, m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostAsync(
            new("搬送を中断しました", "Transport interrupted"),
            new($"搬送 #{integrationEvent.Transport} を、AGV の異常か、経路が見つからないために中断しました。位置リセットのあと、搬送の一覧でやり直すか取りやめるかを選んでください。", $"Transport #{integrationEvent.Transport} was interrupted because of an AGV fault or because no route was found. After resetting the AGV position, choose whether to retry or cancel it in the transport list."),
            NoticeAudience.WithPermission(PermissionName.ViewTransports), cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "搬送 {Transport}（要求元 {Requester}）を中断しました。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string transport, string requester, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>AGV を動かそうとしたが、予約が取れずに止まっている。</summary>
internal sealed partial class MoveBlockedNotifier(ILogger<MoveBlockedNotifier> logger, INoticeBoard notices) : IEventSubscriber<MoveBlocked>
{
    public Task HandleAsync(MoveBlocked integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        Log(logger, integrationEvent.Agv.ToString(), integrationEvent.Destination.ToString(), m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostAsync(
            new("予約が取れずに止まっています", "Stopped, waiting for a reservation"),
            new($"{integrationEvent.Agv} が、パネル {integrationEvent.Destination} へ向かう予約を待っています。", $"{integrationEvent.Agv} is waiting for a reservation to go to panel {integrationEvent.Destination}."),
            NoticeAudience.WithPermission(PermissionName.ViewMap), cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Agv} はパネル {Destination} へ向かう予約が取れず、止まっています。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string agv, string destination, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>
/// AGV を動かそうとしたが、全台の計画に入らない AGV なので、交通整理が断った（切り替えと入れ違い。ログだけ。画面には、搬送の中断などの知らせで出る。2026-12-21）。
/// </summary>
internal sealed partial class AgvMoveRefusedLogger(ILogger<AgvMoveRefusedLogger> logger) : IEventSubscriber<AgvMoveRefused>
{
    public Task HandleAsync(AgvMoveRefused integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        Log(logger, integrationEvent.Agv.ToString(), integrationEvent.Destination.ToString(), integrationEvent.Control.ToString(), m.EventId, m.CorrelationId, m.CausationId);
        return Task.CompletedTask;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Agv} をパネル {Destination} へ動かそうとしましたが、{Control} なのでシステムの判断では動かせず、交通整理が断りました。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string agv, string destination, string control, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>行ける充電ポートがない。</summary>
internal sealed partial class NoChargingPortAvailableNotifier(ILogger<NoChargingPortAvailableNotifier> logger, INoticeBoard notices) : IEventSubscriber<NoChargingPortAvailable>
{
    public Task HandleAsync(NoChargingPortAvailable integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        Log(logger, integrationEvent.Agv.ToString(), m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostAsync(
            new("行ける充電ポートがありません", "No charging port can be reached"),
            new($"{integrationEvent.Agv} は、充電ポートが空いたら向かいます。", $"{integrationEvent.Agv} will go to a charging port when one is free."),
            NoticeAudience.WithPermission(PermissionName.ViewMap), cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Agv} が行ける充電ポートがありません。空いたら向かわせます。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string agv, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>ものを積んだまま止まった AGV が、充電を先にして、積んだまま充電を待っている（待ちはじめに1回）。</summary>
internal sealed partial class LoadedAgvWaitingForChargeNotifier(ILogger<LoadedAgvWaitingForChargeNotifier> logger, INoticeBoard notices) : IEventSubscriber<LoadedAgvWaitingForCharge>
{
    public Task HandleAsync(LoadedAgvWaitingForCharge integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        Log(logger, integrationEvent.Agv.ToString(), m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostWaitingAsync(
            new("積んだまま充電を待っています", "Waiting to charge with a load on board"),
            new($"{integrationEvent.Agv} は、ものを積んだまま止まっていますが、充電残量が少ないので、先に充電します。充電が済むまで、積んだものは運びません。", $"{integrationEvent.Agv} is stopped with a load on board, but its battery is low, so it will charge first. The load will not be delivered until charging finishes."),
            NoticeAudience.WithPermission(PermissionName.ViewMap), cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Agv} は、ものを積んだまま止まっていますが、充電残量が少ないので、先に充電します。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string agv, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>優先度の高い搬送のために、まだ積んでいない AGV を付け替えた（docs/domain/dispatching.md「急ぎの搬送への付け替え」。選んだ理由をログに残す。基本の原則5）。</summary>
internal sealed partial class TransportReassignedNotifier(ILogger<TransportReassignedNotifier> logger, INoticeBoard notices) : IEventSubscriber<TransportReassigned>
{
    public Task HandleAsync(TransportReassigned integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        var (agv, released, transport) = (integrationEvent.Agv.ToString(), integrationEvent.Released.Value, integrationEvent.Transport.Value);
        Log(logger, agv, released, transport, m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostAsync(
            new("AGV を急ぎの搬送へ付け替えました", "AGV reassigned to an urgent transport"),
            new($"{agv} を、搬送 #{released} から優先度の高い搬送 #{transport} へ付け替えました。#{released} は割り当て待ちに戻しました。", $"{agv} was reassigned from transport #{released} to higher-priority transport #{transport}. #{released} is waiting for assignment again."),
            NoticeAudience.WithPermission(PermissionName.ViewTransports), cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "{Agv} を、搬送 #{Released} から優先度の高い搬送 #{Transport} へ付け替えました（空いている AGV がなく、#{Released} はまだ積んでいなかったため）。#{Released} は割り当て待ちに戻しました。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string agv, long released, long transport, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>運転状態を停止にしたとき、AGV を止める待機パネルも受け渡しパネルも空いていなかったので、その場で止めた。</summary>
internal sealed partial class NoParkingSpaceNotifier(ILogger<NoParkingSpaceNotifier> logger, INoticeBoard notices) : IEventSubscriber<NoParkingSpace>
{
    public Task HandleAsync(NoParkingSpace integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        Log(logger, integrationEvent.Agv.ToString(), m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostAsync(
            new("止める場所がなく、その場で止めました", "No stopping place, so the AGV stopped where it was"),
            new($"運転状態を停止にしたとき、{integrationEvent.Agv} を止める待機パネルも受け渡しパネルも空いていなかったので、その場で止めました。", $"When the system was stopped, no standby panel or transfer panel was free for {integrationEvent.Agv}, so it stopped where it was."),
            NoticeAudience.WithPermission(PermissionName.ViewMap), cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Agv} を止める待機パネルも受け渡しパネルも空いていないので、その場で止めました。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string agv, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>搬送の段階と合わない知らせが届いた（状態は変えていない）。</summary>
internal sealed partial class TransportReportMismatchedNotifier(ILogger<TransportReportMismatchedNotifier> logger, INoticeBoard notices) : IEventSubscriber<TransportReportMismatched>
{
    public Task HandleAsync(TransportReportMismatched integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        LocalizedText report = integrationEvent.Report switch
        {
            TransportReportKind.Arrived => new("AGV が着いた", "AGV arrived"),
            TransportReportKind.CarrierLowered => new("キャリアが下がった", "carrier lowered"),
            TransportReportKind.CarrierRaised => new("キャリアが上がった", "carrier raised"),
            TransportReportKind.TransferCompleted => new("受け渡しを終えた", "transfer completed"),
            _ => throw new InvalidOperationException($"想定していない搬送の知らせの種類です：{integrationEvent.Report}"),
        };
        Log(logger, integrationEvent.Transport.ToString(), integrationEvent.Requester, report.Japanese, m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostAsync(
            new("搬送の段階と合わない知らせを無視しました", "Report ignored because it did not match the transport step"),
            new($"搬送 #{integrationEvent.Transport} に、今の段階と合わない「{report.Japanese}」の知らせが届きました。搬送の状態は変えていません。", $"Transport #{integrationEvent.Transport} received the report \"{report.English}\", which does not match its current step. The transport was not changed."),
            NoticeAudience.WithPermission(PermissionName.ViewTransports), cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "搬送 {Transport}（要求元 {Requester}）に、段階と合わない「{Report}」の知らせが届いたので無視しました。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string transport, string requester, string report, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>
/// 知らない搬送（忘れた搬送など）に、遅れた取りやめや受け渡しの完了が届いたので、捨てた。ログに残すだけで、画面には出さない（2026-12-11 に決定）。
/// </summary>
internal sealed partial class UnknownTransportReportedLogger(ILogger<UnknownTransportReportedLogger> logger) : IEventSubscriber<UnknownTransportReported>
{
    public Task HandleAsync(UnknownTransportReported integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        var report = integrationEvent.Report switch
        {
            UnknownTransportReport.Cancel => "取りやめ",
            UnknownTransportReport.TransferCompleted => "受け渡しの完了",
            _ => throw new ArgumentOutOfRangeException(nameof(integrationEvent), integrationEvent.Report, "知らない知らせの種類です。"),
        };
        Log(logger, integrationEvent.Transport.Value, report, m.EventId, m.CorrelationId, m.CausationId);
        return Task.CompletedTask;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "知らない搬送 #{Transport}（終わってから忘れた搬送など）に「{Report}」が届いたので、捨てました。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, long transport, string report, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>割り当て待ちの搬送に、運べる AGV がいない（待ちはじめに1回）。</summary>
internal sealed partial class TransportUnassignableNotifier(ILogger<TransportUnassignableNotifier> logger, INoticeBoard notices) : IEventSubscriber<TransportUnassignable>
{
    public Task HandleAsync(TransportUnassignable integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        LocalizedText why = integrationEvent.Reason switch
        {
            UnassignableReason.NoAgvForCarrier => new($"キャリアの種類 {integrationEvent.Carrier} の AGV で、システムが動かせるもの（オートか割り当て停止）がいません。", $"No AGV with carrier type {integrationEvent.Carrier} can be moved by the system (automatic, or assignment stopped)."),
            UnassignableReason.NoAgvForSpecialTransfer => new($"キャリアの種類 {integrationEvent.Carrier} の AGV で、特殊消耗品受け渡しパネルを走れるものがいません。", $"No AGV with carrier type {integrationEvent.Carrier} can run on the special consumable transfer panels."),
            UnassignableReason.NoRoute => new($"キャリアの種類 {integrationEvent.Carrier} の AGV はいますが、どの AGV からも搬送元 {integrationEvent.Source} へ行けません。", $"There are AGVs with carrier type {integrationEvent.Carrier}, but none of them can reach the source {integrationEvent.Source}."),
            _ => throw new ArgumentOutOfRangeException(nameof(integrationEvent), integrationEvent.Reason, "知らないわけです。"),
        };
        Log(logger, integrationEvent.Transport.Value, why.Japanese, m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostWaitingAsync(
            new($"搬送 #{integrationEvent.Transport.Value} を運べる AGV がいません", $"No AGV can carry transport #{integrationEvent.Transport.Value}"),
            new($"{why.Japanese}運べる AGV がそろうまで、割り当てを待ちます。AGV と AGV の種類の登録、コントロールステータス、マップを確かめてください。", $"{why.English} It will wait for assignment until an AGV is available. Check the AGV registration, the control status, and the map."),
            NoticeAudience.WithPermission(PermissionName.ViewTransports), cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "搬送 #{Transport} を運べる AGV がいないので、割り当てを待ちます。{Why} EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, long transport, string why, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>受け渡しを始めてから決めた時間を過ぎても、終わらない（受け渡しごとに1回。そのまま待つ。基本の原則5）。</summary>
internal sealed partial class TransferOverdueNotifier(ILogger<TransferOverdueNotifier> logger, INoticeBoard notices) : IEventSubscriber<TransferOverdue>
{
    public Task HandleAsync(TransferOverdue integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        var partner = TransferEndpointNames.DisplayName(integrationEvent.Endpoint);
        LocalizedText side = integrationEvent.Side switch
        {
            TransferSide.Load => new("積み込み", "loading"),
            TransferSide.Unload => new("降ろし", "unloading"),
            _ => throw new ArgumentOutOfRangeException(nameof(integrationEvent), integrationEvent.Side, "知らない受け渡しの向きです。"),
        };
        var waited = WaitedText(integrationEvent.Waited);
        Log(logger, integrationEvent.Transport.Value, partner, side.Japanese, waited.Japanese, integrationEvent.Agv.Value, m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostWaitingAsync(
            new($"搬送 #{integrationEvent.Transport.Value} の受け渡しが終わりません", $"The transfer for transport #{integrationEvent.Transport.Value} has not finished"),
            new($"{partner} での{side.Japanese}を始めてから{waited.Japanese}たちましたが、完了の知らせがありません。{integrationEvent.Agv} はそのまま待ちます。{partner} の様子を確かめてください。", $"It has been {waited.English} since {side.English} started at {partner}, but completion has not been reported. {integrationEvent.Agv} will keep waiting. Check {partner}."),
            NoticeAudience.WithPermission(PermissionName.ViewTransports), cancellationToken);
    }

    /// <summary>待った時間を、分か秒で書く。</summary>
    private static LocalizedText WaitedText(TimeSpan waited) =>
        waited.Ticks % TimeSpan.TicksPerMinute == 0
            ? new($"{(long)waited.TotalMinutes}分", $"{(long)waited.TotalMinutes} min")
            : new($"{(long)Math.Ceiling(waited.TotalSeconds)}秒", $"{(long)Math.Ceiling(waited.TotalSeconds)} s");

    [LoggerMessage(Level = LogLevel.Warning, Message = "搬送 #{Transport} の受け渡し（{Partner} での{Side}）が、{Waited}を過ぎても終わりません。{Agv} はそのまま待ちます。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, long transport, string partner, string side, string waited, string agv, Guid eventId, string correlationId, Guid? causationId);
}
