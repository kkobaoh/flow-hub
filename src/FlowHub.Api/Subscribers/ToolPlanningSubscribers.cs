using FlowHub.BuildingBlocks.Contracts;
using FlowHub.ToolPlanning.Contracts;

namespace FlowHub.Api;

// 消耗品の搬送計画（FlowHub.ToolPlanning）のイベントの購読者。登録は Subscriptions.cs の ApiSubscriptions.Register に書く。

/// <summary>搬送計画が、搬送かプレートを頼んだ。そう選んだわけをログに残す（画面では知らせない。2026-12-05 に決定）。</summary>
internal sealed partial class PlanningDecidedLogger(ILogger<PlanningDecidedLogger> logger) : IEventSubscriber<PlanningDecided>
{
    public Task HandleAsync(PlanningDecided integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        Log(logger, integrationEvent.Decision, integrationEvent.Reason, m.EventId, m.CorrelationId, m.CausationId);
        return Task.CompletedTask;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "{Decision}。選んだわけ：{Reason} EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string decision, string reason, Guid eventId, string correlationId, Guid? causationId);
}
