using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.Works.Application;
using FlowHub.Works.Contracts;
using Microsoft.EntityFrameworkCore;

namespace FlowHub.Works.Infrastructure;

/// <summary>
/// ワークの管理の DB の入り口。DbContext は外に出さず、DB の設定を受け取って窓口を開く。
/// </summary>
public static class WorksDatabase
{
    /// <summary>ワークの管理のスキーマ名（SQLite ではファイル名）。</summary>
    public const string Schema = "works";

    /// <summary>
    /// DB に残す、ワークの設定の窓口を開く。DB を使える状態にしてから、残してある設定を読む。
    /// </summary>
    /// <param name="configure">DB の設定（PostgreSQL か SQLite か、つなぎ先）。</param>
    /// <param name="initialize">DB を使える状態にする（マイグレーションを当てる、テーブルを作る）。</param>
    /// <param name="devices">
    /// 受け渡す相手の登録（Equipment）。ワークの設定のある装置を、使っている相手として付け直す（登録になければ、起動を止める）。
    /// ローダーの登録も、ここに書く。
    /// </param>
    /// <param name="publisher">ローダーの登録と設定がずれたまま残ったことを知らせる。</param>
    public static async Task<IWorkSettings> OpenAsync(
        Action<DbContextOptionsBuilder> configure,
        Func<DbContext, CancellationToken, Task> initialize,
        IEquipmentRegistry devices,
        IEventPublisher publisher,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(configure);
        ArgumentNullException.ThrowIfNull(initialize);
        ArgumentNullException.ThrowIfNull(devices);
        ArgumentNullException.ThrowIfNull(publisher);
        ArgumentNullException.ThrowIfNull(timeProvider);

        var builder = new DbContextOptionsBuilder<WorksDbContext>();
        configure(builder);
        var options = builder.Options;

        await using (var context = new WorksDbContext(options))
        {
            await initialize(context, cancellationToken).ConfigureAwait(false);
        }

        var settings = new WorkSettingsService(new DbWorkSettingsRepository(() => new WorksDbContext(options)), devices, publisher, timeProvider);
        await settings.LoadAsync(cancellationToken).ConfigureAwait(false);
        return settings;
    }
}

/// <summary>ワークの設定を残す先（DB）。</summary>
internal sealed class DbWorkSettingsRepository(Func<WorksDbContext> createContext) : IWorkSettingsRepository
{
    public async Task<WorkSettingsSnapshot> LoadAsync(CancellationToken cancellationToken)
    {
        await using var context = createContext();
        var sizes = await context.Sizes.AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false);
        var frameTypes = await context.FrameTypes.AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false);
        var deviceSettings = await context.DeviceSettings.AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false);
        var loaderSettings = await context.LoaderSettings.AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false);
        return new WorkSettingsSnapshot(
            [.. sizes.Select(row => new WorkSizeId(row.Id))],
            [.. frameTypes.Select(row => new FrameTypeId(row.Id))],
            [.. deviceSettings.Select(row => new DeviceWorkSetting(
                new DeviceSerialNumber(row.DeviceSerialNumber),
                Enum.Parse<WorkForm>(row.Input),
                Enum.Parse<WorkForm>(row.Output),
                row.Capacity))])
        {
            Loaders = loaderSettings.ToDictionary(
                row => new LoaderSerialNumber(row.LoaderSerialNumber),
                row => new LoaderWorkSetting(Enum.Parse<WorkForm>(row.Input), Enum.Parse<WorkForm>(row.Output), row.Capacity)),
        };
    }

    public async Task AddSizeAsync(WorkSizeId size, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(size);
        await using var context = createContext();
        context.Sizes.Add(new WorkSizeRow { Id = size.Value });
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task DeleteSizeAsync(WorkSizeId size, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(size);
        await using var context = createContext();
        await context.Sizes.Where(row => row.Id == size.Value).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task AddFrameTypeAsync(FrameTypeId frameType, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(frameType);
        await using var context = createContext();
        context.FrameTypes.Add(new FrameTypeRow { Id = frameType.Value });
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task DeleteFrameTypeAsync(FrameTypeId frameType, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(frameType);
        await using var context = createContext();
        await context.FrameTypes.Where(row => row.Id == frameType.Value).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task SaveDeviceSettingAsync(DeviceWorkSetting setting, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(setting);
        await using var context = createContext();
        var row = await context.DeviceSettings.FindAsync([setting.Device.Value], cancellationToken).ConfigureAwait(false);
        if (row is null)
        {
            row = new DeviceWorkSettingRow { DeviceSerialNumber = setting.Device.Value };
            context.DeviceSettings.Add(row);
        }

        row.Input = setting.Input.ToString();
        row.Output = setting.Output.ToString();
        row.Capacity = setting.Capacity;
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task DeleteDeviceSettingAsync(DeviceSerialNumber device, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        await using var context = createContext();
        await context.DeviceSettings.Where(row => row.DeviceSerialNumber == device.Value).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task SaveLoaderSettingAsync(LoaderSerialNumber loader, LoaderWorkSetting setting, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(loader);
        ArgumentNullException.ThrowIfNull(setting);
        await using var context = createContext();
        var row = await context.LoaderSettings.FindAsync([loader.Value], cancellationToken).ConfigureAwait(false);
        if (row is null)
        {
            row = new LoaderWorkSettingRow { LoaderSerialNumber = loader.Value };
            context.LoaderSettings.Add(row);
        }

        row.Input = setting.Input.ToString();
        row.Output = setting.Output.ToString();
        row.Capacity = setting.Capacity;
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task DeleteLoaderSettingAsync(LoaderSerialNumber loader, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(loader);
        await using var context = createContext();
        await context.LoaderSettings.Where(row => row.LoaderSerialNumber == loader.Value).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
    }
}
