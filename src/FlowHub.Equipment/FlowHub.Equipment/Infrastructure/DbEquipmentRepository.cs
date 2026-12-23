using FlowHub.Equipment.Application;
using FlowHub.Equipment.Contracts;
using FlowHub.Equipment.Domain;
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
    /// DB の作り（マイグレーションを当てたか）だけを見る・当てるために開く。中の記録は読まない。使い終えたら Dispose する。
    /// </summary>
    /// <param name="configure">DB の設定（PostgreSQL か SQLite か、つなぎ先）。</param>
    public static DbContext OpenSchema(Action<DbContextOptionsBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        var builder = new DbContextOptionsBuilder<EquipmentDbContext>();
        configure(builder);
        return new EquipmentDbContext(builder.Options);
    }

    /// <summary>
    /// DB に残す、受け渡す相手（装置、ステーション）の登録の窓口を開く。DB を使える状態にしてから、残してある登録を読む。
    /// </summary>
    /// <param name="configure">DB の設定（PostgreSQL か SQLite か、つなぎ先）。</param>
    /// <param name="initialize">DB を使える状態にする（マイグレーションを当てる、テーブルを作る）。</param>
    public static Task<IEquipmentRegistry> OpenAsync(
        Action<DbContextOptionsBuilder> configure,
        Func<DbContext, CancellationToken, Task> initialize,
        CancellationToken cancellationToken) =>
        OpenAsync(configure, initialize, NoTransports.Instance, cancellationToken); // 配車とつながない（初期データの投入、テストの下ごしらえ）：搬送はない

    /// <summary>
    /// DB に残す登録の窓口を開く。<paramref name="transports"/>（配車）に、まだ終わっていない搬送があるあいだは、その相手の受け渡しパネルを変えさせない。
    /// </summary>
    public static async Task<IEquipmentRegistry> OpenAsync(
        Action<DbContextOptionsBuilder> configure,
        Func<DbContext, CancellationToken, Task> initialize,
        Dispatching.Contracts.ITransportPartnerUsage transports,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(configure);
        ArgumentNullException.ThrowIfNull(initialize);
        ArgumentNullException.ThrowIfNull(transports);

        var builder = new DbContextOptionsBuilder<EquipmentDbContext>();
        configure(builder);
        var options = builder.Options;

        await using (var context = new EquipmentDbContext(options))
        {
            await initialize(context, cancellationToken).ConfigureAwait(false);
        }

        var registry = new EquipmentRegistry(new DbEquipmentRepository(() => new EquipmentDbContext(options)), transports);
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
            Loaders = [.. loaders.Select(row => new LoaderRegistration(new LoaderSerialNumber(row.SerialNumber), new PanelId(row.TransferPanel), new LoaderKind(row.Kind)))],
        };
    }

    public Task SaveAsync(DeviceRegistration device, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        return SaveRowAsync(context => context.Devices, device.SerialNumber.Value, device.TransferPanel, row => row.Kind = device.Kind.Value, cancellationToken);
    }

    public Task DeleteAsync(DeviceSerialNumber device, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        return DeleteRowAsync(context => context.Devices, device.Value, cancellationToken);
    }

    public Task SaveAsync(StationRegistration station, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(station);
        return SaveRowAsync(context => context.Stations, station.SerialNumber.Value, station.TransferPanel, _ => { }, cancellationToken);
    }

    public Task DeleteAsync(StationSerialNumber station, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(station);
        return DeleteRowAsync(context => context.Stations, station.Value, cancellationToken);
    }

    public Task SaveAsync(LoaderRegistration loader, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(loader);
        return SaveRowAsync(context => context.Loaders, loader.SerialNumber.Value, loader.TransferPanel, row => row.Kind = loader.Kind.Value, cancellationToken);
    }

    public Task DeleteAsync(LoaderSerialNumber loader, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(loader);
        return DeleteRowAsync(context => context.Loaders, loader.Value, cancellationToken);
    }

    /// <summary>
    /// 受け渡す相手の行を、加えるか書き換える（3種類で共通）。受け渡しパネルを入れ、種類ごとの残りの項目は <paramref name="fill"/> で入れる。
    /// </summary>
    private async Task SaveRowAsync<TRow>(
        Func<EquipmentDbContext, DbSet<TRow>> table, string serialNumber, PanelId transferPanel, Action<TRow> fill, CancellationToken cancellationToken)
        where TRow : class, IPartnerRow, new()
    {
        await using var context = createContext();
        var rows = table(context);
        var row = await rows.FindAsync([serialNumber], cancellationToken).ConfigureAwait(false);
        if (row is null)
        {
            row = new TRow { SerialNumber = serialNumber };
            rows.Add(row);
        }

        row.TransferPanel = transferPanel.Value;
        fill(row);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>受け渡す相手の行を消す（3種類で共通。ない行は何もしない）。</summary>
    private async Task DeleteRowAsync<TRow>(Func<EquipmentDbContext, DbSet<TRow>> table, string serialNumber, CancellationToken cancellationToken)
        where TRow : class, IPartnerRow
    {
        await using var context = createContext();
        await table(context).Where(row => row.SerialNumber == serialNumber).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
    }
}
