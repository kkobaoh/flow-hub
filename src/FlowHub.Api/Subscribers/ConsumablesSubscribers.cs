using FlowHub.Api.Composition;
using FlowHub.Identity.Contracts;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Consumables.Contracts;
using FlowHub.Notifications.Contracts;

namespace FlowHub.Api;

// 消耗品の管理（FlowHub.Consumables）のイベントの購読者。登録は Subscriptions.cs の ApiSubscriptions.Register に書く。

/// <summary>受け渡しの完了を記録に残したが、配車へ伝えられなかった（届け直しで伝え直す。2026-12-21）。</summary>
internal sealed partial class TransferCompletionNotRelayedNotifier(ILogger<TransferCompletionNotRelayedNotifier> logger, INoticeBoard notices) : IEventSubscriber<TransferCompletionNotRelayed>
{
    public Task HandleAsync(TransferCompletionNotRelayed integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        Log(logger, integrationEvent.Transport.ToString(), integrationEvent.Detail, m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostAsync(
            new("受け渡しの完了を配車へ伝えられませんでした", "Transfer completion could not be passed to dispatching"),
            new($"搬送 {integrationEvent.Transport} の受け渡しの完了を、消耗品の所在には残しましたが、配車へ伝えられませんでした（{integrationEvent.Detail}）。受け渡しの相手が同じ完了を届け直したら、伝え直します。搬送が進まないときは、搬送の一覧で確かめてください。", $"The completed transfer for transport {integrationEvent.Transport} was recorded in the consumable locations, but it could not be passed to dispatching (see the server log). It will be passed on when the other side reports the same completion again. If the transport does not progress, check it in the transport list."),
            NoticeAudience.WithPermission(PermissionName.ViewTransports), cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "搬送 {Transport} の受け渡しの完了を、配車へ伝えられませんでした：{Detail}。届け直しで伝え直します。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string transport, string detail, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>受け渡しの完了の通知の ID が、頼んだものと食い違った（所在は通知を正として更新した）。</summary>
internal sealed partial class TransferMismatchedNotifier(ILogger<TransferMismatchedNotifier> logger, INoticeBoard notices) : IEventSubscriber<TransferMismatched>
{
    public Task HandleAsync(TransferMismatched integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        var missing = NoticeText.List(integrationEvent.Missing);
        var unexpected = NoticeText.List(integrationEvent.Unexpected);
        var unknown = NoticeText.List(integrationEvent.UnknownIds);
        Log(logger, integrationEvent.Transport.ToString(), missing.Japanese, unexpected.Japanese, unknown.Japanese, m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostAsync(
            new("受け渡しの ID が食い違いました", "Transferred IDs did not match"),
            new($"搬送 #{integrationEvent.Transport} の受け渡しで、頼んだのに入っていなかった消耗品：{missing.Japanese}、頼んでいないのに入っていた消耗品：{unexpected.Japanese}、登録されていない ID：{unknown.Japanese}。所在は通知のとおりに更新しました。現物を確かめてください。", $"In the transfer for transport #{integrationEvent.Transport}: requested but missing: {missing.English}; not requested but included: {unexpected.English}; unregistered IDs: {unknown.English}. Locations were updated as reported. Check the actual items."),
            NoticeAudience.WithPermission(PermissionName.ViewConsumables), cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "搬送 {Transport} の受け渡しの ID が食い違いました。入っていなかった：{Missing}、頼んでいない：{Unexpected}、未登録：{Unknown}。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string transport, string missing, string unexpected, string unknown, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>装置からの通知が、記録と食い違った（所在は通知を正として更新した）。</summary>
internal sealed partial class DeviceReportMismatchedNotifier(ILogger<DeviceReportMismatchedNotifier> logger, INoticeBoard notices) : IEventSubscriber<DeviceReportMismatched>
{
    public Task HandleAsync(DeviceReportMismatched integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        LocalizedText report = integrationEvent.Report switch
        {
            DeviceReportKind.TakenIntoProcessing => new("加工部に取り込んだ", "taken into the processing section"),
            DeviceReportKind.ReturnedToStocker => new("ストッカーに戻した", "returned to the stocker"),
            DeviceReportKind.StoredInStocker => new("ストッカーに入れた", "stored in the stocker"),
            DeviceReportKind.ReturnedToPlate => new("プレートの置き場所に戻した", "returned to the plate place"),
            _ => throw new InvalidOperationException($"想定していない装置の通知の種類です：{integrationEvent.Report}"),
        };
        var ids = NoticeText.List(integrationEvent.Mismatched);
        Log(logger, integrationEvent.Device.ToString(), report.Japanese, ids.Japanese, m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostAsync(
            new("装置の通知が記録と食い違いました", "Device report did not match the records"),
            new($"装置 {integrationEvent.Device} の「{report.Japanese}」の通知が、記録と食い違いました（{ids.Japanese}）。所在は通知のとおりに更新しました。現物を確かめてください。", $"The report \"{report.English}\" from device {integrationEvent.Device} did not match the records ({ids.English}). Locations were updated as reported. Check the actual items."),
            NoticeAudience.WithPermission(PermissionName.ViewDevices), cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "装置 {Device} の「{Report}」の通知が記録と食い違いました：{Ids}。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string device, string report, string ids, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>ステーションからの知らせが、記録と食い違った（所在は知らせを正として更新した）。</summary>
internal sealed partial class StationReportMismatchedNotifier(ILogger<StationReportMismatchedNotifier> logger, INoticeBoard notices) : IEventSubscriber<StationReportMismatched>
{
    public Task HandleAsync(StationReportMismatched integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        LocalizedText report = integrationEvent.Report switch
        {
            StationReportKind.Read => new("ID の読み取り", "ID read"),
            StationReportKind.Shipped => new("出庫", "shipment"),
            StationReportKind.Discarded => new("廃棄品の排出", "discarded item removal"),
            _ => throw new InvalidOperationException($"想定していないステーションの知らせの種類です：{integrationEvent.Report}"),
        };
        var ids = NoticeText.List(integrationEvent.Mismatched);
        Log(logger, integrationEvent.Station.ToString(), report.Japanese, ids.Japanese, m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostAsync(
            new("ステーションの知らせが記録と食い違いました", "Station report did not match the records"),
            new($"ステーション {integrationEvent.Station} の{report.Japanese}の知らせが、記録と食い違いました（{ids.Japanese}）。所在は知らせのとおりに更新しました。現物を確かめてください。", $"The {report.English} report from station {integrationEvent.Station} did not match the records ({ids.English}). Locations were updated as reported. Check the actual items."),
            NoticeAudience.WithPermission(PermissionName.ViewStation), cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "ステーション {Station} の{Report}の知らせが記録と食い違いました：{Ids}。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string station, string report, string ids, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>装置での受け渡しの許可を、出さずに断った（搬送は受け渡し待ちのまま止まる）。</summary>
internal sealed partial class TransferPermissionRefusedNotifier(ILogger<TransferPermissionRefusedNotifier> logger, INoticeBoard notices) : IEventSubscriber<TransferPermissionRefused>
{
    public Task HandleAsync(TransferPermissionRefused integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        LocalizedText because = integrationEvent.Reason switch
        {
            TransferRefusalReason.NotEnoughFreeSlots => new("ストッカーに空いているスロットが足りない", "the stocker does not have enough free slots"),
            TransferRefusalReason.NotInStocker => new("回収する消耗品が記録上ストッカーにない", "the consumables to collect are not in the stocker according to the records"),
            _ => throw new InvalidOperationException($"想定していない断った理由です：{integrationEvent.Reason}"),
        };
        var ids = NoticeText.List(integrationEvent.Consumables);
        Log(logger, integrationEvent.Transport.ToString(), integrationEvent.Device.ToString(), because.Japanese, ids.Japanese, m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostAsync(
            new("受け渡しの許可を出せません", "Transfer cannot be permitted"),
            new($"搬送 #{integrationEvent.Transport} の装置 {integrationEvent.Device} での受け渡しは、{because.Japanese}ので許可を出していません（{ids.Japanese}）。搬送は受け渡し待ちのまま止まっています。装置のストッカーを確かめてください。", $"The transfer for transport #{integrationEvent.Transport} at device {integrationEvent.Device} has not been permitted because {because.English} ({ids.English}). The transport is stopped, waiting for the transfer. Check the device's stocker."),
            NoticeAudience.WithPermission(PermissionName.ViewConsumables), cancellationToken); // 物（消耗品）の閲覧の人へ（ワークの許可を出さなかったときと同じ。2026-12-16）
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "搬送 {Transport} の装置 {Device} での受け渡しは、{Because}ので許可を出していません：{Ids}。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string transport, string device, string because, string ids, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>装置から、記録ではプレートのない置き場所へ回収の指示が来た（記録と食い違っている）。</summary>
internal sealed partial class UnrecordedPlateReportedNotifier(ILogger<UnrecordedPlateReportedNotifier> logger, INoticeBoard notices) : IEventSubscriber<UnrecordedPlateReported>
{
    public Task HandleAsync(UnrecordedPlateReported integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        var device = integrationEvent.Device;
        var place = integrationEvent.Place;
        var audience = NoticeAudience.WithPermission(PermissionName.ViewDevices);
        switch (integrationEvent.Report)
        {
            case UnrecordedPlateReport.RecoveryInstruction:
                Log(logger, device.ToString(), place, m.EventId, m.CorrelationId, m.CausationId);
                LocalizedText recoveryAction = integrationEvent.Recorded
                    ? new("装置の知らせを正として、プレートがあるものとして記録を直し、回収します（載っているものは、わかりません）。", "Going by the device's report, the record was corrected to show a plate there, and it will be collected (what is on it is unknown).")
                    : new("置き場所の設定がなく、プレートの種類がわからないので、記録は変えていません。装置と記録を確かめてください。", "The place is not configured, so the plate type is unknown and the records were not changed. Check the device and the records.");
                return notices.PostAsync(
                    new("記録にないプレートの回収の指示がありました", "Collection requested for a plate not in the records"),
                    new($"装置 {device} から、置き場所{place} のプレートの回収の指示がありましたが、記録ではその置き場所にプレートがありません。{recoveryAction.Japanese}", $"Device {device} asked for the plate at place {place} to be collected, but the records show no plate there. {recoveryAction.English}"),
                    audience, cancellationToken);
            case UnrecordedPlateReport.ReturnedToPlate:
                LogReturned(logger, device.ToString(), place, m.EventId, m.CorrelationId, m.CausationId);
                LocalizedText returnAction = integrationEvent.Recorded
                    ? new("装置の知らせを正として、プレートがあるものとして記録を直し、戻した消耗品をそのプレートに載せました。", "Going by the device's report, the record was corrected to show a plate there, and the returned consumables were placed on it.")
                    : new("置き場所の設定がなく、プレートの種類がわからないので、記録は変えず、戻した消耗品を所在不明にしました。装置と記録を確かめてください。", "The place is not configured, so the plate type is unknown. The records were not changed, and the returned consumables were marked as location unknown. Check the device and the records.");
                return notices.PostAsync(
                    new("記録にないプレートの置き場所に戻しました", "Consumables returned to a plate not in the records"),
                    new($"装置 {device} が、加工部の消耗品を置き場所{place} に戻しましたが、記録ではその置き場所にプレートがありません。{returnAction.Japanese}", $"Device {device} returned consumables from the processing section to place {place}, but the records show no plate there. {returnAction.English}"),
                    audience, cancellationToken);
            default:
                throw new ArgumentOutOfRangeException(nameof(integrationEvent), integrationEvent.Report, "知らない知らせの種類です。");
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "装置 {Device} から、プレートのない置き場所{Place} に回収の指示がありました。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string device, int place, Guid eventId, string correlationId, Guid? causationId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "装置 {Device} が、プレートのない置き場所{Place} に加工部の消耗品を戻しました。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void LogReturned(ILogger logger, string device, int place, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>外部（装置、ステーション、上位システム）との通信に失敗した（頼んだものとして扱う。ユーザーが相手を確かめる）。</summary>
internal sealed partial class ExternalCallFailedNotifier(ILogger<ExternalCallFailedNotifier> logger, INoticeBoard notices) : IEventSubscriber<ExternalCallFailed>
{
    public Task HandleAsync(ExternalCallFailed integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        LocalizedText partner = integrationEvent.Partner switch
        {
            DevicePartner device => new($"装置 {device.Device}", $"device {device.Device}"),
            StationPartner station => new($"ステーション {station.Station}", $"station {station.Station}"),
            UpstreamPartner => new("上位システム", "the host system"),
            _ => throw new InvalidOperationException($"知らない通信の相手です（{integrationEvent.Partner}）。"),
        };
        LocalizedText call = integrationEvent.Call switch
        {
            ExternalCall.TransferPermission => new("受け渡しの許可", "transfer permission"),
            ExternalCall.Shipment => new("出庫の頼み", "shipment request"),
            ExternalCall.Replenishment => new("補充の頼み", "replenishment request"),
            ExternalCall.SetupError => new("段取り替えのエラーの知らせ", "setup change error report"),
            ExternalCall.PlateRequest => new("プレートの頼み", "plate request"),
            _ => throw new InvalidOperationException($"知らない通信の中身です（{integrationEvent.Call}）。"),
        };
        Log(logger, partner.Japanese, call.Japanese, m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostAsync(
            new("外部との通信に失敗しました", "Communication with an external system failed"),
            new($"{partner.Japanese} への「{call.Japanese}」の通信に失敗しました（つながらないか、時間切れ）。届いたかわからないので、頼んだものとして扱い、出し直しません。相手を確かめてください。", $"Sending \"{call.English}\" to {partner.English} failed (no connection, or timed out). It may or may not have arrived, so it is treated as sent and will not be sent again. Check the other side."),
            NoticeAudience.WithPermission(PermissionName.ViewConsumables), cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Partner} への「{Call}」の通信に失敗しました。頼んだものとして扱います。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string partner, string call, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>装置の登録（Equipment）と消耗品の設定が、ずれたまま残った（ユーザーが装置を設定し直すか消す）。</summary>
internal sealed partial class DeviceRegistrationDivergedNotifier(ILogger<DeviceRegistrationDivergedNotifier> logger, INoticeBoard notices) : IEventSubscriber<DeviceRegistrationDiverged>
{
    public Task HandleAsync(DeviceRegistrationDiverged integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        var device = integrationEvent.Device.ToString();
        LocalizedText text = integrationEvent.Divergence switch
        {
            RegistrationDivergence.AddedWithoutSettings =>
                new($"装置 {device} を加えるときに、消耗品の設定を保存できず、装置の登録も取り消せませんでした。装置 {device} は、消耗品の設定（ストッカー、置き場所）のない装置として残っています。設定し直すか、消してください。", $"While adding device {device}, its consumable settings could not be saved and its registration could not be undone. Device {device} remains without consumable settings (stocker and places). Configure it again or delete it."),
            RegistrationDivergence.ChangedWithoutSettings =>
                new($"装置 {device} を変えるときに、消耗品の設定を保存できず、装置の登録（受け渡しパネル、装置の種類）も戻せませんでした。登録だけが変わり、消耗品の設定は前のままです。設定し直してください。", $"While changing device {device}, its consumable settings could not be saved and its registration (transfer panel and device type) could not be restored. Only the registration changed; the consumable settings are as before. Configure it again."),
            RegistrationDivergence.RemovedSettingsOnly =>
                new($"装置 {device} を消すときに、消耗品の設定は消しましたが、装置の登録から消せませんでした。装置 {device} は、消耗品の設定のない装置として残っています。もう一度消してください。", $"While deleting device {device}, its consumable settings were deleted but its registration could not be. Device {device} remains without consumable settings. Delete it again."),
            _ => throw new InvalidOperationException($"知らない、登録と設定のずれ方です（{integrationEvent.Divergence}）。"),
        };
        Log(logger, device, integrationEvent.Divergence.ToString(), m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostAsync(new("装置の登録と消耗品の設定がずれています", "Device registration and consumable settings are out of step"), text, NoticeAudience.WithPermission(PermissionName.ViewConsumables), cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "装置 {Device} の登録と消耗品の設定が、ずれたまま残りました（{Divergence}）。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string device, string divergence, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>ステーションの登録（Equipment）と消耗品の設定が、ずれたまま残った（ユーザーがステーションを設定し直すか消す）。</summary>
internal sealed partial class StationRegistrationDivergedNotifier(ILogger<StationRegistrationDivergedNotifier> logger, INoticeBoard notices) : IEventSubscriber<StationRegistrationDiverged>
{
    public Task HandleAsync(StationRegistrationDiverged integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        var station = integrationEvent.Station.ToString();
        LocalizedText text = integrationEvent.Divergence switch
        {
            RegistrationDivergence.AddedWithoutSettings =>
                new($"ステーション {station} を加えるときに、消耗品の設定を保存できず、ステーションの登録も取り消せませんでした。ステーション {station} は、扱う消耗品の種類のないステーションとして残っています。設定し直すか、消してください。", $"While adding station {station}, its consumable settings could not be saved and its registration could not be undone. Station {station} remains without any consumable types. Configure it again or delete it."),
            RegistrationDivergence.ChangedWithoutSettings =>
                new($"ステーション {station} を変えるときに、消耗品の設定を保存できず、ステーションの登録（受け渡しパネル）も戻せませんでした。登録だけが変わり、消耗品の設定は前のままです。設定し直してください。", $"While changing station {station}, its consumable settings could not be saved and its registration (transfer panel) could not be restored. Only the registration changed; the consumable settings are as before. Configure it again."),
            RegistrationDivergence.RemovedSettingsOnly =>
                new($"ステーション {station} を消すときに、消耗品の設定は消しましたが、ステーションの登録から消せませんでした。ステーション {station} は、扱う消耗品の種類のないステーションとして残っています。もう一度消してください。", $"While deleting station {station}, its consumable settings were deleted but its registration could not be. Station {station} remains without any consumable types. Delete it again."),
            _ => throw new InvalidOperationException($"知らない、登録と設定のずれ方です（{integrationEvent.Divergence}）。"),
        };
        Log(logger, station, integrationEvent.Divergence.ToString(), m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostAsync(new("ステーションの登録と消耗品の設定がずれています", "Station registration and consumable settings are out of step"), text, NoticeAudience.WithPermission(PermissionName.ViewConsumables), cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "ステーション {Station} の登録と消耗品の設定が、ずれたまま残りました（{Divergence}）。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string station, string divergence, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>消耗品の搬送を頼めずに、待っている（待っているわけを知らせる。基本の原則5）。</summary>
internal sealed partial class ConsumableTransportWaitingNotifier(ILogger<ConsumableTransportWaitingNotifier> logger, INoticeBoard notices) : IEventSubscriber<ConsumableTransportWaiting>
{
    public Task HandleAsync(ConsumableTransportWaiting integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        var ids = NoticeText.List(integrationEvent.Consumables.Select(c => c.Value));
        Log(logger, ids.Japanese, integrationEvent.Reason, m.EventId, m.CorrelationId, m.CausationId);
        LocalizedText reason = integrationEvent.Reason switch
        {
            TransportWaitReason.ReturnStationUnreachable => new("返すステーションに、どこも行けません。行けるようになるまで、搬送を頼まずに待ちます。", "No station to return them to can be reached. The transport will not be requested until one can be."),
            TransportWaitReason.DesignatedStationUnreachable => new("指名した消耗品が、装置へ行けないステーションにあります。行けるようになるまで、届けずに待ちます。", "The designated consumables are at a station with no route to the device. They will not be delivered until there is one."),
            TransportWaitReason.NoStationForAllKinds => new("積んだまま止まった AGV のものの種類をすべて扱うステーションがなく、返すステーションを決められません。積んだまま待ちます。ステーションの扱う消耗品の種類を確かめてください。", "No station handles all the types on the stopped AGV, so there is nowhere to return them. They stay on the AGV. Check the consumable types each station handles."),
            TransportWaitReason.NoStationForKind => new("回収する消耗品の種類を扱うステーションがなく、返すステーションを決められません。回収を頼まずに待ちます。ステーションの扱う消耗品の種類を確かめてください。", "No station handles the type to collect, so there is nowhere to return it. Collection will not be requested yet. Check the consumable types each station handles."),
            TransportWaitReason.HoldingAgvStopUnknown => new("積んだまま止まった AGV が、どこで止まるかわからないので、搬送を頼めません。積んだまま待ちます。AGV の位置を確かめてください（位置リセットなど）。", "It is not known where the AGV holding them will stop, so the transport cannot be requested. They stay on the AGV. Check the AGV position (reset it if needed)."),
            _ => throw new InvalidOperationException($"知らない待っているわけです（{integrationEvent.Reason}）。"),
        };
        return notices.PostWaitingAsync(
            new("消耗品の搬送を頼めずに待っています", "Consumable transport cannot be requested yet"),
            new($"消耗品 {ids.Japanese} の搬送を、頼めずに待っています。{reason.Japanese}", $"The transport of consumables {ids.English} is waiting. {reason.English}"),
            NoticeAudience.WithPermission(PermissionName.ViewConsumables), cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "消耗品 {Consumables} の搬送を頼めずに待っています（{Reason}）。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string consumables, TransportWaitReason reason, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>ストッカーに空きがなく、空きを作る回収もないので、届けられない（装置ごとに、詰まりはじめに1回。基本の原則5）。</summary>
internal sealed partial class StockerJammedNotifier(ILogger<StockerJammedNotifier> logger, INoticeBoard notices) : IEventSubscriber<StockerJammed>
{
    public Task HandleAsync(StockerJammed integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        var lacking = NoticeText.Counts(integrationEvent.Lacking.Select(l => (l.Variety, l.Count)));
        Log(logger, integrationEvent.Device.Value, lacking.Japanese, m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostWaitingAsync(
            new($"{integrationEvent.Device} のストッカーに空きがなく、届けられません", $"The stocker of {integrationEvent.Device} is full, so nothing can be delivered"),
            new($"{integrationEvent.Device} は {lacking.Japanese}足りませんが、ストッカーに空きがなく、空きを作る回収もありません（廃棄リクエストを待っています）。装置から廃棄リクエストを出すか、運用で空きを作ってください。", $"{integrationEvent.Device} is short of {lacking.English}, but its stocker has no free slot and no collection is planned to free one (waiting for a discard request). Send a discard request from the device, or free a slot by hand."),
            NoticeAudience.WithPermission(PermissionName.ViewConsumables), cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "装置 {Device} のストッカーに空きがなく、空きを作る回収もないので、{Lacking}届けられません。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string device, string lacking, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>プレートの搬送を頼めずに、待っている（待っているわけを知らせる。基本の原則5）。</summary>
internal sealed partial class PlateTransportWaitingNotifier(ILogger<PlateTransportWaitingNotifier> logger, INoticeBoard notices) : IEventSubscriber<PlateTransportWaiting>
{
    public Task HandleAsync(PlateTransportWaiting integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        Log(logger, integrationEvent.Device.ToString(), integrationEvent.Place, integrationEvent.Reason, m.EventId, m.CorrelationId, m.CausationId);
        LocalizedText reason = integrationEvent.Reason switch
        {
            PlateWaitReason.CarrierNotSet => new("プレートを運ぶキャリアの種類を、まだ決めていません。消耗品の構成の画面で決めてください。", "The carrier type for plates has not been chosen yet. Choose it on the consumable configuration screen."),
            PlateWaitReason.HeldPlateUnreachable => new("プレートを積んだまま止まった AGV から、届け先の装置にも、出したステーションにも行けません。行けるようになるまで、積んだまま待ちます。", "The AGV that stopped with the plate on board can reach neither the destination device nor the station it came from. The plate stays on the AGV until it can."),
            PlateWaitReason.ReturnStationUnreachable => new("回収するプレートを返すステーションに、どこも行けません。行けるようになるまで、回収を頼まずに待ちます。", "No station to return the plate to can be reached. Collection will not be requested until one can be."),
            PlateWaitReason.NoStationForKind => new("回収するプレートの消耗品の種類を扱うステーションがなく、返すステーションを決められません。ステーションの扱う消耗品の種類を確かめてください。", "No station handles the consumable type of the plate to collect, so there is nowhere to return it. Check the consumable types each station handles."),
            PlateWaitReason.ItemsInProcessing => new("回収するプレートから、加工部に取り込んでいる消耗品があります。すべてプレートに戻るまで、回収を頼まずに待ちます。", "Some consumables from the plate to collect are in the processing section. Collection will not be requested until they are all back on the plate."),
            PlateWaitReason.PlaceNeedsCheck => new("この置き場所に届けるプレートが所在不明になりました。置き場所を確かめてください。装置とストッカーの画面で確かめたことにするまで、プレートを頼まずに待ちます。", "The location of the plate for this place is unknown. Check the place. No plate will be requested until it is marked as checked on the device and stocker screen."),
            PlateWaitReason.HoldingAgvStopUnknown => new("プレートを積んだまま止まった AGV が、どこで止まるかわからないので、搬送を頼めません。積んだまま待ちます。AGV の位置を確かめてください（位置リセットなど）。", "It is not known where the AGV holding the plate will stop, so the transport cannot be requested. The plate stays on the AGV. Check the AGV position (reset it if needed)."),
            _ => throw new InvalidOperationException($"知らない待っているわけです（{integrationEvent.Reason}）。"),
        };
        return notices.PostWaitingAsync(
            new("プレートの搬送を頼めずに待っています", "Plate transport cannot be requested yet"),
            new($"装置 {integrationEvent.Device} の置き場所{integrationEvent.Place} のプレートの搬送を、頼めずに待っています。{reason.Japanese}", $"The transport of the plate at place {integrationEvent.Place} of device {integrationEvent.Device} is waiting. {reason.English}"),
            NoticeAudience.WithPermission(PermissionName.ViewDevices), cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "装置 {Device} の置き場所{Place} のプレートの搬送を頼めずに待っています（{Reason}）。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string device, int place, PlateWaitReason reason, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>ステーションに頼んだプレートに、決まった時間たっても応答もできた知らせもない（ユーザーに任せる）。</summary>
internal sealed partial class PlateRequestUnansweredNotifier(ILogger<PlateRequestUnansweredNotifier> logger, INoticeBoard notices) : IEventSubscriber<PlateRequestUnanswered>
{
    public Task HandleAsync(PlateRequestUnanswered integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        Log(logger, integrationEvent.Request.ToString(), integrationEvent.Station.ToString(), integrationEvent.Device.ToString(), integrationEvent.Place, m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostWaitingAsync(
            new("ステーションからプレートの応答がありません", "No response from the station about a plate"),
            new($"ステーション {integrationEvent.Station} に頼んだ、{integrationEvent.Device} の置き場所{integrationEvent.Place} のプレート（#{integrationEvent.Request}）に、応答もできた知らせもありません。ステーションを確かめてください。", $"Station {integrationEvent.Station} was asked for the plate (#{integrationEvent.Request}) for place {integrationEvent.Place} of {integrationEvent.Device}, but has neither responded nor reported it ready. Check the station."),
            NoticeAudience.WithPermission(PermissionName.ViewStation), cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "ステーション {Station} に頼んだプレート {Request}（{Device} の置き場所{Place}）に、応答がありません。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string request, string station, string device, int place, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>補充を頼んでから決めた時間たっても、その品種の補充が入庫されない（待ちはじめから決めた時間がたったときに1回。頼みが失われたおそれがある）。</summary>
internal sealed partial class ReplenishmentOverdueNotifier(ILogger<ReplenishmentOverdueNotifier> logger, INoticeBoard notices) : IEventSubscriber<ReplenishmentOverdue>
{
    public Task HandleAsync(ReplenishmentOverdue integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        Log(logger, integrationEvent.Variety.ToString(), integrationEvent.Outstanding, integrationEvent.WaitingSince, m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostWaitingAsync(
            new("補充が入庫されません", "Replenishment has not arrived"),
            new($"品種 {integrationEvent.Variety} の補充を頼んでから、決めた時間がたっても入庫されていません（まだ入庫されていない数：{integrationEvent.Outstanding}個）。頼みが失われたおそれがあります。上位システムを確かめてください。届かないとわかったら、ステーションの画面でその品種の待ちの数を 0 に戻すと、次の判断で足りない数をまた頼みます。", $"The replenishment of variety {integrationEvent.Variety} has not arrived within the set time (still missing: {integrationEvent.Outstanding}). The request may have been lost. Check the host system. If it will not arrive, set the waiting count for that variety back to 0 on the station screen; what is missing will then be requested again."),
            NoticeAudience.WithPermission(PermissionName.ViewStation), cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "品種 {Variety} の補充を頼んでから、決めた時間がたっても入庫されていません（まだ入庫されていない数 {Outstanding}、待ちはじめ {WaitingSince}）。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string variety, int outstanding, DateTimeOffset waitingSince, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>出庫を頼んでから決めた時間たっても、出た知らせが来ない（頼んだ時刻から決めた時間がたったときに1回。頼みが失われたおそれがある）。</summary>
internal sealed partial class ShipmentOverdueNotifier(ILogger<ShipmentOverdueNotifier> logger, INoticeBoard notices) : IEventSubscriber<ShipmentOverdue>
{
    public Task HandleAsync(ShipmentOverdue integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        Log(logger, integrationEvent.Consumable.ToString(), integrationEvent.Station.ToString(), integrationEvent.RequestedAt, m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostWaitingAsync(
            new("頼んだ出庫が終わりません", "Requested shipment has not finished"),
            new($"ステーション {integrationEvent.Station} に消耗品 {integrationEvent.Consumable} の出庫を頼んでから、決めた時間がたっても、出た知らせが来ません。頼みが失われたおそれがあります。ステーションを確かめてください。出ないとわかったら、ステーションの画面で出庫の頼みを取り消すと、また届けたり、もう一度出庫を頼んだりできます。", $"Station {integrationEvent.Station} was asked to ship consumable {integrationEvent.Consumable}, but has not reported it within the set time. The request may have been lost. Check the station. If it will not be shipped, cancel the shipment request on the station screen; the consumable can then be delivered, or its shipment requested again."),
            NoticeAudience.WithPermission(PermissionName.ViewStation), cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "ステーション {Station} に消耗品 {Consumable} の出庫を頼んでから、決めた時間がたっても出た知らせが来ません（頼んだ時刻 {RequestedAt}）。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string consumable, string station, DateTimeOffset requestedAt, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>
/// 画面で知らせた空のプレートの不足を、外の相手の組へ伝える（外の相手へは送らない。仮の相手の組では、知らせを見た人が空のプレートを足すまねをする）。
/// </summary>
internal sealed class EmptyPlatesShortToPartners(Composition.IExternalPartners partners) : IEventSubscriber<PlateShortageNoticed>
{
    public async Task HandleAsync(PlateShortageNoticed integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        foreach (var station in integrationEvent.Lack.StationsWithoutEmptyPlate)
        {
            await partners.NoticeEmptyPlatesShortAsync(station, integrationEvent.PlateType).ConfigureAwait(false);
        }
    }
}

/// <summary>置き場所に届けるプレートが、どのステーションでも作れない（足りなくなったときに1回）。</summary>
internal sealed partial class PlateShortageNoticedNotifier(ILogger<PlateShortageNoticedNotifier> logger, INoticeBoard notices) : IEventSubscriber<PlateShortageNoticed>
{
    public Task HandleAsync(PlateShortageNoticed integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        var lack = integrationEvent.Lack;
        var parts = new List<LocalizedText>();
        if (lack.Varieties.Count > 0)
        {
            parts.Add(NoticeText.Counts(lack.Varieties.Select(v => (v.Variety, v.Count))));
        }

        if (lack.StationsWithoutEmptyPlate.Count > 0)
        {
            var stations = NoticeText.List(lack.StationsWithoutEmptyPlate);
            parts.Add(new($"空のプレート（{stations.Japanese}）", $"empty plates ({stations.English})"));
        }

        LocalizedText what = parts.Count == 0
            ? new("載せるもの", "items to put on it")
            : new(string.Join("と、", parts.Select(part => part.Japanese)), string.Join(", and ", parts.Select(part => part.English)));
        Log(logger, integrationEvent.Device.ToString(), integrationEvent.Place, what.Japanese, m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostWaitingAsync(
            new("プレートを作れません", "Plate cannot be made"),
            new($"{integrationEvent.Device} の置き場所{integrationEvent.Place} に届けるプレートを、どのステーションでも作れません。{what.Japanese}が足りません。足りるようになったら、頼みます。", $"No station can make the plate for place {integrationEvent.Place} of {integrationEvent.Device}. Short of: {what.English}. It will be requested when there is enough."),
            NoticeAudience.WithPermission(PermissionName.ViewStation), cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Device} の置き場所{Place} のプレートを作れません（{What}が足りない）。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string device, int place, string what, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>ステーションがプレートに載せたと知らせてきたものが、頼んだ中身と合わない（知らせのとおりに届ける）。</summary>
internal sealed partial class PlateContentsMismatchedNotifier(ILogger<PlateContentsMismatchedNotifier> logger, INoticeBoard notices) : IEventSubscriber<PlateContentsMismatched>
{
    public Task HandleAsync(PlateContentsMismatched integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        var ids = NoticeText.List(integrationEvent.Made);
        Log(logger, integrationEvent.Request.ToString(), integrationEvent.Station.ToString(), ids.Japanese, m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostAsync(
            new("プレートの中身が頼んだものと違います", "Plate contents differ from the request"),
            new($"ステーション {integrationEvent.Station} が作ったプレート（#{integrationEvent.Request}）に載せた消耗品（{ids.Japanese}）が、頼んだ品種や個数と合いません。知らせのとおりに届けます。", $"The consumables ({ids.English}) that station {integrationEvent.Station} put on the plate (#{integrationEvent.Request}) do not match the requested varieties or quantities. The plate will be delivered as reported."),
            NoticeAudience.WithPermission(PermissionName.ViewStation), cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "ステーション {Station} のプレート {Request} の中身が頼んだものと違います：{Ids}。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string request, string station, string ids, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>
/// ステーションに出す消耗品を頼んだが、その品種はこの回は届けない。ログには毎回残し、画面ではステーションと品種ごとに、うまくいくまで1回だけ知らせる。
/// </summary>
internal sealed partial class StationPickFailedNotifier(ILogger<StationPickFailedNotifier> logger, INoticeBoard notices) : IEventSubscriber<StationPickFailed>
{
    public Task HandleAsync(StationPickFailed integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        var varieties = NoticeText.List(integrationEvent.Varieties);
        var returned = NoticeText.List(integrationEvent.Returned);
        (LocalizedText title, LocalizedText detail) = integrationEvent.Problem switch
        {
            StationPickProblem.NoAnswer => (
                new LocalizedText("ステーションから、出す消耗品の返事がありません", "The station did not answer which consumables to release"),
                new LocalizedText($"{integrationEvent.Station} に {varieties.Japanese} を出すよう頼みましたが、決まった時間のうちに返事がありませんでした。この回は届けません（次の判断で、また頼みます）。ステーションを確かめてください。", $"{integrationEvent.Station} was asked to release {varieties.English} but did not answer in time. They will not be delivered this time (they will be requested again at the next check). Check the station.")),
            StationPickProblem.Undeliverable => (
                new LocalizedText("ステーションが、届けられない消耗品を返しました", "The station answered with consumables that cannot be delivered"),
                new LocalizedText($"{integrationEvent.Station} が出すと返した消耗品（{returned.Japanese}）は、記録上届けられないもの（そのステーションにない、要確認、予約済み、品種が違う、数が合わない など）なので、{varieties.Japanese} はこの回は届けません。ステーションと記録を確かめてください。", $"According to the records, the consumables {integrationEvent.Station} offered ({returned.English}) cannot be delivered (for example: not at that station, needs checking, reserved, wrong variety, or wrong quantity), so {varieties.English} will not be delivered this time. Check the station and the records.")),
            _ => throw new ArgumentOutOfRangeException(nameof(integrationEvent), integrationEvent.Problem, "知らないわけです。"),
        };
        Log(logger, integrationEvent.Station.ToString(), varieties.Japanese, integrationEvent.Problem.ToString(), returned.Japanese, m.EventId, m.CorrelationId, m.CausationId);
        return integrationEvent.FirstTime ? notices.PostAsync(title, detail, NoticeAudience.WithPermission(PermissionName.ViewStation), cancellationToken) : Task.CompletedTask;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "ステーション {Station} に出す消耗品を頼みましたが、{Varieties} はこの回は届けません（{Problem}。返った ID：{Returned}）。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string station, string varieties, string problem, string returned, Guid eventId, string correlationId, Guid? causationId);
}
