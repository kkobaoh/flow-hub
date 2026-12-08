using FlowHub.Equipment.Application;
using FlowHub.Equipment.Contracts;
using FlowHub.Map.Contracts;
using Microsoft.EntityFrameworkCore;

namespace FlowHub.Equipment.Infrastructure;

/// <summary>
/// 受け渡す相手のコンテキストの DB の入り口。DbContext は外に出さず、DB の設定を受け取って窓口を開く。
/// </summary>
public static class EquipmentDatabase
{
    /// <summary>受け渡す相手のコンテキストのスキーマ名（SQLite ではファイル名）。</summary>
    public const string Schema = "equipment";

    /// <summary>
    /// DB に残す、受け渡す相手（装置、ステーション）の登録の窓口を開く。DB を使える状態にしてから、残してある登録を読む。
    /// </summary>
    /// <param name="configure">DB の設定（PostgreSQL か SQLite か、つなぎ先）。</param>
    /// <param name="initialize">DB を使える状態にする（マイグレーションを当てる、テーブルを作る）。</param>
    public static async Task<IEquipmentRegistry> OpenAsync(
        Action<DbContextOptionsBuilder> configure,
        Func<DbContext, CancellationToken, Task> initialize,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(configure);
        ArgumentNullException.ThrowIfNull(initialize);

        var builder = new DbContextOptionsBuilder<EquipmentDbContext>();
        configure(builder);
        var options = builder.Options;

        await using (var context = new EquipmentDbContext(options))
        {
            await initialize(context, cancellationToken).ConfigureAwait(false);
        }

        var registry = new EquipmentRegistry(new DbEquipmentRepository(() => new EquipmentDbContext(options)));
        await registry.LoadAsync(cancellationToken).ConfigureAwait(false);
        return registry;
    }
}

/// <summary>受け渡す相手の登録を残す先（DB）。</summary>
internal sealed class DbEquipmentRepository(Func<EquipmentDbContext> createContext) : IEquipmentRepository
{
    public async Task<EquipmentRegistrations> LoadAsync(CancellationToken cancellationToken)
    {
        await using var context = createContext();
        var devices = await context.Devices.AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false);
        var stations = await context.Stations.AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false);
        var loaders = await context.Loaders.AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false);
        return new EquipmentRegistrations(
            [.. devices.Select(row => new DeviceRegistration(new DeviceSerialNumber(row.SerialNumber), new PanelId(row.TransferPanel), new DeviceKind(row.Kind)))],
            [.. stations.Select(row => new StationRegistration(new StationSerialNumber(row.SerialNumber), new PanelId(row.TransferPanel)))])
        {
            Loaders = [.. loaders.Select(row => new LoaderRegistration(new LoaderSerialNumber(row.SerialNumber), new PanelId(row.TransferPanel)))],
        };
    }

    public async Task SaveAsync(DeviceRegistration device, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        await using var context = createContext();
        var row = await context.Devices.FindAsync([device.SerialNumber.Value], cancellationToken).ConfigureAwait(false);
        if (row is null)
        {
            row = new DeviceRow { SerialNumber = device.SerialNumber.Value };
            context.Devices.Add(row);
        }

        row.TransferPanel = device.TransferPanel.Value;
        row.Kind = device.Kind.Value;
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task DeleteAsync(DeviceSerialNumber device, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        await using var context = createContext();
        await context.Devices.Where(row => row.SerialNumber == device.Value).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task SaveAsync(StationRegistration station, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(station);
        await using var context = createContext();
        var row = await context.Stations.FindAsync([station.SerialNumber.Value], cancellationToken).ConfigureAwait(false);
        if (row is null)
        {
            row = new StationRow { SerialNumber = station.SerialNumber.Value };
            context.Stations.Add(row);
        }

        row.TransferPanel = station.TransferPanel.Value;
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task DeleteAsync(StationSerialNumber station, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(station);
        await using var context = createContext();
        await context.Stations.Where(row => row.SerialNumber == station.Value).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task SaveAsync(LoaderRegistration loader, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(loader);
        await using var context = createContext();
        var row = await context.Loaders.FindAsync([loader.SerialNumber.Value], cancellationToken).ConfigureAwait(false);
        if (row is null)
        {
            row = new LoaderRow { SerialNumber = loader.SerialNumber.Value };
            context.Loaders.Add(row);
        }

        row.TransferPanel = loader.TransferPanel.Value;
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task DeleteAsync(LoaderSerialNumber loader, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(loader);
        await using var context = createContext();
        await context.Loaders.Where(row => row.SerialNumber == loader.Value).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
    }
}
