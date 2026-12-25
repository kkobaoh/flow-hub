using FlowHub.Api.Composition;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.HostLink.Contracts;
using FlowHub.Identity.Contracts;
using FlowHub.Notifications.Contracts;

namespace FlowHub.Api;

// 上位との連携（FlowHub.HostLink）のイベントの購読者。登録は Subscriptions.cs の ApiSubscriptions.Register に書く。

/// <summary>
/// 上位へ届く前の報告が、ためる上限を超えたので、古いものから捨てた（上位は、問い合わせで今の様子と突き合わせる。docs/domain/host-link.md「上位への報告」）。
/// </summary>
internal sealed partial class HostReportsDroppedNotifier(ILogger<HostReportsDroppedNotifier> logger, INoticeBoard notices) : IEventSubscriber<HostReportsDropped>
{
    public Task HandleAsync(HostReportsDropped integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        Log(logger, integrationEvent.Count, integrationEvent.FirstSequence, integrationEvent.LastSequence, m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostAsync(
            new("上位への報告を捨てました", "Reports to the host system were discarded"),
            new($"上位システムへ届く前の報告が、ためておく上限（設定の {FlowHubSettings.HostReportCapacityKey}）を超えたので、古いものから {integrationEvent.Count} 件（連番 {integrationEvent.FirstSequence}〜{integrationEvent.LastSequence}）を捨てました。上位システムとつながったら、上位システムの側で、今の様子と突き合わせてください。", $"The unsent reports to the host system exceeded the storage limit ({FlowHubSettings.HostReportCapacityKey}), so the oldest {integrationEvent.Count} (sequence numbers {integrationEvent.FirstSequence} to {integrationEvent.LastSequence}) were discarded. When the host system is connected again, compare it with the current state on the host side."),
            NoticeAudience.WithPermission(PermissionName.ViewTransports),
            cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "上位への報告を、上限を超えたので {Count} 件捨てました（連番 {First}〜{Last}）。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, int count, long first, long last, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>
/// 上位へ報告を送れなくなった・また送れるようになった（送れないあいだも、受けた搬送は最後まで運び、報告はためておく。勝手にスタンドアロンへは切り替えない）。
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
                new("上位へ報告を送れるようになりました", "Reports to the host system are being sent again"),
                new("上位システムへ、また報告が届くようになりました。ためておいた報告を、順に送ります。", "Reports are reaching the host system again. The stored reports are being sent in order."),
                NoticeAudience.WithPermission(PermissionName.ViewTransports),
                cancellationToken);
        }

        LogLost(logger, integrationEvent.Detail, m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostAsync(
            new("上位へ報告を送れません", "Reports cannot be sent to the host system"),
            new($"上位システムへ報告が届きません（{integrationEvent.Detail}）。受けた搬送は最後まで運び、報告はためておいて、届くようになったら順に送ります。上位システムとの通信を確かめてください。", "Reports are not reaching the host system (see the server log). Accepted transports will be carried out to the end, and reports are stored and sent in order once the connection is back. Check the connection to the host system."),
            NoticeAudience.WithPermission(PermissionName.ViewTransports),
            cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "上位へ報告を送れません：{Detail} EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void LogLost(ILogger logger, string detail, Guid eventId, string correlationId, Guid? causationId);

    [LoggerMessage(Level = LogLevel.Information, Message = "上位へ、また報告を送れるようになりました。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void LogConnected(ILogger logger, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>
/// 上位の頼みを、配車へ頼まずに待たせた（コネクテッド：搬送先の装置が受け入れできない、搬送元の装置の加工が終わっていない）。
/// 待っているわけは、上位へ報告し、画面の見える化（<c>workWatch</c>）に出すので、ここでは、判断のわけをログに残す（基本の原則5）。
/// </summary>
internal sealed partial class HostTransportHeldBackLogger(ILogger<HostTransportHeldBackLogger> logger) : IEventSubscriber<HostTransportHeldBack>
{
    public Task HandleAsync(HostTransportHeldBack integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        Log(logger, integrationEvent.Command.Value, integrationEvent.Work.Value, integrationEvent.Reason, integrationEvent.Detail, m.EventId, m.CorrelationId, m.CausationId);
        return Task.CompletedTask;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "上位の頼み {Command}（ワーク {Work}）を、配車へ頼まずに待たせます（{Reason}）。わけ：{Detail} EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string command, string work, HostWaitingReason reason, string detail, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>
/// 先回りの判断をした（コネクテッド：見積もった、寄せ始めた、待っている、やめた）。寄せている AGV と、加工が終わる見込みは、画面の見える化（<c>workWatch</c>）に
/// 出すので、ここでは、判断のわけをログに残す（基本の原則5。先回りは空の AGV を寄せるだけなので、画面のメッセージには出さない）。
/// </summary>
internal sealed partial class HostPrepositionChangedLogger(ILogger<HostPrepositionChangedLogger> logger) : IEventSubscriber<HostPrepositionChanged>
{
    public Task HandleAsync(HostPrepositionChanged integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        Log(logger, integrationEvent.Device.Value, integrationEvent.Work.Value, integrationEvent.Step, integrationEvent.Detail, m.EventId, m.CorrelationId, m.CausationId);
        return Task.CompletedTask;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "装置 {Device}（ワーク {Work}）の先回り（{Step}）：{Detail} EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string device, string work, HostPrepositionStep step, string detail, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>
/// セルとしての窓口（上位とつなぐインテグレーテッド）が、判断をした（上位の入庫の指定を受けるか断るか、入庫の前に覚えた指定を当てるか、画面からの指定、
/// 指定の取り消し、上位からのスタートを受けるか断るか、停止）。判断のわけを、ログに残す（基本の原則5。上位へは、答えと報告で伝えている）。
/// </summary>
internal sealed partial class HostCellDecidedLogger(ILogger<HostCellDecidedLogger> logger) : IEventSubscriber<HostCellDecided>
{
    public Task HandleAsync(HostCellDecided integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        Log(logger, integrationEvent.Kind, integrationEvent.Subject, integrationEvent.Why, m.EventId, m.CorrelationId, m.CausationId);
        return Task.CompletedTask;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "セルとしての窓口の判断（{Kind}）：{Subject}：{Why} EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, HostCellDecisionKind kind, string subject, string why, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>
/// 待たせていた上位の頼みを、配車へ頼んだ（コネクテッド）。選んだわけをログに残す。待っていた知らせが来ないまま、待たせる期限を過ぎて運ぶときは、
/// ふつうでない動きなので、画面のメッセージでも知らせる（上位へは、上位との連携が、警報として報告する。docs/domain/host-link.md「待たせる期限」。基本の原則5）。
/// </summary>
internal sealed partial class HostTransportReleasedNotifier(ILogger<HostTransportReleasedNotifier> logger, INoticeBoard notices) : IEventSubscriber<HostTransportReleased>
{
    public Task HandleAsync(HostTransportReleased integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        switch (integrationEvent.Basis)
        {
            case HostReleaseBasis.SignalsReady:
                Log(logger, integrationEvent.Command.Value, integrationEvent.Work.Value, integrationEvent.Detail, m.EventId, m.CorrelationId, m.CausationId);
                return Task.CompletedTask;
            case HostReleaseBasis.HoldLimitPassed:
                LogHoldLimitPassed(logger, integrationEvent.Command.Value, integrationEvent.Work.Value, integrationEvent.Detail, m.EventId, m.CorrelationId, m.CausationId);
                return notices.PostAsync(
                    new("待たせる期限を過ぎたので、装置の知らせを待たずに運びます", "Hold time limit passed, so it will be transported without waiting for the device"),
                    new($"上位システムの頼み {integrationEvent.Command}（ワーク {integrationEvent.Work}）は、装置の知らせを待っていましたが、待たせる期限（設定の {TimeoutSetting.HostHoldLimitKey}）を過ぎたので、知らせを待たずに運びます。受け渡しの許可を装置が出さなければ、そこで待ちます。装置の知らせが届いているか、確かめてください。わけ：{integrationEvent.Detail}", $"Host request {integrationEvent.Command} (workpiece {integrationEvent.Work}) was waiting for a report from the device, but the hold time limit ({TimeoutSetting.HostHoldLimitKey}) passed, so it will be transported without it. If the device does not permit the transfer, it will wait there. Check whether the device's reports are arriving."),
                    NoticeAudience.WithPermission(PermissionName.ViewTransports),
                    cancellationToken);
            default:
                throw new InvalidOperationException($"知らない、配車へ頼むことにしたもとです（{integrationEvent.Basis}）。");
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "待たせていた上位の頼み {Command}（ワーク {Work}）を、配車へ頼みました。わけ：{Detail} EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string command, string work, string detail, Guid eventId, string correlationId, Guid? causationId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "待たせていた上位の頼み {Command}（ワーク {Work}）を、待たせる期限を過ぎたので、装置の知らせを待たずに配車へ頼みました。わけ：{Detail} EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void LogHoldLimitPassed(ILogger logger, string command, string work, string detail, Guid eventId, string correlationId, Guid? causationId);
}
