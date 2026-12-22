using FlowHub.Routing.Contracts;
using FlowHub.Traffic.Application;
using Microsoft.EntityFrameworkCore;
using FlowHub.Traffic.Contracts;

namespace FlowHub.Traffic.Infrastructure;

/// <summary>
/// 交通整理のコンテキストの DB の入り口。DbContext は外に出さず、DB の設定を受け取って残すものの窓口を開く。
/// </summary>
public static class TrafficDatabase
{
    /// <summary>交通整理のコンテキストのスキーマ名（SQLite ではファイル名）。</summary>
    public const string Schema = "traffic";

    /// <summary>
    /// DB の作り（マイグレーションを当てたか）だけを見る・当てるために開く。中の記録は読まない。使い終えたら Dispose する。
    /// </summary>
    /// <param name="configure">DB の設定（PostgreSQL か SQLite か、つなぎ先）。</param>
    public static DbContext OpenSchema(Action<DbContextOptionsBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        var builder = new DbContextOptionsBuilder<TrafficDbContext>();
        configure(builder);
        return new TrafficDbContext(builder.Options);
    }

    /// <summary>
    /// DB に残す、交通整理の残すものの窓口を開く。DB を使える状態にしてから返す。
    /// </summary>
    /// <param name="configure">DB の設定（PostgreSQL か SQLite か、つなぎ先）。</param>
    /// <param name="initialize">DB を使える状態にする（マイグレーションを当てる、テーブルを作る）。</param>
    public static async Task<ITrafficStore> OpenAsync(
        Action<DbContextOptionsBuilder> configure,
        Func<DbContext, CancellationToken, Task> initialize,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(configure);
        ArgumentNullException.ThrowIfNull(initialize);

        var builder = new DbContextOptionsBuilder<TrafficDbContext>();
        configure(builder);
        var options = builder.Options;

        await using (var context = new TrafficDbContext(options))
        {
            await initialize(context, cancellationToken).ConfigureAwait(false);
        }

        return new TrafficStore(new DbTrafficRepository(() => new TrafficDbContext(options)));
    }
}

/// <summary>
/// 交通整理が残すものを置く先（DB）。AGV の種類と AGV（構成のデータ）、AGV ごとの次に付けるコマンドの番号とコントロールステータスを持つ。
/// </summary>
internal sealed class DbTrafficRepository(Func<TrafficDbContext> createContext) : ITrafficRepository
{
    // ---- 構成のデータ ----

