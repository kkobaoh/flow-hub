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
    /// DB に残す、装置の登録の窓口を開く。DB を使える状態にしてから、残してある登録を読む。
    /// </summary>
    /// <param name="configure">DB の設定（PostgreSQL か SQLite か、つなぎ先）。</param>
    /// <param name="initialize">DB を使える状態にする（マイグレーションを当てる、テーブルを作る）。</param>
    public static async Task<IDeviceRegistry> OpenDevicesAsync(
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

        var registry = new DeviceRegistry(new DbDeviceRegistryRepository(() => new EquipmentDbContext(options)));
        await registry.LoadAsync(cancellationToken).ConfigureAwait(false);
        return registry;
    }
}

/// <summary>装置の登録を残す先（DB）。</summary>
internal sealed class DbDeviceRegistryRepository(Func<EquipmentDbContext> createContext) : IDeviceRegistryRepository
{
    public async Task<IReadOnlyList<DeviceRegistration>> LoadAsync(CancellationToken cancellationToken)
    {
        await using var context = createContext();
        var rows = await context.Devices.AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. rows.Select(row => new DeviceRegistration(new DeviceSerialNumber(row.SerialNumber), new PanelId(row.TransferPanel), new DeviceKind(row.Kind)))];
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
}
