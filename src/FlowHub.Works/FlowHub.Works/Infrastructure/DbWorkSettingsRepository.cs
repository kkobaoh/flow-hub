using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Dispatching.Contracts;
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
    /// DB の作り（マイグレーションを当てたか）だけを見る・当てるために開く。中の記録は読まない。使い終えたら Dispose する。
    /// </summary>
    /// <param name="configure">DB の設定（PostgreSQL か SQLite か、つなぎ先）。</param>
    public static DbContext OpenSchema(Action<DbContextOptionsBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        var builder = new DbContextOptionsBuilder<WorksDbContext>();
        configure(builder);
        return new WorksDbContext(builder.Options);
    }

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

    /// <summary>
    /// DB に残す、ワークの記録の窓口を開く（ワークの設定を開いたあとに呼ぶ。DB は、設定を開いたときに使える状態になっている）。
    /// </summary>
    /// <param name="configure">DB の設定（ワークの設定と同じもの）。</param>
    /// <param name="settings">ワークの設定（ローダー、レシピ、サイズ、装置のワークの設定を読む）。</param>
    /// <param name="publisher">仮の ID を付けたこと、ローダーに置ける数を超えたことを知らせる。</param>
    /// <remarks>「ワークが使っている」は、予定も数える（このシステムが運ぶ先を決めるとき）。</remarks>
    public static Task<IWorkLedger> OpenLedgerAsync(
        Action<DbContextOptionsBuilder> configure,
        IWorkSettings settings,
        IEventPublisher publisher,
        TimeProvider timeProvider,
        CancellationToken cancellationToken) =>
        OpenLedgerAsync(configure, settings, publisher, timeProvider, WorkUsageCounting.PresentAndPlanned, cancellationToken);

    /// <summary>
    /// DB に残す、ワークの記録の窓口を、「ワークが使っている」の数え方を渡して開く（数え方は、組み立てが決める）。
    /// </summary>
    /// <param name="counting">ローダーと装置を「ワークが使っている」の数え方。</param>
    public static async Task<IWorkLedger> OpenLedgerAsync(
        Action<DbContextOptionsBuilder> configure,
        IWorkSettings settings,
        IEventPublisher publisher,
        TimeProvider timeProvider,
        WorkUsageCounting counting,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(configure);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(publisher);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(counting);

        var builder = new DbContextOptionsBuilder<WorksDbContext>();
        configure(builder);
        var options = builder.Options;
        var ledger = new WorkLedger(new DbWorkLedgerRepository(() => new WorksDbContext(options)), settings, publisher, timeProvider) { Counting = counting };
        await ledger.LoadAsync(cancellationToken).ConfigureAwait(false);
        ledger.AttachToSettings();
        return ledger;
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
        var recipes = await context.Recipes.AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false);
        var recipeDevices = await context.RecipeStepDevices.AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false);
        var carriers = await context.Carriers.AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false);
        var options = await context.Options.FindAsync([OptionsId], cancellationToken).ConfigureAwait(false);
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
            Recipes = [.. recipes.Select(r => new Recipe(
                new RecipeId(r.Id),
                [.. recipeDevices
                    .Where(d => d.RecipeId == r.Id)
                    .GroupBy(d => d.Step)
                    .OrderBy(g => g.Key)
                    .Select(g => new RecipeStep([.. g.OrderBy(d => d.Position).Select(d => new RecipeStepDevice(new DeviceSerialNumber(d.DeviceSerialNumber), new DeviceDataName(d.DeviceData)))]))]))],
            Carriers = carriers.ToDictionary(row => Enum.Parse<WorkForm>(row.Form), row => new CarrierTypeId(row.Carrier)),
            DesignationSource = options is null ? DesignationSource.Screen : Enum.Parse<DesignationSource>(options.DesignationSource),
        };
    }

    private const int OptionsId = 1;

    public async Task SaveDesignationSourceAsync(DesignationSource source, CancellationToken cancellationToken)
    {
        await using var context = createContext();
        var row = await context.Options.FindAsync([OptionsId], cancellationToken).ConfigureAwait(false);
        if (row is null)
        {
            row = new WorkOptionsRow { Id = OptionsId };
            context.Options.Add(row);
        }

        row.DesignationSource = source.ToString();
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task SaveCarrierAsync(WorkForm form, CarrierTypeId carrier, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(carrier);
        await using var context = createContext();
        var row = await context.Carriers.FindAsync([form.ToString()], cancellationToken).ConfigureAwait(false);
        if (row is null)
        {
            row = new WorkCarrierRow { Form = form.ToString() };
            context.Carriers.Add(row);
        }

        row.Carrier = carrier.Value;
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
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

    public async Task SaveRecipeAsync(Recipe recipe, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(recipe);
        await using var context = createContext();
        if (await context.Recipes.FindAsync([recipe.Id.Value], cancellationToken).ConfigureAwait(false) is null)
        {
            context.Recipes.Add(new RecipeRow { Id = recipe.Id.Value });
        }

        // 工程は丸ごと入れ替える
        context.RecipeStepDevices.RemoveRange(context.RecipeStepDevices.Where(d => d.RecipeId == recipe.Id.Value));
        context.RecipeStepDevices.AddRange(recipe.Steps.SelectMany((step, i) => step.Devices.Select((device, j) => new RecipeStepDeviceRow
        {
            RecipeId = recipe.Id.Value,
            Step = i + 1,
            Position = j + 1,
            DeviceSerialNumber = device.Device.Value,
            DeviceData = device.Data.Value,
        })));
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task DeleteRecipeAsync(RecipeId recipe, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(recipe);
        await using var context = createContext();
        await context.RecipeStepDevices.Where(d => d.RecipeId == recipe.Value).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await context.Recipes.Where(r => r.Id == recipe.Value).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task DeleteLoaderSettingAsync(LoaderSerialNumber loader, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(loader);
        await using var context = createContext();
        await context.LoaderSettings.Where(row => row.LoaderSerialNumber == loader.Value).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
    }
}