    public async Task<bool> IsEmptyAsync(CancellationToken cancellationToken)
    {
        await using var context = createContext();
        return !await context.AgvTypes.AnyAsync(cancellationToken).ConfigureAwait(false)
            && !await context.Agvs.AnyAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<AgvTypeSettings>> LoadAgvTypesAsync(CancellationToken cancellationToken)
    {
        await using var context = createContext();
        var rows = await context.AgvTypes.ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows
            .OrderBy(r => r.Id, StringComparer.Ordinal)
            .Select(r => new AgvTypeSettings(r.Id, r.Name, new AgvMotion(r.ForwardSpeedMmPerSecond, r.BackwardSpeedMmPerSecond, r.RotationSpeedDegreesPerSecond), r.CanTravelSpecialTransfer))
            .ToArray();
    }

    public async Task AddAgvTypeAsync(AgvTypeSettings settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        await using var context = createContext();
        var row = new AgvTypeRow { Id = settings.Id };
        Apply(row, settings);
        context.AgvTypes.Add(row);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task UpdateAgvTypeAsync(AgvTypeSettings settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        await using var context = createContext();
        var row = await context.AgvTypes.FindAsync([settings.Id], cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"AGV の種類 {settings.Id} は登録されていません。");
        Apply(row, settings);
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

    public async Task<IReadOnlyList<TrafficAgvRegistration>> LoadAgvRegistrationsAsync(CancellationToken cancellationToken)
    {
        await using var context = createContext();
        var rows = await context.Agvs.ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. rows.OrderBy(r => r.Id, StringComparer.Ordinal).Select(r => new TrafficAgvRegistration(new AgvSerialNumber(r.Id), r.TypeId is { } typeId ? AgvTypeChoice.Of(typeId) : AgvTypeChoice.Undecided))];
    }

    public async Task AddAgvAsync(TrafficAgvRegistration registration, ControlStatus status, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(registration);
        await using var context = createContext();
        context.Agvs.Add(new AgvRow { Id = registration.Id.Value, TypeId = registration.Type is AgvTypeChosen chosen ? chosen.TypeId : null, ControlStatus = status });
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task SetAgvTypeAsync(AgvSerialNumber id, string typeId, CancellationToken cancellationToken)
    {
        await using var context = createContext();
        var row = await context.Agvs.FindAsync([id.Value], cancellationToken).ConfigureAwait(false) ?? throw new InvalidOperationException($"{id} は DB に登録されていません。");
        row.TypeId = typeId;
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task RemoveAgvAsync(AgvSerialNumber id, CancellationToken cancellationToken)
    {
        await using var context = createContext();
        // コマンドの番号は消さない（登録し直したら続きから数え、古い指示への通知と見分けるため。docs/domain/traffic.md「コマンドの番号」）
        // 走行は消す（登録し直した AGV は、位置のわからないところから始める）
        if (await context.AgvTravels.FindAsync([id.Value], cancellationToken).ConfigureAwait(false) is { } travel)
        {
            context.AgvTravels.Remove(travel);
        }

        if (await context.Agvs.FindAsync([id.Value], cancellationToken).ConfigureAwait(false) is { } row)
        {
            context.Agvs.Remove(row);
        }

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<AgvConfiguration>> LoadAgvsAsync(CancellationToken cancellationToken)
    {
        await using var context = createContext();
        var rows = await context.Agvs
            .Join(context.AgvTypes, agv => agv.TypeId, type => type.Id, (agv, type) => new { agv.Id, type.ForwardSpeedMmPerSecond, type.BackwardSpeedMmPerSecond, type.RotationSpeedDegreesPerSecond, type.CanTravelSpecialTransfer })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return rows
            .OrderBy(r => r.Id, StringComparer.Ordinal)
            .Select(r => new AgvConfiguration(new AgvSerialNumber(r.Id), new AgvMotion(r.ForwardSpeedMmPerSecond, r.BackwardSpeedMmPerSecond, r.RotationSpeedDegreesPerSecond), r.CanTravelSpecialTransfer))
            .ToArray();
    }

    private static void Apply(AgvTypeRow row, AgvTypeSettings settings)
    {
        row.Name = settings.Name;
        row.ForwardSpeedMmPerSecond = settings.Motion.ForwardSpeedMmPerSecond;
        row.BackwardSpeedMmPerSecond = settings.Motion.BackwardSpeedMmPerSecond;
        row.RotationSpeedDegreesPerSecond = settings.Motion.RotationSpeedDegreesPerSecond;
        row.CanTravelSpecialTransfer = settings.CanTravelSpecialTransfer;
    }

    // ---- コントロールステータス ----

    /// <exception cref="InvalidOperationException">DB に登録されていない AGV のとき。</exception>
    public ControlStatus StatusOf(AgvSerialNumber id)
    {
        using var context = createContext();
        return FindAgv(context, id).ControlStatus;
    }

    /// <exception cref="InvalidOperationException">DB に登録されていない AGV のとき。</exception>
    public void Save(AgvSerialNumber id, ControlStatus status)
    {
        using var context = createContext();
        FindAgv(context, id).ControlStatus = status;
        context.SaveChanges();
    }

    private static AgvRow FindAgv(TrafficDbContext context, AgvSerialNumber id) =>
        context.Agvs.Find(id.Value) ?? throw new InvalidOperationException($"{id} は DB に登録されていません。");

    // ---- コマンドの番号 ----

    public long NextNumberOf(AgvSerialNumber id)
    {
        using var context = createContext();
        return context.CommandNumbers.Find(id.Value)?.NextNumber ?? 1;
    }

    public void Save(AgvSerialNumber id, long nextNumber)
    {
        using var context = createContext();
        var row = context.CommandNumbers.Find(id.Value);
        if (row is null)
        {
            context.CommandNumbers.Add(new CommandNumberRow { AgvSerialNumber = id.Value, NextNumber = nextNumber });
        }
        else
        {
            row.NextNumber = nextNumber;
        }

        context.SaveChanges();
    }

    // ---- 走行（位置、予約、渡した区間） ----

    public IReadOnlyDictionary<AgvSerialNumber, string> LoadTravels()
    {
        using var context = createContext();
        return context.AgvTravels.AsNoTracking().ToDictionary(row => new AgvSerialNumber(row.AgvSerialNumber), row => row.State);
    }

    /// <summary>まとめて1回で残す（予約はほかの AGV と分け合うので、一部だけ残さない）。</summary>
    public void SaveTravels(IReadOnlyDictionary<AgvSerialNumber, string> travels)
    {
        ArgumentNullException.ThrowIfNull(travels);
        using var context = createContext();
        foreach (var (id, state) in travels)
        {
            if (context.AgvTravels.Find(id.Value) is { } row)
            {
                row.State = state;
            }
            else
            {
                context.AgvTravels.Add(new AgvTravelRow { AgvSerialNumber = id.Value, State = state });
            }
        }

        context.SaveChanges();
    }
}
