using FlowHub.Consumables.Application;
using FlowHub.Consumables.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using Microsoft.EntityFrameworkCore;

namespace FlowHub.Consumables.Infrastructure;

/// <summary>入れ物の記録の保存場所（DB。スキーマ consumables の containers）。</summary>
internal sealed class DbContainerStore(Func<ConsumablesDbContext> createContext) : IContainerStore
{
    private const string Station = "station";
    private const string Device = "device";
    private const string Agv = "agv";
    private const string Lost = "lost";

    public async Task<IReadOnlyList<ContainerRecord>> LoadAsync(CancellationToken cancellationToken)
    {
        await using var context = createContext();
        var rows = await context.Containers.AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. rows.OrderBy(r => r.Id, StringComparer.Ordinal).Select(ToRecord)];
    }

    public async Task SaveAsync(ContainerRecord record, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(record);
        await using var context = createContext();
        var row = await context.Containers.FindAsync([record.Id.Value], cancellationToken).ConfigureAwait(false);
        if (row is null)
        {
            row = new ContainerRow { Id = record.Id.Value };
            context.Containers.Add(row);
        }

        row.Kind = record.Kind.Value;
        row.RegisteredAtUtcTicks = record.RegisteredAt.UtcTicks;
        (row.Location, row.Place, row.LoadedBy, row.LostReason) = record.Location switch
        {
            ContainerAt { Place: StationContainerPlace station } => (Station, station.SerialNumber.Value, (long?)null, (string?)null),
            ContainerAt { Place: DeviceContainerPlace device } => (Device, device.SerialNumber.Value, null, null),
            ContainerInAgv { LoadedBy: var transport } => (Agv, null, transport.Value, null),
            ContainerLost { Reason: var reason } => (Lost, null, null, ReasonText(reason)),
            var unknown => throw new ArgumentOutOfRangeException(nameof(record), unknown, "知らない、入れ物の所在です。"),
        };
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task DeleteAsync(ContainerId container, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(container);
        await using var context = createContext();
        await context.Containers.Where(c => c.Id == container.Value).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
    }

    private static ContainerRecord ToRecord(ContainerRow row)
    {
        ContainerLocation location = (row.Location, row.Place, row.LoadedBy, row.LostReason) switch
        {
            (Station, { } station, null, null) => new ContainerAt(ContainerPlace.Station(new StationSerialNumber(station))),
            (Device, { } device, null, null) => new ContainerAt(ContainerPlace.Device(new DeviceSerialNumber(device))),
            (Agv, null, { } transport, null) => new ContainerInAgv(new TransportId(transport)),
            (Lost, null, null, { } reason) => new ContainerLost(ReasonOf(reason)),
            _ => throw new InvalidOperationException($"入れ物 {row.Id} の所在を読めません（{row.Location}）。"),
        };
        return new ContainerRecord(new ContainerId(row.Id), new PlateTypeId(row.Kind), location, new DateTimeOffset(row.RegisteredAtUtcTicks, TimeSpan.Zero));
    }

    private static string ReasonText(ContainerLostReason reason) => reason switch
    {
        ContainerLostReason.IdMismatch => "idMismatch",
        ContainerLostReason.TransferInterrupted => "transferInterrupted",
        ContainerLostReason.Restarted => "restarted",
        _ => throw new ArgumentOutOfRangeException(nameof(reason), reason, "知らない、所在不明にしたわけです。"),
    };

    private static ContainerLostReason ReasonOf(string text) => text switch
    {
        "idMismatch" => ContainerLostReason.IdMismatch,
        "transferInterrupted" => ContainerLostReason.TransferInterrupted,
        "restarted" => ContainerLostReason.Restarted,
        _ => throw new InvalidOperationException($"知らない、所在不明にしたわけです（{text}）。"),
    };
}
