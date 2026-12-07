using FlowHub.BuildingBlocks;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Consumables.Contracts;
using FlowHub.Equipment.Contracts;

namespace FlowHub.Consumables.Tests;

/// <summary>補充の頼みを無視する。</summary>
internal sealed class IgnoringReplenishment : IUpstreamGateway
{
    public Task NotifyEmptyPlatesShortAsync(StationSerialNumber station, PlateTypeId plateType, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task RequestReplenishmentAsync(VarietyId variety, int quantity, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task NotifySetupErrorAsync(DeviceSerialNumber device, VarietyId variety, CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>公開したイベントを覚えておく。</summary>
internal sealed class EventRecorder : IEventPublisher
{
    public List<IIntegrationEvent> Published { get; } = [];

    public Task PublishAsync<TEvent>(TEvent integrationEvent, CancellationToken cancellationToken)
        where TEvent : IIntegrationEvent
    {
        Published.Add(integrationEvent);
        return Task.CompletedTask;
    }
}

/// <summary>公開したイベントを捨てる。</summary>
internal sealed class IgnoringPublisher : IEventPublisher
{
    public Task PublishAsync<TEvent>(TEvent integrationEvent, CancellationToken cancellationToken)
        where TEvent : IIntegrationEvent => Task.CompletedTask;
}

/// <summary>空のプレートの知らせに付ける番号を、1ずつ増やして出す（テストのあいだで重ならない）。</summary>
internal static class ReportNumbers
{
    private static long _last;

    public static EmptyPlatesReportNumber Next() => EmptyPlatesReportNumber.From(Interlocked.Increment(ref _last));
}
