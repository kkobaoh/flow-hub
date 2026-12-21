using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Application;
using FlowHub.Equipment.Contracts;
using FlowHub.Equipment.Domain;

namespace FlowHub.Equipment.Tests;

/// <summary>公開されたイベントを、公開された順に覚える（同時に公開されても崩れない）。</summary>
internal sealed class RecordingPublisher : IEventPublisher
{
    private readonly Lock _lock = new();
    private readonly List<IIntegrationEvent> _published = [];

    public IReadOnlyList<IIntegrationEvent> Published
    {
        get
        {
            lock (_lock)
            {
                return [.. _published];
            }
        }
    }

    public Task PublishAsync<TEvent>(TEvent integrationEvent, CancellationToken cancellationToken)
        where TEvent : IIntegrationEvent
    {
        lock (_lock)
        {
            _published.Add(integrationEvent);
        }

        return Task.CompletedTask;
    }
}

/// <summary>受け渡しの相手に許可を出すポートの偽物。出した許可を覚える。送れないことにもできる。</summary>
internal sealed class RecordingGateway : ITransferGateway
{
    public bool Fail { get; set; }

    public List<(TransferPartner Partner, TransportId Transport, TransferSide Side, TransferContents Contents)> Grants { get; } = [];

    /// <summary>許可を送るときに受け取ったトークン（送った順）。</summary>
    public List<CancellationToken> Tokens { get; } = [];

    public Task GrantTransferAsync(TransferPartner partner, TransportId transport, TransferSide side, TransferContents contents, CancellationToken cancellationToken)
    {
        Grants.Add((partner, transport, side, contents));
        Tokens.Add(cancellationToken);
        return Fail ? throw new IOException("送れません。") : Task.CompletedTask;
    }
}

/// <summary>何も残さない保存先の偽物。<see cref="Fail"/> を立てているあいだは、保存も削除も失敗する。</summary>
internal sealed class FailingEquipmentRepository : IEquipmentRepository
{
    public bool Fail { get; set; }

    public Task<EquipmentRegistrations> LoadAsync(CancellationToken cancellationToken) => Task.FromResult(EquipmentRegistrations.Empty);

    public Task SaveAsync(DeviceRegistration device, CancellationToken cancellationToken) => WriteAsync();

    public Task DeleteAsync(DeviceSerialNumber device, CancellationToken cancellationToken) => WriteAsync();

    public Task SaveAsync(StationRegistration station, CancellationToken cancellationToken) => WriteAsync();

    public Task DeleteAsync(StationSerialNumber station, CancellationToken cancellationToken) => WriteAsync();

    public Task SaveAsync(LoaderRegistration loader, CancellationToken cancellationToken) => WriteAsync();

    public Task DeleteAsync(LoaderSerialNumber loader, CancellationToken cancellationToken) => WriteAsync();

    private Task WriteAsync() => Fail ? Task.FromException(new IOException("保存できません。")) : Task.CompletedTask;
}
