using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Consumables.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.Identity.Contracts;
using FlowHub.Notifications.Contracts;

namespace FlowHub.Api;

// 消耗品の管理の入れ物の記録（消耗品のスタンダード）のイベントの購読者。登録は Subscriptions.cs の ApiSubscriptions.Register に書く。
// ワークの受け渡しの知らせ（WorksSubscribers.cs）と同じ並びで、上位への報告に加えて、画面でも知らせる（基本の原則5）。

/// <summary>受け渡しの完了で、約束と違う入れ物の ID が届いた（約束した入れ物は所在不明にした）。</summary>
internal sealed partial class ContainerTransferMismatchedNotifier(ILogger<ContainerTransferMismatchedNotifier> logger, INoticeBoard notices) : IEventSubscriber<ContainerTransferMismatched>
{
    public Task HandleAsync(ContainerTransferMismatched integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        Log(logger, integrationEvent.Transport.ToString(), integrationEvent.Expected.Value, integrationEvent.Reported.Value, m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostAsync(
            new("受け渡した入れ物の ID が約束と違います", "Transferred container ID was not the expected one"),
            new($"搬送 #{integrationEvent.Transport} で、入れ物 {integrationEvent.Expected} を受け渡すはずが、{integrationEvent.Reported} と知らされました。{integrationEvent.Expected} を所在不明にし、上位システムへ報告しました。現物を確かめてください。", $"Transport #{integrationEvent.Transport} was to transfer container {integrationEvent.Expected}, but {integrationEvent.Reported} was reported. {integrationEvent.Expected} was marked as location unknown and reported to the host system. Check the actual container."),
            NoticeAudience.WithPermission(PermissionName.ViewConsumables),
            cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "搬送 {Transport} で受け渡した入れ物の ID が約束と違います（約束 {Expected}、知らせ {Reported}）。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string transport, string expected, string reported, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>入れ物を所在不明にした（所在が変わったうち、所在不明になったときだけ知らせる）。</summary>
internal sealed partial class ContainerLostNotifier(ILogger<ContainerLostNotifier> logger, INoticeBoard notices) : IEventSubscriber<ContainerLocationChanged>
{
    public Task HandleAsync(ContainerLocationChanged integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        if (integrationEvent.After is not ContainerLost { Reason: var lostReason })
        {
            return Task.CompletedTask; // 積んだ、降ろした、人が直した（知らせない）
        }

        var m = integrationEvent.Metadata;
        LocalizedText reason = ReasonText(lostReason);
        Log(logger, integrationEvent.Container.Value, reason.Japanese, m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostAsync(
            new("入れ物の所在がわからなくなりました", "Container location is unknown"),
            new($"入れ物 {integrationEvent.Container} の所在がわからなくなったので、運びません（{reason.Japanese}）。現物を確かめ、消耗品の検索と手入力の画面の入れ物の一覧で、所在を直すか取り除いてください。", $"The location of container {integrationEvent.Container} is unknown, so it will not be transported ({reason.English}). Check the actual container, then correct its location or remove it in the container list on the consumable search and manual entry screen."),
            NoticeAudience.WithPermission(PermissionName.ViewConsumables),
            cancellationToken);
    }

    internal static LocalizedText ReasonText(ContainerLostReason reason) => reason switch
    {
        ContainerLostReason.IdMismatch => new("受け渡しで、約束と違う入れ物の ID が届きました", "an unexpected container ID was reported at the transfer"),
        ContainerLostReason.TransferInterrupted => new("受け渡しの途中で、搬送を取りやめました", "the transport was canceled during the transfer"),
        ContainerLostReason.Restarted => new("AGV の中にあったまま、システムを再起動しました", "the system was restarted while it was on an AGV"),
        _ => throw new ArgumentOutOfRangeException(nameof(reason), reason, "知らない、所在不明のわけです。"),
    };

    [LoggerMessage(Level = LogLevel.Warning, Message = "入れ物 {Container} の所在がわからなくなりました：{Reason}。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string container, string reason, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>記録と合わないので、入れ物の受け渡しの許可を出さなかった（搬送は受け渡し待ちのまま止まる）。</summary>
internal sealed partial class ContainerTransferNotGrantedNotifier(ILogger<ContainerTransferNotGrantedNotifier> logger, INoticeBoard notices) : IEventSubscriber<ContainerTransferNotGranted>
{
    public Task HandleAsync(ContainerTransferNotGranted integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        LocalizedText reason = integrationEvent.Reason switch
        {
            ContainerTransferRefusal.RequestUnreadable => new("運ぶものか受け渡しの相手が読めません", "The items to transport or the transfer partner cannot be read"),
            ContainerTransferRefusal.ContainerNotFound => new("その入れ物の記録がありません", "There is no record of that container"),
            ContainerTransferRefusal.ContainerNotThere => new("その入れ物が、記録では受け渡しの相手のところにありません", "According to the records, that container is not at the transfer partner"),
            _ => throw new ArgumentOutOfRangeException(nameof(integrationEvent), integrationEvent.Reason, "知らない、許可を出さなかったわけです。"),
        };
        var partner = TransferPartnerReference.DisplayName(integrationEvent.Partner);
        Log(logger, integrationEvent.Transport.ToString(), integrationEvent.Cargo, partner, reason.Japanese, m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostAsync(
            new("入れ物の受け渡しの許可を出しませんでした", "Container transfer was not permitted"),
            new($"搬送 #{integrationEvent.Transport}（入れ物 {integrationEvent.Cargo}、{partner}）の受け渡しの許可を出しませんでした。{reason.Japanese}。搬送は受け渡しを待ったまま止まっています。現物を確かめ、搬送を取りやめてください。", $"The transfer for transport #{integrationEvent.Transport} (container {integrationEvent.Cargo}, {partner}) was not permitted. {reason.English}. The transport is stopped, waiting for the transfer. Check the actual container and cancel the transport."),
            NoticeAudience.WithPermission(PermissionName.ViewConsumables),
            cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "搬送 {Transport}（入れ物 {Cargo}、{Partner}）の受け渡しの許可を出しませんでした：{Reason}。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string transport, string cargo, string partner, string reason, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>ステーションか装置へ、入れ物の受け渡しの許可を送れなかった（送り直さない）。</summary>
internal sealed partial class ContainerTransferGrantFailedNotifier(ILogger<ContainerTransferGrantFailedNotifier> logger, INoticeBoard notices) : IEventSubscriber<ContainerTransferGrantFailed>
{
    public Task HandleAsync(ContainerTransferGrantFailed integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        Log(logger, integrationEvent.Transport.ToString(), integrationEvent.Container.Value, integrationEvent.Partner, integrationEvent.Error, m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostAsync(
            new("入れ物の受け渡しの許可を送れませんでした", "Container transfer permission could not be sent"),
            new($"搬送 #{integrationEvent.Transport}（入れ物 {integrationEvent.Container}）の受け渡しの許可を、{integrationEvent.Partner} へ送れませんでした（{integrationEvent.Error}）。届いたかわからないので、送り直しません。{integrationEvent.Partner} を確かめてください。", $"The transfer permission for transport #{integrationEvent.Transport} (container {integrationEvent.Container}) could not be sent to {integrationEvent.Partner} (see the server log). It may or may not have arrived, so it will not be sent again. Check {integrationEvent.Partner}."),
            NoticeAudience.WithPermission(PermissionName.ViewConsumables),
            cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "搬送 {Transport}（入れ物 {Container}）の受け渡しの許可を {Partner} へ送れませんでした：{Error}。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string transport, string container, string partner, string error, Guid eventId, string correlationId, Guid? causationId);
}
