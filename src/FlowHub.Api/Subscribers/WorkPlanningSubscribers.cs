using System.Globalization;
using FlowHub.Equipment.Contracts;
using FlowHub.Identity.Contracts;
using FlowHub.WorkPlanning.Contracts;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Notifications.Contracts;

namespace FlowHub.Api;

// ワークの搬送計画（FlowHub.WorkPlanning）のイベントの購読者。登録は Subscriptions.cs の ApiSubscriptions.Register に書く。

/// <summary>ワークの搬送計画が、ワークの搬送を頼んだ。そう選んだわけをログに残す（画面では知らせない。消耗品と同じ）。</summary>
internal sealed partial class WorkTransportRequestedLogger(ILogger<WorkTransportRequestedLogger> logger) : IEventSubscriber<WorkTransportRequested>
{
    public Task HandleAsync(WorkTransportRequested integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        var decision = $"搬送 #{integrationEvent.Transport}：ワーク {integrationEvent.Work} を {TransferPartnerReference.DisplayName(integrationEvent.From)} から {TransferPartnerReference.DisplayName(integrationEvent.To)} へ";
        var reason = string.Create(CultureInfo.InvariantCulture, $"受け入れできる運ぶ先のうち一番近い（{integrationEvent.DistanceMillimeters} mm、{integrationEvent.PulledAt:yyyy-MM-dd HH:mm:ss} に受け入れできると知らせた）");
        Log(logger, decision, reason, m.EventId, m.CorrelationId, m.CausationId);
        return Task.CompletedTask;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "{Decision}。選んだわけ：{Reason} EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string decision, string reason, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>ワークの搬送を頼めずに待っている（待ち始めたときに1回、わけを知らせる。基本の原則5）。</summary>
internal sealed partial class WorkTransportWaitingNotifier(ILogger<WorkTransportWaitingNotifier> logger, INoticeBoard notices) : IEventSubscriber<WorkTransportWaiting>
{
    public Task HandleAsync(WorkTransportWaiting integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        var reason = ReasonText(integrationEvent.Reason);
        Log(logger, integrationEvent.Work.Value, reason, m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostWaitingAsync(
            "ワークを運べません",
            $"ワーク {integrationEvent.Work} を運べずに待っています。{reason}",
            NoticeAudience.WithPermission(PermissionName.ViewWorks),
            cancellationToken);
    }

    internal static string ReasonText(WorkTransportWaitingReason reason) => reason switch
    {
        WorkTransportWaitingReason.CarrierNotSet => "このワークの形を運ぶキャリアの種類を、まだ決めていません。消耗品の構成の「装置のワーク」タブで決めてください。",
        WorkTransportWaitingReason.DestinationsUnreachable => "受け入れできる運ぶ先へ、どれも行けません。マップを確かめてください。",
        WorkTransportWaitingReason.PlaceNotRegistered => "ワークのいる場所か運ぶ先が、登録にありません（受け渡しパネルがわかりません）。消耗品の構成の画面を確かめてください。",
        _ => throw new ArgumentOutOfRangeException(nameof(reason), reason, "知らない、待っているわけです。"),
    };

    [LoggerMessage(Level = LogLevel.Warning, Message = "ワーク {Work} を運べずに待っています：{Reason} EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string work, string reason, Guid eventId, string correlationId, Guid? causationId);
}
