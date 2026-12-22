using FlowHub.Dispatching.Application;
using FlowHub.Traffic;
using FlowHub.Traffic.Contracts;
using Microsoft.EntityFrameworkCore;
using FlowHub.Dispatching.Contracts;

namespace FlowHub.Dispatching.Infrastructure;

/// <summary>
/// 配車のコンテキストの DB の入り口。DbContext は外に出さず、DB の設定を受け取って配車の登録を開く。
/// </summary>
public static class DispatchingDatabase
{
    /// <summary>配車のコンテキストのスキーマ名（SQLite ではファイル名）。</summary>
    public const string Schema = "dispatching";

    /// <summary>
    /// DB の作り（マイグレーションを当てたか）だけを見る・当てるために開く。中の記録は読まない。使い終えたら Dispose する。
    /// </summary>
    /// <param name="configure">DB の設定（PostgreSQL か SQLite か、つなぎ先）。</param>
    public static DbContext OpenSchema(Action<DbContextOptionsBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        var builder = new DbContextOptionsBuilder<DispatchingDbContext>();
        configure(builder);
        return new DispatchingDbContext(builder.Options);
    }

    /// <summary>
    /// DB に残す配車の登録と、次に付ける搬送の番号を開く。DB を使える状態にしてから返す。
    /// </summary>
    /// <param name="configure">DB の設定（PostgreSQL か SQLite か、つなぎ先）。</param>
    /// <param name="initialize">DB を使える状態にする（マイグレーションを当てる、テーブルを作る）。</param>
    public static async Task<IDispatchingStore> OpenAsync(
        Action<DbContextOptionsBuilder> configure,
        Func<DbContext, CancellationToken, Task> initialize,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(configure);
        ArgumentNullException.ThrowIfNull(initialize);

        var builder = new DbContextOptionsBuilder<DispatchingDbContext>();
        configure(builder);
        var options = builder.Options;

        await using (var context = new DispatchingDbContext(options))
        {
            await initialize(context, cancellationToken).ConfigureAwait(false);
        }

        DispatchingDbContext CreateContext() => new(options);
        return new DispatchingRegistry(new DbDispatchingRegistryRepository(CreateContext), new DbTransportNumberStore(CreateContext));
    }
}

/// <summary>次に付ける搬送の番号を残す先（DB。1行だけ）。</summary>
internal sealed class DbTransportNumberStore(Func<DispatchingDbContext> createContext) : ITransportNumberStore
{
    public long NextTransportNumber()
    {
        using var context = createContext();
        return context.TransportNumbers.Find(TransportNumberRow.SingleId)?.NextNumber ?? 1;
    }

    public void SaveNextTransportNumber(long nextNumber)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(nextNumber);
        using var context = createContext();
        var row = context.TransportNumbers.Find(TransportNumberRow.SingleId);
        if (row is null)
        {
            context.TransportNumbers.Add(new TransportNumberRow { NextNumber = nextNumber });
        }
        else
        {
            row.NextNumber = nextNumber;
        }

        context.SaveChanges();
    }
}

