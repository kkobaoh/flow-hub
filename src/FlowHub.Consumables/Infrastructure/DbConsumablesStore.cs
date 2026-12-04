using FlowHub.Dispatching.Contracts;
using FlowHub.Map;
using FlowHub.Map.Contracts;
using Microsoft.EntityFrameworkCore;
using FlowHub.Consumables.Contracts;

namespace FlowHub.Consumables.Infrastructure;

/// <summary>
/// 消耗品の管理のコンテキストの DB の入り口。DbContext は外に出さず、DB の設定を受け取って保存場所を開く。
/// </summary>
public static class ConsumablesDatabase
{
    /// <summary>消耗品の管理のコンテキストのスキーマ名（SQLite ではファイル名）。</summary>
    public const string Schema = "consumables";

    /// <summary>
    /// 消耗品の管理の保存場所を開く。DB を使える状態にしてから返す。
    /// </summary>
    /// <param name="configure">DB の設定（PostgreSQL か SQLite か、つなぎ先）。</param>
    /// <param name="initialize">DB を使える状態にする（マイグレーションを当てる、テーブルを作る）。</param>
    public static async Task<IConsumablesStore> OpenAsync(
        Action<DbContextOptionsBuilder> configure,
        Func<DbContext, CancellationToken, Task> initialize,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(configure);
        ArgumentNullException.ThrowIfNull(initialize);

        var builder = new DbContextOptionsBuilder<ConsumablesDbContext>();
        configure(builder);
        var options = builder.Options;

        await using (var context = new ConsumablesDbContext(options))
        {
            await initialize(context, cancellationToken).ConfigureAwait(false);
            if (context.Database.IsSqlite())
            {
                // EnsureCreated は既存の開発用 DB に列を足さない。品種の優先度の列（AddVarietyRank）を足す
                var columns = await context.Database.SqlQueryRaw<string>("""SELECT name AS Value FROM pragma_table_info('varieties')""").ToListAsync(cancellationToken).ConfigureAwait(false);
                if (!columns.Contains("Rank"))
                {
                    await context.Database.ExecuteSqlRawAsync("ALTER TABLE varieties ADD COLUMN Rank INTEGER NULL", cancellationToken).ConfigureAwait(false);
                }

                // ストッカーの設定の、装置ごとの優先度の列（AddStockerSettingPriority）
                var settingColumns = await context.Database.SqlQueryRaw<string>("""SELECT name AS Value FROM pragma_table_info('stocker_settings')""").ToListAsync(cancellationToken).ConfigureAwait(false);
                if (!settingColumns.Contains("Priority"))
                {
                    await context.Database.ExecuteSqlRawAsync("ALTER TABLE stocker_settings ADD COLUMN Priority INTEGER NULL", cancellationToken).ConfigureAwait(false);
                }

                // 入れるスロットの優先順位の表（AddDeviceSlotRanks）
                await context.Database.ExecuteSqlRawAsync(
                    """
                    CREATE TABLE IF NOT EXISTS device_slot_ranks (
                        DeviceId TEXT NOT NULL, StockerNumber INTEGER NOT NULL, SlotNumber INTEGER NOT NULL, Rank INTEGER NOT NULL,
                        CONSTRAINT PK_device_slot_ranks PRIMARY KEY (DeviceId, StockerNumber, SlotNumber),
                        CONSTRAINT FK_device_slot_ranks_devices_DeviceId FOREIGN KEY (DeviceId) REFERENCES devices (Id) ON DELETE CASCADE)
                    """,
                    cancellationToken).ConfigureAwait(false);

                // 消耗品のこれまでの動きの表（AddConsumableHistory）
                await context.Database.ExecuteSqlRawAsync(
                    """
                    CREATE TABLE IF NOT EXISTS consumable_history (
                        Id INTEGER NOT NULL CONSTRAINT PK_consumable_history PRIMARY KEY AUTOINCREMENT,
                        ConsumableId TEXT NOT NULL, AtUtcTicks INTEGER NOT NULL, Kind TEXT NOT NULL, Payload TEXT NOT NULL);
                    CREATE INDEX IF NOT EXISTS IX_consumable_history_ConsumableId_Id ON consumable_history (ConsumableId, Id);
                    CREATE INDEX IF NOT EXISTS IX_consumable_history_AtUtcTicks ON consumable_history (AtUtcTicks);
                    """,
                    cancellationToken).ConfigureAwait(false);
            }
        }

        return new DbConsumablesStore(() => new ConsumablesDbContext(options));
    }
}

