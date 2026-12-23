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
            "受け渡しの完了を配車へ伝えられませんでした",
            $"搬送 {integrationEvent.Transport} の受け渡しの完了を、消耗品の所在には残しましたが、配車へ伝えられませんでした（{integrationEvent.Detail}）。受け渡しの相手が同じ完了を届け直したら、伝え直します。搬送が進まないときは、搬送の一覧で確かめてください。",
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
        var missing = Join(integrationEvent.Missing);
        var unexpected = Join(integrationEvent.Unexpected);
        var unknown = Join(integrationEvent.UnknownIds);
        Log(logger, integrationEvent.Transport.ToString(), missing, unexpected, unknown, m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostAsync(
            "受け渡しの ID が食い違いました",
            $"搬送 #{integrationEvent.Transport} の受け渡しで、頼んだのに入っていなかった消耗品：{missing}、頼んでいないのに入っていた消耗品：{unexpected}、登録されていない ID：{unknown}。所在は通知のとおりに更新しました。現物を確かめてください。",
            NoticeAudience.WithPermission(PermissionName.ViewConsumables), cancellationToken);
    }

    private static string Join(IReadOnlyList<ConsumableId> ids) => ids.Count == 0 ? "なし" : string.Join("、", ids);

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
        var report = integrationEvent.Report switch
        {
            DeviceReportKind.TakenIntoProcessing => "加工部に取り込んだ",
            DeviceReportKind.ReturnedToStocker => "ストッカーに戻した",
            DeviceReportKind.StoredInStocker => "ストッカーに入れた",
            DeviceReportKind.ReturnedToPlate => "プレートの置き場所に戻した",
            _ => throw new InvalidOperationException($"想定していない装置の通知の種類です：{integrationEvent.Report}"),
        };
        var ids = string.Join("、", integrationEvent.Mismatched);
        Log(logger, integrationEvent.Device.ToString(), report, ids, m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostAsync(
            "装置の通知が記録と食い違いました",
            $"装置 {integrationEvent.Device} の「{report}」の通知が、記録と食い違いました（{ids}）。所在は通知のとおりに更新しました。現物を確かめてください。",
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
        var report = integrationEvent.Report switch
        {
            StationReportKind.Read => "ID の読み取り",
            StationReportKind.Shipped => "出庫",
            StationReportKind.Discarded => "廃棄品の排出",
            _ => throw new InvalidOperationException($"想定していないステーションの知らせの種類です：{integrationEvent.Report}"),
        };
        var ids = string.Join("、", integrationEvent.Mismatched);
        Log(logger, integrationEvent.Station.ToString(), report, ids, m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostAsync(
            "ステーションの知らせが記録と食い違いました",
            $"ステーション {integrationEvent.Station} の{report}の知らせが、記録と食い違いました（{ids}）。所在は知らせのとおりに更新しました。現物を確かめてください。",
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
        var because = integrationEvent.Reason switch
        {
            TransferRefusalReason.NotEnoughFreeSlots => "ストッカーに空いているスロットが足りない",
            TransferRefusalReason.NotInStocker => "回収する消耗品が記録上ストッカーにない",
            _ => throw new InvalidOperationException($"想定していない断った理由です：{integrationEvent.Reason}"),
        };
        var ids = string.Join("、", integrationEvent.Consumables);
        Log(logger, integrationEvent.Transport.ToString(), integrationEvent.Device.ToString(), because, ids, m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostAsync(
            "受け渡しの許可を出せません",
            $"搬送 #{integrationEvent.Transport} の装置 {integrationEvent.Device} での受け渡しは、{because}ので許可を出していません（{ids}）。搬送は受け渡し待ちのまま止まっています。装置のストッカーを確かめてください。",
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
                var recoveryAction = integrationEvent.Recorded
                    ? "装置の知らせを正として、プレートがあるものとして記録を直し、回収します（載っているものは、わかりません）。"
                    : "置き場所の設定がなく、プレートの種類がわからないので、記録は変えていません。装置と記録を確かめてください。";
                return notices.PostAsync(
                    "記録にないプレートの回収の指示がありました",
                    $"装置 {device} から、置き場所{place} のプレートの回収の指示がありましたが、記録ではその置き場所にプレートがありません。{recoveryAction}",
                    audience, cancellationToken);
            case UnrecordedPlateReport.ReturnedToPlate:
                LogReturned(logger, device.ToString(), place, m.EventId, m.CorrelationId, m.CausationId);
                var returnAction = integrationEvent.Recorded
                    ? "装置の知らせを正として、プレートがあるものとして記録を直し、戻した消耗品をそのプレートに載せました。"
                    : "置き場所の設定がなく、プレートの種類がわからないので、記録は変えず、戻した消耗品を所在不明にしました。装置と記録を確かめてください。";
                return notices.PostAsync(
                    "記録にないプレートの置き場所に戻しました",
                    $"装置 {device} が、加工部の消耗品を置き場所{place} に戻しましたが、記録ではその置き場所にプレートがありません。{returnAction}",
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
        var partner = integrationEvent.Partner switch
        {
            DevicePartner device => $"装置 {device.Device}",
            StationPartner station => $"ステーション {station.Station}",
            UpstreamPartner => "上位システム",
            _ => throw new InvalidOperationException($"知らない通信の相手です（{integrationEvent.Partner}）。"),
        };
        var call = integrationEvent.Call switch
        {
            ExternalCall.TransferPermission => "受け渡しの許可",
            ExternalCall.Shipment => "出庫の頼み",
            ExternalCall.Replenishment => "補充の頼み",
            ExternalCall.SetupError => "段取り替えのエラーの知らせ",
            ExternalCall.PlateRequest => "プレートの頼み",
            _ => throw new InvalidOperationException($"知らない通信の中身です（{integrationEvent.Call}）。"),
        };
        Log(logger, partner, call, m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostAsync(
            "外部との通信に失敗しました",
            $"{partner} への「{call}」の通信に失敗しました（つながらないか、時間切れ）。届いたかわからないので、頼んだものとして扱い、出し直しません。相手を確かめてください。",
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
        var text = integrationEvent.Divergence switch
        {
            RegistrationDivergence.AddedWithoutSettings =>
                $"装置 {device} を加えるときに、消耗品の設定を保存できず、装置の登録も取り消せませんでした。装置 {device} は、消耗品の設定（ストッカー、置き場所）のない装置として残っています。設定し直すか、消してください。",
            RegistrationDivergence.ChangedWithoutSettings =>
                $"装置 {device} を変えるときに、消耗品の設定を保存できず、装置の登録（受け渡しパネル、装置の種類）も戻せませんでした。登録だけが変わり、消耗品の設定は前のままです。設定し直してください。",
            RegistrationDivergence.RemovedSettingsOnly =>
                $"装置 {device} を消すときに、消耗品の設定は消しましたが、装置の登録から消せませんでした。装置 {device} は、消耗品の設定のない装置として残っています。もう一度消してください。",
            _ => throw new InvalidOperationException($"知らない、登録と設定のずれ方です（{integrationEvent.Divergence}）。"),
        };
        Log(logger, device, integrationEvent.Divergence.ToString(), m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostAsync("装置の登録と消耗品の設定がずれています", text, NoticeAudience.WithPermission(PermissionName.ViewConsumables), cancellationToken);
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
        var text = integrationEvent.Divergence switch
        {
            RegistrationDivergence.AddedWithoutSettings =>
                $"ステーション {station} を加えるときに、消耗品の設定を保存できず、ステーションの登録も取り消せませんでした。ステーション {station} は、扱う消耗品の種類のないステーションとして残っています。設定し直すか、消してください。",
            RegistrationDivergence.ChangedWithoutSettings =>
                $"ステーション {station} を変えるときに、消耗品の設定を保存できず、ステーションの登録（受け渡しパネル）も戻せませんでした。登録だけが変わり、消耗品の設定は前のままです。設定し直してください。",
            RegistrationDivergence.RemovedSettingsOnly =>
                $"ステーション {station} を消すときに、消耗品の設定は消しましたが、ステーションの登録から消せませんでした。ステーション {station} は、扱う消耗品の種類のないステーションとして残っています。もう一度消してください。",
            _ => throw new InvalidOperationException($"知らない、登録と設定のずれ方です（{integrationEvent.Divergence}）。"),
        };
        Log(logger, station, integrationEvent.Divergence.ToString(), m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostAsync("ステーションの登録と消耗品の設定がずれています", text, NoticeAudience.WithPermission(PermissionName.ViewConsumables), cancellationToken);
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
        var ids = string.Join("、", integrationEvent.Consumables.Select(c => c.Value));
        Log(logger, ids, integrationEvent.Reason, m.EventId, m.CorrelationId, m.CausationId);
        var reason = integrationEvent.Reason switch
        {
            TransportWaitReason.ReturnStationUnreachable => "返すステーションに、どこも行けません。行けるようになるまで、搬送を頼まずに待ちます。",
            TransportWaitReason.DesignatedStationUnreachable => "指名した消耗品が、装置へ行けないステーションにあります。行けるようになるまで、届けずに待ちます。",
            TransportWaitReason.NoStationForAllKinds => "積んだまま止まった AGV のものの種類をすべて扱うステーションがなく、返すステーションを決められません。積んだまま待ちます。ステーションの扱う消耗品の種類を確かめてください。",
            TransportWaitReason.NoStationForKind => "回収する消耗品の種類を扱うステーションがなく、返すステーションを決められません。回収を頼まずに待ちます。ステーションの扱う消耗品の種類を確かめてください。",
            TransportWaitReason.HoldingAgvStopUnknown => "積んだまま止まった AGV が、どこで止まるかわからないので、搬送を頼めません。積んだまま待ちます。AGV の位置を確かめてください（位置リセットなど）。",
            _ => throw new InvalidOperationException($"知らない待っているわけです（{integrationEvent.Reason}）。"),
        };
        return notices.PostWaitingAsync(
            "消耗品の搬送を頼めずに待っています",
            $"消耗品 {ids} の搬送を、頼めずに待っています。{reason}",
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
        var lacking = string.Join("、", integrationEvent.Lacking.Select(l => $"{l.Variety} が{l.Count}個"));
        Log(logger, integrationEvent.Device.Value, lacking, m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostWaitingAsync(
            $"{integrationEvent.Device} のストッカーに空きがなく、届けられません",
            $"{integrationEvent.Device} は {lacking}足りませんが、ストッカーに空きがなく、空きを作る回収もありません（廃棄リクエストを待っています）。装置から廃棄リクエストを出すか、運用で空きを作ってください。",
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
        var reason = integrationEvent.Reason switch
        {
            PlateWaitReason.CarrierNotSet => "プレートを運ぶキャリアの種類を、まだ決めていません。消耗品の構成の画面で決めてください。",
            PlateWaitReason.HeldPlateUnreachable => "プレートを積んだまま止まった AGV から、届け先の装置にも、出したステーションにも行けません。行けるようになるまで、積んだまま待ちます。",
            PlateWaitReason.ReturnStationUnreachable => "回収するプレートを返すステーションに、どこも行けません。行けるようになるまで、回収を頼まずに待ちます。",
            PlateWaitReason.NoStationForKind => "回収するプレートの消耗品の種類を扱うステーションがなく、返すステーションを決められません。ステーションの扱う消耗品の種類を確かめてください。",
            PlateWaitReason.ItemsInProcessing => "回収するプレートから、加工部に取り込んでいる消耗品があります。すべてプレートに戻るまで、回収を頼まずに待ちます。",
            PlateWaitReason.PlaceNeedsCheck => "この置き場所に届けるプレートが所在不明になりました。置き場所を確かめてください。装置とストッカーの画面で確かめたことにするまで、プレートを頼まずに待ちます。",
            PlateWaitReason.HoldingAgvStopUnknown => "プレートを積んだまま止まった AGV が、どこで止まるかわからないので、搬送を頼めません。積んだまま待ちます。AGV の位置を確かめてください（位置リセットなど）。",
            _ => throw new InvalidOperationException($"知らない待っているわけです（{integrationEvent.Reason}）。"),
        };
        return notices.PostWaitingAsync(
            "プレートの搬送を頼めずに待っています",
            $"装置 {integrationEvent.Device} の置き場所{integrationEvent.Place} のプレートの搬送を、頼めずに待っています。{reason}",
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
            "ステーションからプレートの応答がありません",
            $"ステーション {integrationEvent.Station} に頼んだ、{integrationEvent.Device} の置き場所{integrationEvent.Place} のプレート（#{integrationEvent.Request}）に、応答もできた知らせもありません。ステーションを確かめてください。",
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
            "補充が入庫されません",
            $"品種 {integrationEvent.Variety} の補充を頼んでから、決めた時間がたっても入庫されていません（まだ入庫されていない数：{integrationEvent.Outstanding}個）。頼みが失われたおそれがあります。上位システムを確かめてください。届かないとわかったら、ステーションの画面でその品種の待ちの数を 0 に戻すと、次の判断で足りない数をまた頼みます。",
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
            "頼んだ出庫が終わりません",
            $"ステーション {integrationEvent.Station} に消耗品 {integrationEvent.Consumable} の出庫を頼んでから、決めた時間がたっても、出た知らせが来ません。頼みが失われたおそれがあります。ステーションを確かめてください。出ないとわかったら、ステーションの画面で出庫の頼みを取り消すと、また届けたり、もう一度出庫を頼んだりできます。",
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
        var parts = new List<string>();
        if (lack.Varieties.Count > 0)
        {
            parts.Add(string.Join("、", lack.Varieties.Select(v => $"{v.Variety} が{v.Count}個")));
        }

        if (lack.StationsWithoutEmptyPlate.Count > 0)
        {
            parts.Add($"空のプレート（{string.Join("、", lack.StationsWithoutEmptyPlate)}）");
        }

        var what = parts.Count == 0 ? "載せるもの" : string.Join("と、", parts);
        Log(logger, integrationEvent.Device.ToString(), integrationEvent.Place, what, m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostWaitingAsync(
            "プレートを作れません",
            $"{integrationEvent.Device} の置き場所{integrationEvent.Place} に届けるプレートを、どのステーションでも作れません。{what}が足りません。足りるようになったら、頼みます。",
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
        var ids = string.Join("、", integrationEvent.Made);
        Log(logger, integrationEvent.Request.ToString(), integrationEvent.Station.ToString(), ids, m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostAsync(
            "プレートの中身が頼んだものと違います",
            $"ステーション {integrationEvent.Station} が作ったプレート（#{integrationEvent.Request}）に載せた消耗品（{ids}）が、頼んだ品種や個数と合いません。知らせのとおりに届けます。",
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
        var varieties = string.Join("、", integrationEvent.Varieties.Select(v => v.ToString()));
        var returned = integrationEvent.Returned.Count == 0 ? "なし" : string.Join("、", integrationEvent.Returned.Select(id => id.ToString()));
        var (title, detail) = integrationEvent.Problem switch
        {
            StationPickProblem.NoAnswer => (
                "ステーションから、出す消耗品の返事がありません",
                $"{integrationEvent.Station} に {varieties} を出すよう頼みましたが、決まった時間のうちに返事がありませんでした。この回は届けません（次の判断で、また頼みます）。ステーションを確かめてください。"),
            StationPickProblem.Undeliverable => (
                "ステーションが、届けられない消耗品を返しました",
                $"{integrationEvent.Station} が出すと返した消耗品（{returned}）は、記録上届けられないもの（そのステーションにない、要確認、予約済み、品種が違う、数が合わない など）なので、{varieties} はこの回は届けません。ステーションと記録を確かめてください。"),
            _ => throw new ArgumentOutOfRangeException(nameof(integrationEvent), integrationEvent.Problem, "知らないわけです。"),
        };
        Log(logger, integrationEvent.Station.ToString(), varieties, integrationEvent.Problem.ToString(), returned, m.EventId, m.CorrelationId, m.CausationId);
        return integrationEvent.FirstTime ? notices.PostAsync(title, detail, NoticeAudience.WithPermission(PermissionName.ViewStation), cancellationToken) : Task.CompletedTask;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "ステーション {Station} に出す消耗品を頼みましたが、{Varieties} はこの回は届けません（{Problem}。返った ID：{Returned}）。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string station, string varieties, string problem, string returned, Guid eventId, string correlationId, Guid? causationId);
}