/// <summary>配車の登録を残す先（DB）。</summary>
internal sealed class DbDispatchingRegistryRepository(Func<DispatchingDbContext> createContext) : IDispatchingRegistryRepository
{
    public async Task<bool> IsEmptyAsync(CancellationToken cancellationToken)
    {
        await using var context = createContext();
        return !await context.AgvTypes.AnyAsync(cancellationToken).ConfigureAwait(false)
            && !await context.Agvs.AnyAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<(int GoChargeBelowPercent, int ResumeAtPercent)?> FindChargingDefaultsAsync(CancellationToken cancellationToken)
    {
        await using var context = createContext();
        return await context.ChargingDefaults.FindAsync([ChargingDefaultsRow.SingleId], cancellationToken).ConfigureAwait(false) is { } row
            ? (row.GoChargeBelowPercent, row.ResumeAtPercent)
            : null;
    }

    public async Task SaveChargingDefaultsAsync(int goChargeBelowPercent, int resumeAtPercent, CancellationToken cancellationToken)
    {
        await using var context = createContext();
        var row = await context.ChargingDefaults.FindAsync([ChargingDefaultsRow.SingleId], cancellationToken).ConfigureAwait(false);
        if (row is null)
        {
            context.ChargingDefaults.Add(new ChargingDefaultsRow { GoChargeBelowPercent = goChargeBelowPercent, ResumeAtPercent = resumeAtPercent });
        }
        else
        {
            row.GoChargeBelowPercent = goChargeBelowPercent;
            row.ResumeAtPercent = resumeAtPercent;
        }

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<DispatchingAgvTypeSettings?> FindAgvTypeAsync(string id, CancellationToken cancellationToken)
    {
        await using var context = createContext();
        return await context.AgvTypes.FindAsync([id], cancellationToken).ConfigureAwait(false) is { } row
            ? new DispatchingAgvTypeSettings(row.Id, row.GoChargeBelowPercent, row.ResumeAtPercent)
            : null;
    }

    public async Task AddAgvTypeAsync(DispatchingAgvTypeSettings settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        await using var context = createContext();
        context.AgvTypes.Add(new DispatchingAgvTypeRow { Id = settings.Id, GoChargeBelowPercent = settings.GoChargeBelowPercent, ResumeAtPercent = settings.ResumeAtPercent });
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task UpdateAgvTypeAsync(DispatchingAgvTypeSettings settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        await using var context = createContext();
        var row = await context.AgvTypes.FindAsync([settings.Id], cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"AGV の種類 {settings.Id} は登録されていません。");
        row.GoChargeBelowPercent = settings.GoChargeBelowPercent;
        row.ResumeAtPercent = settings.ResumeAtPercent;
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task DeleteAgvTypeAsync(string id, CancellationToken cancellationToken)
    {
        await using var context = createContext();
        if (await context.AgvTypes.FindAsync([id], cancellationToken).ConfigureAwait(false) is { } row)
        {
            context.AgvTypes.Remove(row);
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task<IReadOnlyList<DispatchingAgvTypeSettings>> LoadAgvTypesAsync(CancellationToken cancellationToken)
    {
        await using var context = createContext();
        var rows = await context.AgvTypes.ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. rows.OrderBy(r => r.Id, StringComparer.Ordinal).Select(r => new DispatchingAgvTypeSettings(r.Id, r.GoChargeBelowPercent, r.ResumeAtPercent))];
    }

    public async Task<IReadOnlyList<DispatchingAgvRegistration>> LoadAgvRegistrationsAsync(CancellationToken cancellationToken)
    {
        await using var context = createContext();
        var rows = await context.Agvs.ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. rows.OrderBy(r => r.Id, StringComparer.Ordinal).Select(ToRegistration)];
    }

    public async Task<DispatchingAgvRegistration?> FindAgvAsync(AgvSerialNumber id, CancellationToken cancellationToken)
    {
        await using var context = createContext();
        return await context.Agvs.FindAsync([id.Value], cancellationToken).ConfigureAwait(false) is { } row ? ToRegistration(row) : null;
    }

    public async Task AddAgvAsync(DispatchingAgvRegistration registration, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(registration);
        await using var context = createContext();
        context.Agvs.Add(new DispatchingAgvRow { Id = registration.Id.Value, TypeId = registration.TypeId, CarrierType = registration.Carrier.Value });
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task UpdateAgvAsync(DispatchingAgvRegistration registration, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(registration);
        await using var context = createContext();
        var row = await context.Agvs.FindAsync([registration.Id.Value], cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"{registration.Id} は配車の DB に登録されていません。");
        row.TypeId = registration.TypeId;
        row.CarrierType = registration.Carrier.Value;
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task RemoveAgvAsync(AgvSerialNumber id, CancellationToken cancellationToken)
    {
        await using var context = createContext();
        if (await context.Agvs.FindAsync([id.Value], cancellationToken).ConfigureAwait(false) is { } row)
        {
            context.Agvs.Remove(row);
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task<IReadOnlyList<DispatchingAgvConfiguration>> LoadAgvsAsync(CancellationToken cancellationToken)
    {
        await using var context = createContext();
        var rows = await context.Agvs
            .Join(context.AgvTypes, agv => agv.TypeId, type => type.Id, (agv, type) => new { agv.Id, agv.CarrierType, type.GoChargeBelowPercent, type.ResumeAtPercent })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return rows
            .OrderBy(r => r.Id, StringComparer.Ordinal)
            .Select(r => new DispatchingAgvConfiguration(new AgvSerialNumber(r.Id), new CarrierTypeId(r.CarrierType), r.GoChargeBelowPercent, r.ResumeAtPercent))
            .ToArray();
    }

    private static DispatchingAgvRegistration ToRegistration(DispatchingAgvRow row) =>
        new(new AgvSerialNumber(row.Id), row.TypeId, new CarrierTypeId(row.CarrierType));
}