/// <summary>
/// 消耗品の管理の保存場所（DB）。装置、ステーション、加工の種類、品種（構成のデータ）と、
/// 実行中に変わるストッカーの設定と入庫の予定を持つ。
/// </summary>
internal sealed class DbConsumablesStore : IConsumablesStore
{
    private readonly Func<ConsumablesDbContext> _createContext;

    internal DbConsumablesStore(Func<ConsumablesDbContext> createContext) => _createContext = createContext;

    // ---- これまでの動き ----

    public void Append(IReadOnlyList<ConsumableHistoryEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        using var context = _createContext();
        foreach (var entry in entries)
        {
            var (kind, payload) = HistoryCodec.Encode(entry.Change);
            context.History.Add(new ConsumableHistoryRow
            {
                ConsumableId = entry.Consumable.Value,
                AtUtcTicks = entry.At.UtcTicks,
                Kind = kind,
                Payload = payload,
            });
        }

        context.SaveChanges();
    }

    public ConsumableHistoryPage Read(ConsumableId consumable, int skip, int take)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(skip);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(take);
        using var context = _createContext();

        // 1件多く読んで、まだ古い記録があるかを確かめる
        var rows = context.History.AsNoTracking()
            .Where(h => h.ConsumableId == consumable.Value)
            .OrderByDescending(h => h.Id)
            .Skip(skip)
            .Take(take + 1)
            .ToList();
        var entries = rows.Take(take)
            .Select(h => new ConsumableHistoryEntry(consumable, new DateTimeOffset(h.AtUtcTicks, TimeSpan.Zero), HistoryCodec.Decode(h.Kind, h.Payload)))
            .ToArray();
        return new ConsumableHistoryPage(entries, rows.Count > take);
    }

    public void DeleteOlderThan(DateTimeOffset cutoff)
    {
        using var context = _createContext();
        context.History.Where(h => h.AtUtcTicks < cutoff.UtcTicks).ExecuteDelete();
    }

    // ---- 構成のデータ ----

    /// <summary>構成のデータが、まだ何もないか。</summary>
    public async Task<bool> IsEmptyAsync(CancellationToken cancellationToken)
    {
        await using var context = _createContext();
        return !await context.Devices.AnyAsync(cancellationToken).ConfigureAwait(false)
            && !await context.Stations.AnyAsync(cancellationToken).ConfigureAwait(false)
            && !await context.ProcessTypes.AnyAsync(cancellationToken).ConfigureAwait(false)
            && !await context.Varieties.AnyAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>加工の種類を登録する。</summary>
    public async Task AddProcessTypeAsync(ProcessTypeSettings settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);

        await using var context = _createContext();
        context.ProcessTypes.Add(new ProcessTypeRow { Id = settings.Id.Value, CarrierType = settings.Carrier.Value, CarrierCapacity = settings.CarrierCapacity });
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>品種を登録する。加工の種類は、先に登録しておく。</summary>
    public async Task AddVarietyAsync(VarietyId variety, ProcessTypeId processType, VarietyPriority priority, CancellationToken cancellationToken)
    {
        await using var context = _createContext();
        if (await context.ProcessTypes.FindAsync([processType.Value], cancellationToken).ConfigureAwait(false) is null)
        {
            throw new InvalidOperationException($"加工の種類 {processType} は登録されていません。");
        }

        context.Varieties.Add(new VarietyRow { Id = variety.Value, ProcessTypeId = processType.Value, Rank = RankOf(priority) });
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>装置を登録する。</summary>
    public async Task AddDeviceAsync(DeviceLayout layout, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(layout);

        await using var context = _createContext();
        context.Devices.Add(new DeviceRow { Id = layout.Id.Value, TransferPanel = layout.TransferPanel.Value });
        context.DeviceStockers.AddRange(layout.SlotsPerStocker.Select((slots, index) => new DeviceStockerRow
        {
            DeviceId = layout.Id.Value,
            StockerNumber = index + 1,
            SlotCount = slots,
        }));
        context.DeviceSlotRanks.AddRange(RankRows(layout));
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>ステーションを登録する。</summary>
    public async Task AddStationAsync(StationLayout layout, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(layout);

        await using var context = _createContext();
        context.Stations.Add(new StationRow { Id = layout.Id.Value, TransferPanel = layout.TransferPanel.Value });
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 構成のデータを読む（起動したとき）。ID の順に並べる。
    /// </summary>
    public async Task<ConsumablesConfiguration> LoadAsync(CancellationToken cancellationToken)
    {
        await using var context = _createContext();
        var devices = await context.Devices.ToListAsync(cancellationToken).ConfigureAwait(false);
        var stockers = await context.DeviceStockers.ToListAsync(cancellationToken).ConfigureAwait(false);
        var slotRanks = await context.DeviceSlotRanks.ToListAsync(cancellationToken).ConfigureAwait(false);
        var stations = await context.Stations.ToListAsync(cancellationToken).ConfigureAwait(false);
        var processTypes = await context.ProcessTypes.ToListAsync(cancellationToken).ConfigureAwait(false);
        var varieties = await context.Varieties.ToListAsync(cancellationToken).ConfigureAwait(false);
        var settings = await context.StockerSettings.ToListAsync(cancellationToken).ConfigureAwait(false);
        var arrivals = await context.ExpectedArrivals.ToListAsync(cancellationToken).ConfigureAwait(false);

        return new ConsumablesConfiguration(
            Devices: devices
                .OrderBy(d => d.Id, StringComparer.Ordinal)
                .Select(d => new DeviceLayout(
                    new DeviceId(d.Id),
                    new PanelId(d.TransferPanel),
                    stockers.Where(s => s.DeviceId == d.Id).OrderBy(s => s.StockerNumber).Select(s => s.SlotCount).ToArray())
                {
                    SlotRanks = slotRanks.Where(r => r.DeviceId == d.Id).ToDictionary(r => new SlotRef(r.StockerNumber, r.SlotNumber), r => r.Rank),
                })
                .ToArray(),
            Stations: stations
                .OrderBy(s => s.Id, StringComparer.Ordinal)
                .Select(s => new StationLayout(new StationId(s.Id), new PanelId(s.TransferPanel)))
                .ToArray(),
            ProcessTypes: processTypes
                .OrderBy(p => p.Id, StringComparer.Ordinal)
                .Select(p => new ProcessTypeSettings(new ProcessTypeId(p.Id), new CarrierTypeId(p.CarrierType), p.CarrierCapacity))
                .ToArray(),
            Varieties: varieties
                .OrderBy(v => v.Id, StringComparer.Ordinal)
                .Select(v => new VarietyConfiguration(new VarietyId(v.Id), new ProcessTypeId(v.ProcessTypeId)) { Priority = v.Rank is { } rank ? VarietyPriority.Rank(rank) : VarietyPriority.Unranked })
                .ToArray(),
            StockerSettings: devices
                .Where(d => d.HasStockerSetting)
                .OrderBy(d => d.Id, StringComparer.Ordinal)
                .Select(d => new StockerSettingConfiguration(
                    new DeviceId(d.Id),
                    settings.Where(s => s.DeviceId == d.Id).ToDictionary(s => new VarietyId(s.VarietyId), s => s.Count))
                {
                    Priorities = settings
                        .Where(s => s.DeviceId == d.Id && s.Priority is not null)
                        .ToDictionary(s => new VarietyId(s.VarietyId), s => DevicePriority.Rank(s.Priority!.Value)),
                })
                .ToArray(),
            ExpectedArrivals: arrivals
                .OrderBy(a => a.ConsumableId, StringComparer.Ordinal)
                .Select(a => new ExpectedArrival(new ConsumableId(a.ConsumableId), new VarietyId(a.VarietyId)))
                .ToArray());
    }

    // ---- 実行中に変わる構成のデータ ----

    public void SaveStockerSetting(DeviceId device, IReadOnlyDictionary<VarietyId, int> counts, IReadOnlyDictionary<VarietyId, DevicePriority> priorities)
    {
        ArgumentNullException.ThrowIfNull(counts);
        ArgumentNullException.ThrowIfNull(priorities);

        using var context = _createContext();
        var row = context.Devices.Find(device.Value) ?? throw new InvalidOperationException($"装置 {device} は登録されていません。");
        row.HasStockerSetting = true;
        context.StockerSettings.RemoveRange(context.StockerSettings.Where(s => s.DeviceId == device.Value));
        context.StockerSettings.AddRange(counts.Select(pair => new StockerSettingRow
        {
            DeviceId = device.Value,
            VarietyId = pair.Key.Value,
            Count = pair.Value,
            Priority = priorities.GetValueOrDefault(pair.Key) switch
            {
                RankedDevicePriority ranked => ranked.Rank,
                UnrankedDevicePriority or null => null,
                var other => throw new ArgumentOutOfRangeException(nameof(priorities), other, "知らない優先度です。"),
            },
        }));
        context.SaveChanges();
    }

    public void AddExpectedArrival(ConsumableId consumable, VarietyId variety)
    {
        using var context = _createContext();
        context.ExpectedArrivals.Add(new ExpectedArrivalRow { ConsumableId = consumable.Value, VarietyId = variety.Value });
        context.SaveChanges();
    }

    public void RemoveExpectedArrival(ConsumableId consumable)
    {
        using var context = _createContext();
        if (context.ExpectedArrivals.Find(consumable.Value) is { } row)
        {
            context.ExpectedArrivals.Remove(row);
            context.SaveChanges();
        }
    }

    public void SaveProcessType(ProcessTypeSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        using var context = _createContext();
        var row = context.ProcessTypes.Find(settings.Id.Value);
        if (row is null)
        {
            row = new ProcessTypeRow { Id = settings.Id.Value };
            context.ProcessTypes.Add(row);
        }

        row.CarrierType = settings.Carrier.Value;
        row.CarrierCapacity = settings.CarrierCapacity;
        context.SaveChanges();
    }

    public void DeleteProcessType(ProcessTypeId processType)
    {
        using var context = _createContext();
        if (context.ProcessTypes.Find(processType.Value) is { } row)
        {
            context.ProcessTypes.Remove(row);
            context.SaveChanges();
        }
    }

    /// <summary>優先度を、DB の列の値にする（設定していなければ null）。</summary>
    private static int? RankOf(VarietyPriority priority) => priority switch
    {
        RankedPriority ranked => ranked.Rank,
        UnrankedPriority => null,
        _ => throw new ArgumentOutOfRangeException(nameof(priority), priority, "知らない優先度です。"),
    };

    public void SaveVariety(VarietyId variety, ProcessTypeId processType, VarietyPriority priority)
    {
        using var context = _createContext();
        var row = context.Varieties.Find(variety.Value);
        if (row is null)
        {
            context.Varieties.Add(new VarietyRow { Id = variety.Value, ProcessTypeId = processType.Value, Rank = RankOf(priority) });
        }
        else
        {
            row.ProcessTypeId = processType.Value;
            row.Rank = RankOf(priority);
        }

        context.SaveChanges();
    }

    public void DeleteVariety(VarietyId variety)
    {
        using var context = _createContext();
        using var transaction = context.Database.BeginTransaction();
        context.ExpectedArrivals.RemoveRange(context.ExpectedArrivals.Where(a => a.VarietyId == variety.Value));
        context.StockerSettings.RemoveRange(context.StockerSettings.Where(s => s.VarietyId == variety.Value));
        context.SaveChanges();
        if (context.Varieties.Find(variety.Value) is { } row)
        {
            context.Varieties.Remove(row);
            context.SaveChanges();
        }

        transaction.Commit();
    }

    /// <summary>入れるスロットの優先順位の行（順位を設定したスロットだけ）。</summary>
    private static IEnumerable<DeviceSlotRankRow> RankRows(DeviceLayout layout) =>
        layout.SlotRanks.Select(pair => new DeviceSlotRankRow { DeviceId = layout.Id.Value, StockerNumber = pair.Key.Stocker, SlotNumber = pair.Key.Slot, Rank = pair.Value });

    public void SaveDevice(DeviceLayout layout)
    {
        ArgumentNullException.ThrowIfNull(layout);

        using var context = _createContext();
        var row = context.Devices.Find(layout.Id.Value);
        if (row is null)
        {
            row = new DeviceRow { Id = layout.Id.Value };
            context.Devices.Add(row);
        }

        row.TransferPanel = layout.TransferPanel.Value;
        context.DeviceStockers.RemoveRange(context.DeviceStockers.Where(s => s.DeviceId == layout.Id.Value));
        context.DeviceStockers.AddRange(layout.SlotsPerStocker.Select((slots, index) => new DeviceStockerRow
        {
            DeviceId = layout.Id.Value,
            StockerNumber = index + 1,
            SlotCount = slots,
        }));
        context.DeviceSlotRanks.RemoveRange(context.DeviceSlotRanks.Where(s => s.DeviceId == layout.Id.Value));
        context.DeviceSlotRanks.AddRange(RankRows(layout));
        context.SaveChanges();
    }

    public void DeleteDevice(DeviceId device)
    {
        using var context = _createContext();
        if (context.Devices.Find(device.Value) is { } row)
        {
            // ストッカーとストッカーの設定の行は、DB の外部キーで一緒に消える
            context.Devices.Remove(row);
            context.SaveChanges();
        }
    }

    public void SaveStation(StationLayout layout)
    {
        ArgumentNullException.ThrowIfNull(layout);

        using var context = _createContext();
        var row = context.Stations.Find(layout.Id.Value);
        if (row is null)
        {
            context.Stations.Add(new StationRow { Id = layout.Id.Value, TransferPanel = layout.TransferPanel.Value });
        }
        else
        {
            row.TransferPanel = layout.TransferPanel.Value;
        }

        context.SaveChanges();
    }

    public void DeleteStation(StationId station)
    {
        using var context = _createContext();
        if (context.Stations.Find(station.Value) is { } row)
        {
            context.Stations.Remove(row);
            context.SaveChanges();
        }
    }
}
