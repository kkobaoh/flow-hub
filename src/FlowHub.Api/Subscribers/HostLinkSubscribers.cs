using FlowHub.Api.Composition;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.HostLink.Contracts;
using FlowHub.Identity.Contracts;
using FlowHub.Notifications.Contracts;

namespace FlowHub.Api;

// 上位との連携（FlowHub.HostLink）のイベントの購読者。登録は Subscriptions.cs の ApiSubscriptions.Register に書く。

/// <summary>
/// 上位へ届く前の報告が、ためる上限を超えたので、古いものから捨てた（上位は、問い合わせで今の様子と突き合わせる。docs/domain.md「上位への報告」）。
/// </summary>
internal sealed partial class HostReportsDroppedNotifier(ILogger<HostReportsDroppedNotifier> logger, INoticeBoard notices) : IEventSubscriber<HostReportsDropped>
{
    public Task HandleAsync(HostReportsDropped integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        Log(logger, integrationEvent.Count, integrationEvent.FirstSequence, integrationEvent.LastSequence, m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostAsync(
            "上位への報告を捨てました",
            $"上位システムへ届く前の報告が、ためておく上限（設定の {FlowHubSettings.HostReportCapacityKey}）を超えたので、古いものから {integrationEvent.Count} 件（連番 {integrationEvent.FirstSequence}〜{integrationEvent.LastSequence}）を捨てました。上位システムとつながったら、上位システムの側で、今の様子と突き合わせてください。",
            NoticeAudience.WithPermission(PermissionName.ViewTransports),
            cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "上位への報告を、上限を超えたので {Count} 件捨てました（連番 {First}〜{Last}）。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, int count, long first, long last, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>
/// 上位へ報告を送れなくなった・また送れるようになった（送れないあいだも、受けた搬送は最後まで運び、報告はためておく。勝手に「連携しない」へは切り替えない）。
/// </summary>
internal sealed partial class HostConnectionChangedNotifier(ILogger<HostConnectionChangedNotifier> logger, INoticeBoard notices) : IEventSubscriber<HostConnectionChanged>
{
    public Task HandleAsync(HostConnectionChanged integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        if (integrationEvent.Connected)
        {
            LogConnected(logger, m.EventId, m.CorrelationId, m.CausationId);
            return notices.PostAsync(
                "上位へ報告を送れるようになりました",
                "上位システムへ、また報告が届くようになりました。ためておいた報告を、順に送ります。",
                NoticeAudience.WithPermission(PermissionName.ViewTransports),
                cancellationToken);
        }

        LogLost(logger, integrationEvent.Detail, m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostAsync(
            "上位へ報告を送れません",
            $"上位システムへ報告が届きません（{integrationEvent.Detail}）。受けた搬送は最後まで運び、報告はためておいて、届くようになったら順に送ります。上位システムとの通信を確かめてください。",
            NoticeAudience.WithPermission(PermissionName.ViewTransports),
            cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "上位へ報告を送れません：{Detail} EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void LogLost(ILogger logger, string detail, Guid eventId, string correlationId, Guid? causationId);

    [LoggerMessage(Level = LogLevel.Information, Message = "上位へ、また報告を送れるようになりました。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void LogConnected(ILogger logger, Guid eventId, string correlationId, Guid? causationId);
}
