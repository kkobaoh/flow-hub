using System.Diagnostics.CodeAnalysis;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Consumables.Application;
using FlowHub.Dispatching.Contracts;
using FlowHub.Map;
using FlowHub.Map.Contracts;
using Microsoft.EntityFrameworkCore;
using FlowHub.Consumables.Contracts;
using FlowHub.Equipment.Contracts;

namespace FlowHub.Consumables.Infrastructure;

/// <summary>
/// 消耗品の管理のコンテキストの DB の入り口。DbContext は外に出さず、DB の設定を受け取って保存場所を開く。
/// </summary>
public static class ConsumablesDatabase
{
    /// <summary>消耗品の管理のコンテキストのスキーマ名（SQLite ではファイル名）。</summary>
    public const string Schema = "consumables";

    /// <summary>
    /// DB の作り（マイグレーションを当てたか）だけを見る・当てるために開く。中の記録は読まない。使い終えたら Dispose する。
    /// </summary>
    /// <param name="configure">DB の設定（PostgreSQL か SQLite か、つなぎ先）。</param>
    public static DbContext OpenSchema(Action<DbContextOptionsBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        var builder = new DbContextOptionsBuilder<ConsumablesDbContext>();
        configure(builder);
        return new ConsumablesDbContext(builder.Options);
    }

    /// <summary>
    /// 消耗品の管理の保存場所を開く。DB を使える状態にしてから返す。
    /// </summary>
    /// <param name="configure">DB の設定（PostgreSQL か SQLite か、つなぎ先）。</param>
    /// <param name="initialize">DB を使える状態にする（マイグレーションを当てる、テーブルを作る）。</param>
    /// <param name="equipment">
    /// 受け渡す相手の登録（Equipment）。装置とステーションの受け渡しパネルは、ここから読む（消耗品の管理の DB には持たない）。
    /// 登録にある装置とステーションが、消耗品の管理の装置とステーションになる。
    /// </param>
    public static async Task<IConsumablesStore> OpenAsync(
        Action<DbContextOptionsBuilder> configure,
        Func<DbContext, CancellationToken, Task> initialize,
        IEquipmentDirectory equipment,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(configure);
        ArgumentNullException.ThrowIfNull(initialize);
        ArgumentNullException.ThrowIfNull(equipment);

        var builder = new DbContextOptionsBuilder<ConsumablesDbContext>();
        configure(builder);
        var options = builder.Options;

        await using (var context = new ConsumablesDbContext(options))
        {
            await initialize(context, cancellationToken).ConfigureAwait(false);
        }

        return new DbConsumablesStore(() => new ConsumablesDbContext(options), equipment);
    }

    /// <summary>
    /// 入れ物の記録の窓口（消耗品のスタンダード）を、DB に残すものとして開く。残してある記録を読む（AGV の中だった入れ物は、所在不明にして残し直す）。
    /// </summary>
    /// <param name="consumables">消耗品の管理（入れ物を運ぶために要る構成の写しを読む）。</param>
    /// <param name="requester">上位の頼みの搬送の要求元。</param>
    /// <param name="externalCallTimeout">受け渡しの相手へ許可を送るときに待つ時間。</param>
    public static async Task<ContainerLedger> OpenContainerLedgerAsync(
        Action<DbContextOptionsBuilder> configure,
        Func<DbContext, CancellationToken, Task> initialize,
        ConsumablesService consumables,
        IDispatchingService dispatching,
        ITransferDesk desk,
        IEventPublisher publisher,
        TimeProvider timeProvider,
        string requester,
        TimeSpan externalCallTimeout,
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
        }

        return await ContainerLedger.OpenAsync(
            new DbContainerStore(() => new ConsumablesDbContext(options)), consumables, dispatching, desk, publisher, timeProvider, requester, externalCallTimeout, cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>
/// 消耗品の管理の保存場所（DB）。装置、ステーション、加工の種類、品種（構成のデータ）と、
/// 実行中に変わるストッカーの設定と入庫の予定を持つ。
/// </summary>
internal sealed class DbConsumablesStore : IConsumablesStore
{
    private readonly Func<ConsumablesDbContext> _createContext;
    private readonly IEquipmentDirectory _equipment;

    internal DbConsumablesStore(Func<ConsumablesDbContext> createContext, IEquipmentDirectory equipment)
    {
        _createContext = createContext;
        _equipment = equipment;
    }

    /// <summary>束で残している途中の DbContext（その束を残している流れの中だけで見える）。</summary>
    private readonly AsyncLocal<ConsumablesDbContext?> _batch = new();

    public void SaveTogether(Action writes)
    {
        ArgumentNullException.ThrowIfNull(writes);
        if (_batch.Value is not null)
        {
            writes(); // もう束の中（同じトランザクションに入れる）
            return;
        }

        using var context = _createContext();
        using var transaction = context.Database.BeginTransaction();
        _batch.Value = context;
        try
        {
            writes();
            transaction.Commit(); // 途中で失敗したら、コミットせずに捨てる（どれも残らない）
        }
        finally
        {
            _batch.Value = null;
        }
    }

    /// <summary>自分のトランザクションを始める。束の中なら始めない（束のトランザクションに入っている）。</summary>
    private Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction? BeginUnlessBatched(ConsumablesDbContext context) =>
        _batch.Value is null ? context.Database.BeginTransaction() : null;

    /// <summary>書き込みに使う DbContext。束の中なら束の DbContext を借り（使い終えたら追跡を捨てるだけ）、そうでなければ作って使い終えたら捨てる。</summary>
    private ContextLease Lease() => _batch.Value is { } batch ? new ContextLease(batch, owned: false) : new ContextLease(_createContext(), owned: true);

    private readonly struct ContextLease(ConsumablesDbContext context, bool owned) : IDisposable
    {
        public ConsumablesDbContext Context { get; } = context;

        public void Dispose()
        {
            if (owned)
            {
                Context.Dispose();
            }
            else
            {
                Context.ChangeTracker.Clear(); // 束の中の次の書き込みが、同じキーの行を新しく扱えるように
            }
        }
    }

    // ---- これまでの動き ----

    public void Append(IReadOnlyList<ConsumableHistoryEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        using var lease = Lease();
        var context = lease.Context;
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
        using var lease = Lease();
        var context = lease.Context;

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
        using var lease = Lease();
        var context = lease.Context;
        context.History.Where(h => h.AtUtcTicks < cutoff.UtcTicks).ExecuteDelete();
    }

    // ---- 「廃棄した」記録 ----

    public void SaveDiscarded(DiscardedConsumable discarded)
    {
        ArgumentNullException.ThrowIfNull(discarded);
        using var lease = Lease();
        var context = lease.Context;
        var row = context.DiscardedConsumables.Find(discarded.Id.Value);
        if (row is null)
        {
            row = new DiscardedConsumableRow { Id = discarded.Id.Value };
            context.DiscardedConsumables.Add(row);
        }

        row.VarietyId = discarded.Variety is KnownVariety variety ? variety.Variety.Value : null;
        row.Kind = discarded.Kind is KnownStoredKind kind ? kind.Kind.Id : null;
        row.Condition = discarded.Condition.ToString();
        row.StationSerialNumber = discarded.Station.Value;
        row.AtUtcTicks = discarded.At.UtcTicks;
        context.SaveChanges();
    }

    public void DeleteDiscarded(ConsumableId id)
    {
        ArgumentNullException.ThrowIfNull(id);
        using var lease = Lease();
        var context = lease.Context;
        if (context.DiscardedConsumables.Find(id.Value) is { } row)
        {
            context.DiscardedConsumables.Remove(row);
            context.SaveChanges();
        }
    }

    public bool TryFindDiscarded(ConsumableId id, [NotNullWhen(true)] out DiscardedConsumable? discarded)
    {
        ArgumentNullException.ThrowIfNull(id);
        using var lease = Lease();
        var row = lease.Context.DiscardedConsumables.AsNoTracking().SingleOrDefault(d => d.Id == id.Value);
        discarded = row is null
            ? null
            : new DiscardedConsumable(
                id,
                row.VarietyId is { } variety ? ConsumableVariety.Of(new VarietyId(variety)) : ConsumableVariety.Unknown,
                StoredKindOf(row.Kind),
                Enum.Parse<ConsumableCondition>(row.Condition),
                new StationSerialNumber(row.StationSerialNumber),
                new DateTimeOffset(row.AtUtcTicks, TimeSpan.Zero));
        return discarded is not null;
    }

    public void DeleteDiscardedOlderThan(DateTimeOffset cutoff)
    {
        using var lease = Lease();
        lease.Context.DiscardedConsumables.Where(d => d.AtUtcTicks < cutoff.UtcTicks).ExecuteDelete();
    }

    /// <summary>列から、消耗品の種類（わからなければ null の列）を読む。</summary>
    private static StoredKind StoredKindOf(string? kind) =>
        kind is null ? StoredKind.Unknown : StoredKind.Of(ConsumableKind.All.Single(k => k.Id == kind));

    // ---- 構成のデータ ----

    /// <summary>構成のデータが、まだ何もないか。</summary>
    public async Task<bool> IsEmptyAsync(CancellationToken cancellationToken)
    {
        await using var context = _createContext();
        return !await context.Devices.AnyAsync(cancellationToken).ConfigureAwait(false)
            && !await context.Stations.AnyAsync(cancellationToken).ConfigureAwait(false)
            && !await context.ProcessTypes.AnyAsync(cancellationToken).ConfigureAwait(false)
            && !await context.PlateTypes.AnyAsync(cancellationToken).ConfigureAwait(false)
            && !await context.Varieties.AnyAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>加工の種類を登録する。</summary>
    public async Task AddProcessTypeAsync(ProcessTypeId processType, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(processType);

        await using var context = _createContext();
        context.ProcessTypes.Add(new ProcessTypeRow { Id = processType.Value });
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>プレートの種類を登録する。</summary>
    public async Task AddPlateTypeAsync(PlateTypeSettings settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);

        await using var context = _createContext();
        context.PlateTypes.Add(new PlateTypeRow { Id = settings.Id.Value, Capacity = settings.Capacity });
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>消耗品の種類の設定を登録する。加工の種類とプレートの種類は、先に登録しておく。</summary>
    public async Task AddKindAsync(ConsumableKindSettings settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);

        await using var context = _createContext();
        if (await context.ProcessTypes.FindAsync([settings.ProcessType.Value], cancellationToken).ConfigureAwait(false) is null)
        {
            throw new InvalidOperationException($"加工の種類 {settings.ProcessType} は登録されていません。");
        }

        if (settings.Carriage is PlateCarriage plate
            && await context.PlateTypes.FindAsync([plate.Plate.Value], cancellationToken).ConfigureAwait(false) is null)
        {
            throw new InvalidOperationException($"プレートの種類 {plate.Plate} は登録されていません。");
        }

        var row = new KindSettingRow { KindId = settings.Kind.Id };
        Fill(row, settings);
        context.KindSettings.Add(row);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>品種を登録する。</summary>
    public async Task AddVarietyAsync(VarietyId variety, ConsumableKind kind, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(kind);

        await using var context = _createContext();
        context.Varieties.Add(new VarietyRow { Id = variety.Value, KindId = kind.Id });
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>装置を登録する。</summary>
    public async Task AddDeviceAsync(DeviceLayout layout, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(layout);

        await using var context = _createContext();
        context.Devices.Add(new DeviceRow { Id = layout.Id.Value, PlatePlaces = layout.PlatePlaces });
        context.DeviceStockers.AddRange(layout.SlotsPerStocker.Select((slots, index) => new DeviceStockerRow
        {
            DeviceSerialNumber = layout.Id.Value,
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
        context.Stations.Add(new StationRow { Id = layout.Id.Value });
        context.StationKinds.AddRange(KindRows(layout));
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
        var stationKinds = await context.StationKinds.ToListAsync(cancellationToken).ConfigureAwait(false);
        var setting = await context.Settings.FindAsync([SettingsId], cancellationToken).ConfigureAwait(false);
        var emptyPlates = await context.EmptyPlates.ToListAsync(cancellationToken).ConfigureAwait(false);
        var reportNumbers = await context.EmptyPlatesReportNumbers.ToListAsync(cancellationToken).ConfigureAwait(false);
        var plateRecoveries = await context.PlateRecoveries.ToListAsync(cancellationToken).ConfigureAwait(false);
        var plateNeededSince = await context.PlateNeededSince.ToListAsync(cancellationToken).ConfigureAwait(false);
        var placesToCheck = await context.PlatePlacesToCheck.ToListAsync(cancellationToken).ConfigureAwait(false);
        var refusedStations = await context.RefusedStations.ToListAsync(cancellationToken).ConfigureAwait(false);
        var setupErrors = await context.SetupErrors.ToListAsync(cancellationToken).ConfigureAwait(false);
        var consumableRows = await context.Consumables.ToListAsync(cancellationToken).ConfigureAwait(false);
        var outstandingRows = await context.OutstandingReplenishments.ToListAsync(cancellationToken).ConfigureAwait(false);
        var plateRequests = await context.PlateRequests.ToListAsync(cancellationToken).ConfigureAwait(false);
        var placedPlates = await context.PlacedPlates.ToListAsync(cancellationToken).ConfigureAwait(false);
        var processTypes = await context.ProcessTypes.ToListAsync(cancellationToken).ConfigureAwait(false);
        var plateTypes = await context.PlateTypes.ToListAsync(cancellationToken).ConfigureAwait(false);
        var kinds = await context.KindSettings.ToListAsync(cancellationToken).ConfigureAwait(false);
        var varieties = await context.Varieties.ToListAsync(cancellationToken).ConfigureAwait(false);
        var settings = await context.StockerSettings.ToListAsync(cancellationToken).ConfigureAwait(false);
        var placeSettings = await context.PlatePlaceSettings.ToListAsync(cancellationToken).ConfigureAwait(false);
        var placeCounts = await context.PlatePlaceCounts.ToListAsync(cancellationToken).ConfigureAwait(false);
        var arrivals = await context.ExpectedArrivals.ToListAsync(cancellationToken).ConfigureAwait(false);

        // 装置は、装置の登録（Equipment）にあるもの。受け渡しパネルは登録から、ストッカーと置き場所は、ここの DB から読む。
        // 登録にあって、ここに設定のない装置は、ストッカーも置き場所もない装置（ワークだけの装置など）にする
        var registered = _equipment.ListDevices();
        var unregistered = devices.Select(d => d.Id).Except(registered.Select(r => r.SerialNumber.Value), StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        if (unregistered.Length > 0)
        {
            throw new InvalidOperationException($"消耗品の設定のある装置（{string.Join("、", unregistered)}）が、装置の登録（Equipment）にありません。");
        }

        // ステーションも同じ：登録にあるもの。受け渡しパネルは登録から、扱う消耗品の種類は、ここの DB から読む。
        // 登録にあって、ここに設定のないステーションは、扱う種類のないステーションにする
        var registeredStations = _equipment.ListStations();
        var unregisteredStations = stations.Select(s => s.Id).Except(registeredStations.Select(r => r.SerialNumber.Value), StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        if (unregisteredStations.Length > 0)
        {
            throw new InvalidOperationException($"消耗品の設定のあるステーション（{string.Join("、", unregisteredStations)}）が、ステーションの登録（Equipment）にありません。");
        }

        var platePlaces = devices.ToDictionary(d => d.Id, d => d.PlatePlaces, StringComparer.Ordinal);
        return new ConsumablesConfiguration(
            Devices: registered
                .OrderBy(r => r.SerialNumber.Value, StringComparer.Ordinal)
                .Select(r => new DeviceLayout(
                    r.SerialNumber,
                    r.TransferPanel,
                    stockers.Where(s => s.DeviceSerialNumber == r.SerialNumber.Value).OrderBy(s => s.StockerNumber).Select(s => s.SlotCount).ToArray(),
                    platePlaces.GetValueOrDefault(r.SerialNumber.Value))
                {
                    SlotRanks = slotRanks.Where(s => s.DeviceSerialNumber == r.SerialNumber.Value).ToDictionary(s => new SlotRef(s.StockerNumber, s.SlotNumber), s => s.Rank),
                })
                .ToArray(),
            Stations: registeredStations
                .OrderBy(r => r.SerialNumber.Value, StringComparer.Ordinal)
                .Select(r => stationKinds.Where(k => k.StationSerialNumber == r.SerialNumber.Value).Select(k => ConsumableKind.FromId(k.KindId)).ToArray() is { Length: > 0 } kindsOfStation
                    ? new StationLayout(r.SerialNumber, r.TransferPanel, kindsOfStation)
                    : StationLayout.WithoutKinds(r.SerialNumber, r.TransferPanel))
                .ToArray(),
            ProcessTypes: processTypes
                .OrderBy(p => p.Id, StringComparer.Ordinal)
                .Select(p => new ProcessTypeId(p.Id))
                .ToArray(),
            Varieties: varieties
                .OrderBy(v => v.Id, StringComparer.Ordinal)
                .Select(v => new VarietyConfiguration(new VarietyId(v.Id), ConsumableKind.FromId(v.KindId)))
                .ToArray(),
            StockerSettings: devices
                .Where(d => d.HasStockerSetting)
                .OrderBy(d => d.Id, StringComparer.Ordinal)
                .Select(d => new StockerSettingConfiguration(
                    new DeviceSerialNumber(d.Id),
                    settings.Where(s => s.DeviceSerialNumber == d.Id).ToDictionary(s => new VarietyId(s.VarietyId), s => s.Count))
                {
                    Priorities = settings
                        .Where(s => s.DeviceSerialNumber == d.Id && s.Priority is not null)
                        .ToDictionary(s => new VarietyId(s.VarietyId), s => DevicePriority.Rank(s.Priority!.Value)),
                    Places = placeSettings
                        .Where(p => p.DeviceSerialNumber == d.Id)
                        .ToDictionary(
                            p => p.Place,
                            p => new PlatePlaceSetting(placeCounts
                                .Where(c => c.DeviceSerialNumber == d.Id && c.Place == p.Place)
                                .ToDictionary(c => new VarietyId(c.VarietyId), c => c.Count))
                            {
                                Priority = p.Priority is { } rank ? DevicePriority.Rank(rank) : DevicePriority.Unranked,
                            }),
                })
                .ToArray(),
            ExpectedArrivals: arrivals
                .OrderBy(a => a.ConsumableId, StringComparer.Ordinal)
                .Select(a => new ExpectedArrival(new ConsumableId(a.ConsumableId), new VarietyId(a.VarietyId)))
                .ToArray())
        {
            Kinds = [.. ConsumableKind.All
                .Select(kind => kinds.SingleOrDefault(k => k.KindId == kind.Id))
                .OfType<KindSettingRow>()
                .Select(ToKindSettings)],
            PlateTypes = [.. plateTypes
                .OrderBy(p => p.Id, StringComparer.Ordinal)
                .Select(p => new PlateTypeSettings(new PlateTypeId(p.Id), p.Capacity))],
            StationSelection = setting is null ? StationSelectionRule.Nearest : Enum.Parse<StationSelectionRule>(setting.StationSelection),
            PlateCarrier = setting?.PlateCarrier is { } plateCarrier ? PlateCarrier.Of(new CarrierTypeId(plateCarrier)) : PlateCarrier.NotSet,
            EmptyPlates = [.. emptyPlates
                .OrderBy(e => e.StationSerialNumber, StringComparer.Ordinal)
                .ThenBy(e => e.PlateTypeId, StringComparer.Ordinal)
                .Select(e => new EmptyPlatesConfiguration(new StationSerialNumber(e.StationSerialNumber), new PlateTypeId(e.PlateTypeId), e.Count))],
            EmptyPlatesReportNumbers = [.. reportNumbers
                .OrderBy(n => n.StationSerialNumber, StringComparer.Ordinal)
                .Select(n => new EmptyPlatesReportNumberConfiguration(new StationSerialNumber(n.StationSerialNumber), n.Last))],
            PlateRequests = [.. plateRequests.OrderBy(r => r.Id).Select(ToPlateRequest)],
            PlacedPlates = [.. placedPlates
                .OrderBy(p => p.DeviceSerialNumber, StringComparer.Ordinal)
                .ThenBy(p => p.Place)
                .Select(p => new PlacedPlateConfiguration(new DeviceSerialNumber(p.DeviceSerialNumber), p.Place, new PlateTypeId(p.PlateTypeId)))],
            PlateRecoveries = [.. plateRecoveries
                .OrderBy(r => r.DeviceSerialNumber, StringComparer.Ordinal)
                .ThenBy(r => r.Place)
                .Select(r => new PlateRecoveryConfiguration(
                    new DeviceSerialNumber(r.DeviceSerialNumber), r.Place, new DateTimeOffset(r.DecidedAtUtcTicks, TimeSpan.Zero), Enum.Parse<PlateRecoveryReason>(r.Reason)))],
            PlateNeededSince = [.. plateNeededSince
                .OrderBy(n => n.DeviceSerialNumber, StringComparer.Ordinal)
                .ThenBy(n => n.Place)
                .Select(n => new PlateNeededSinceConfiguration(new DeviceSerialNumber(n.DeviceSerialNumber), n.Place, new DateTimeOffset(n.SinceUtcTicks, TimeSpan.Zero)))],
            PlatePlacesToCheck = [.. placesToCheck
                .OrderBy(c => c.DeviceSerialNumber, StringComparer.Ordinal)
                .ThenBy(c => c.Place)
                .Select(c => new PlatePlaceToCheckConfiguration(new DeviceSerialNumber(c.DeviceSerialNumber), c.Place))],
            RefusedStations = [.. refusedStations.Select(r => r.StationSerialNumber).Order(StringComparer.Ordinal).Select(id => new StationSerialNumber(id))],
            SetupErrors = [.. setupErrors
                .OrderBy(e => e.DeviceSerialNumber, StringComparer.Ordinal)
                .ThenBy(e => e.VarietyId, StringComparer.Ordinal)
                .Select(e => new SetupErrorConfiguration(new DeviceSerialNumber(e.DeviceSerialNumber), new VarietyId(e.VarietyId)))],
            Consumables = [.. consumableRows.OrderBy(c => c.Id, StringComparer.Ordinal).Select(ToStoredConsumable)],
            OutstandingReplenishments = [.. outstandingRows
                .OrderBy(o => o.VarietyId, StringComparer.Ordinal)
                .Select(o => new OutstandingReplenishment(new VarietyId(o.VarietyId), o.Count, o.WaitingSince))],
        };
    }

    // ---- 実行中に変わる構成のデータ ----

    public void SaveStockerSetting(
        DeviceSerialNumber device,
        IReadOnlyDictionary<VarietyId, int> counts,
        IReadOnlyDictionary<VarietyId, DevicePriority> priorities,
        IReadOnlyDictionary<int, PlatePlaceSetting> places)
    {
        ArgumentNullException.ThrowIfNull(counts);
        ArgumentNullException.ThrowIfNull(priorities);
        ArgumentNullException.ThrowIfNull(places);

        using var lease = Lease();

        var context = lease.Context;
        using var transaction = BeginUnlessBatched(context); // 束の中なら、束のトランザクションに入れる
        var row = context.Devices.Find(device.Value) ?? throw new InvalidOperationException($"装置 {device} は登録されていません。");
        row.HasStockerSetting = true;
        context.StockerSettings.RemoveRange(context.StockerSettings.Where(s => s.DeviceSerialNumber == device.Value));
        context.StockerSettings.AddRange(counts.Select(pair => new StockerSettingRow
        {
            DeviceSerialNumber = device.Value,
            VarietyId = pair.Key.Value,
            Count = pair.Value,
            Priority = RankOf(priorities.GetValueOrDefault(pair.Key)),
        }));
        context.PlatePlaceCounts.RemoveRange(context.PlatePlaceCounts.Where(c => c.DeviceSerialNumber == device.Value));
        context.PlatePlaceSettings.RemoveRange(context.PlatePlaceSettings.Where(p => p.DeviceSerialNumber == device.Value));
        context.SaveChanges();
        context.PlatePlaceSettings.AddRange(places.Select(pair => new PlatePlaceSettingRow
        {
            DeviceSerialNumber = device.Value,
            Place = pair.Key,
            Priority = RankOf(pair.Value.Priority),
        }));
        context.PlatePlaceCounts.AddRange(places.SelectMany(pair => pair.Value.Counts.Select(count => new PlatePlaceCountRow
        {
            DeviceSerialNumber = device.Value,
            Place = pair.Key,
            VarietyId = count.Key.Value,
            Count = count.Value,
        })));
        context.SaveChanges();
        transaction?.Commit();
    }

    /// <summary>装置ごとの優先度を、DB に入れる順位にする（順位なしは null）。</summary>
    private static int? RankOf(DevicePriority? priority) => priority switch
    {
        RankedDevicePriority ranked => ranked.Rank,
        UnrankedDevicePriority or null => null,
        var other => throw new ArgumentOutOfRangeException(nameof(priority), other, "知らない優先度です。"),
    };

    public void AddExpectedArrival(ConsumableId consumable, VarietyId variety)
    {
        using var lease = Lease();
        var context = lease.Context;
        context.ExpectedArrivals.Add(new ExpectedArrivalRow { ConsumableId = consumable.Value, VarietyId = variety.Value });
        context.SaveChanges();
    }

    public void RemoveExpectedArrival(ConsumableId consumable)
    {
        using var lease = Lease();
        var context = lease.Context;
        if (context.ExpectedArrivals.Find(consumable.Value) is { } row)
        {
            context.ExpectedArrivals.Remove(row);
            context.SaveChanges();
        }
    }

    public void SaveProcessType(ProcessTypeId processType)
    {
        using var lease = Lease();
        var context = lease.Context;
        context.ProcessTypes.Add(new ProcessTypeRow { Id = processType.Value });
        context.SaveChanges();
    }

    public void DeleteProcessType(ProcessTypeId processType)
    {
        using var lease = Lease();
        var context = lease.Context;
        if (context.ProcessTypes.Find(processType.Value) is { } row)
        {
            context.ProcessTypes.Remove(row);
            context.SaveChanges();
        }
    }

    public void SaveKind(ConsumableKindSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        using var lease = Lease();

        var context = lease.Context;
        var row = context.KindSettings.Find(settings.Kind.Id);
        if (row is null)
        {
            row = new KindSettingRow { KindId = settings.Kind.Id };
            context.KindSettings.Add(row);
        }

        Fill(row, settings);
        context.SaveChanges();
    }

    public void SavePlateType(PlateTypeSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        using var lease = Lease();

        var context = lease.Context;
        var row = context.PlateTypes.Find(settings.Id.Value);
        if (row is null)
        {
            row = new PlateTypeRow { Id = settings.Id.Value };
            context.PlateTypes.Add(row);
        }

        row.Capacity = settings.Capacity;
        context.SaveChanges();
    }

    public void DeletePlateType(PlateTypeId plateType)
    {
        using var lease = Lease();
        var context = lease.Context;
        if (context.PlateTypes.Find(plateType.Value) is { } row)
        {
            context.PlateTypes.Remove(row);
            context.SaveChanges();
        }
    }

    public void SaveVariety(VarietyId variety, ConsumableKind kind)
    {
        ArgumentNullException.ThrowIfNull(kind);

        using var lease = Lease();

        var context = lease.Context;
        var row = context.Varieties.Find(variety.Value);
        if (row is null)
        {
            context.Varieties.Add(new VarietyRow { Id = variety.Value, KindId = kind.Id });
        }
        else
        {
            row.KindId = kind.Id;
        }

        context.SaveChanges();
    }

    /// <summary>消耗品の種類の設定を、行に写す（運び方に合わない列は空にする）。</summary>
    private static void Fill(KindSettingRow row, ConsumableKindSettings settings)
    {
        row.ProcessTypeId = settings.ProcessType.Value;
        switch (settings.Carriage)
        {
            case PlateCarriage plate:
                row.PlateTypeId = plate.Plate.Value;
                row.CarrierType = null;
                row.CarrierCapacity = null;
                break;
            case CarrierCarriage carrier:
                row.PlateTypeId = null;
                row.CarrierType = carrier.Carrier.Value;
                row.CarrierCapacity = carrier.Capacity;
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(settings), settings.Carriage, "知らない運ぶものの設定です。");
        }
    }

    /// <summary>行から、消耗品の種類の設定を作る（運び方に合う列が空なら、壊れた行として例外にする）。</summary>
    private static ConsumableKindSettings ToKindSettings(KindSettingRow row)
    {
        var kind = ConsumableKind.FromId(row.KindId);
        KindCarriage carriage = (row.PlateTypeId, row.CarrierType, row.CarrierCapacity) switch
        {
            ({ } plate, null, null) => new PlateCarriage(new PlateTypeId(plate)),
            (null, { } carrier, { } capacity) => new CarrierCarriage(new CarrierTypeId(carrier), capacity),
            _ => throw new InvalidOperationException($"消耗品の種類 {row.KindId} の運ぶものの設定が壊れています。"),
        };
        return new ConsumableKindSettings(kind, new ProcessTypeId(row.ProcessTypeId), carriage);
    }

    public void DeleteVariety(VarietyId variety)
    {
        using var lease = Lease();
        var context = lease.Context;
        using var transaction = BeginUnlessBatched(context); // 束の中なら、束のトランザクションに入れる
        context.ExpectedArrivals.RemoveRange(context.ExpectedArrivals.Where(a => a.VarietyId == variety.Value));
        context.StockerSettings.RemoveRange(context.StockerSettings.Where(s => s.VarietyId == variety.Value));
        context.PlatePlaceCounts.RemoveRange(context.PlatePlaceCounts.Where(c => c.VarietyId == variety.Value));
        context.SaveChanges();
        if (context.Varieties.Find(variety.Value) is { } row)
        {
            context.Varieties.Remove(row);
            context.SaveChanges();
        }

        transaction?.Commit();
    }

    /// <summary>入れるスロットの優先順位の行（順位を設定したスロットだけ）。</summary>
    private static IEnumerable<DeviceSlotRankRow> RankRows(DeviceLayout layout) =>
        layout.SlotRanks.Select(pair => new DeviceSlotRankRow { DeviceSerialNumber = layout.Id.Value, StockerNumber = pair.Key.Stocker, SlotNumber = pair.Key.Slot, Rank = pair.Value });

    public void SaveDevice(DeviceLayout layout)
    {
        ArgumentNullException.ThrowIfNull(layout);

        using var lease = Lease();

        var context = lease.Context;
        var row = context.Devices.Find(layout.Id.Value);
        if (row is null)
        {
            row = new DeviceRow { Id = layout.Id.Value };
            context.Devices.Add(row);
        }

        row.PlatePlaces = layout.PlatePlaces;
        context.DeviceStockers.RemoveRange(context.DeviceStockers.Where(s => s.DeviceSerialNumber == layout.Id.Value));
        context.DeviceStockers.AddRange(layout.SlotsPerStocker.Select((slots, index) => new DeviceStockerRow
        {
            DeviceSerialNumber = layout.Id.Value,
            StockerNumber = index + 1,
            SlotCount = slots,
        }));
        context.DeviceSlotRanks.RemoveRange(context.DeviceSlotRanks.Where(s => s.DeviceSerialNumber == layout.Id.Value));
        context.DeviceSlotRanks.AddRange(RankRows(layout));
        context.SaveChanges();
    }

    public void DeleteDevice(DeviceSerialNumber device)
    {
        using var lease = Lease();
        var context = lease.Context;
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

        using var lease = Lease();

        var context = lease.Context;
        if (context.Stations.Find(layout.Id.Value) is null)
        {
            context.Stations.Add(new StationRow { Id = layout.Id.Value });
        }

        context.StationKinds.RemoveRange(context.StationKinds.Where(k => k.StationSerialNumber == layout.Id.Value));
        context.StationKinds.AddRange(KindRows(layout));
        context.SaveChanges();
    }

    public void SaveStationSelection(StationSelectionRule rule)
    {
        using var lease = Lease();
        var context = lease.Context;
        var row = context.Settings.Find(SettingsId);
        if (row is null)
        {
            row = new ConsumablesSettingRow { Id = SettingsId };
            context.Settings.Add(row);
        }

        row.StationSelection = rule.ToString();
        context.SaveChanges();
    }

    public void SavePlateCarrier(CarrierTypeId carrier)
    {
        ArgumentNullException.ThrowIfNull(carrier);
        using var lease = Lease();
        var context = lease.Context;
        var row = context.Settings.Find(SettingsId);
        if (row is null)
        {
            row = new ConsumablesSettingRow { Id = SettingsId, StationSelection = nameof(StationSelectionRule.Nearest) };
            context.Settings.Add(row);
        }

        row.PlateCarrier = carrier.Value;
        context.SaveChanges();
    }

    public void SaveEmptyPlates(StationSerialNumber station, PlateTypeId plateType, int count, EmptyPlatesReportNumber number)
    {
        ArgumentNullException.ThrowIfNull(station);
        ArgumentNullException.ThrowIfNull(plateType);
        ArgumentNullException.ThrowIfNull(number);
        using var lease = Lease();
        var context = lease.Context;
        var row = context.EmptyPlates.Find(station.Value, plateType.Value);
        if (row is null)
        {
            row = new EmptyPlateRow { StationSerialNumber = station.Value, PlateTypeId = plateType.Value };
            context.EmptyPlates.Add(row);
        }

        row.Count = count;

        // 枚数と番号は、一緒に保存する（片方だけ残らないように）
        var last = context.EmptyPlatesReportNumbers.Find(station.Value);
        switch (number)
        {
            case EmptyPlatesReportNumber.Sequence { Value: var value }:
                if (last is null)
                {
                    last = new EmptyPlatesReportNumberRow { StationSerialNumber = station.Value };
                    context.EmptyPlatesReportNumbers.Add(last);
                }

                last.Last = value;
                break;
            case EmptyPlatesReportNumber.RestartMark:
                if (last is not null)
                {
                    context.EmptyPlatesReportNumbers.Remove(last);
                }

                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(number), number, "知らない番号の種類です。");
        }

        context.SaveChanges();
    }

    public void SavePlateRequest(PlateRequestRecord request)
    {
        ArgumentNullException.ThrowIfNull(request);
        using var lease = Lease();
        var context = lease.Context;
        var row = context.PlateRequests.Find(request.Id.Value);
        if (row is null)
        {
            row = new PlateRequestRow { Id = request.Id.Value };
            context.PlateRequests.Add(row);
        }

        row.DeviceSerialNumber = request.Device.Value;
        row.Place = request.Place;
        row.StationSerialNumber = request.Station.Value;
        row.PlateTypeId = request.PlateType.Value;
        row.Contents = string.Join('\n', request.Contents.Select(c => $"{c.Variety.Value}={c.Count}"));
        row.Designated = string.Join('\n', request.Designated.Select(id => id.Value));
        row.RequestedAtUtcTicks = request.RequestedAt.UtcTicks;
        row.Stage = request.Stage.ToString();
        row.Made = string.Join('\n', request.Made.Select(id => id.Value));
        row.UnansweredNoticed = request.UnansweredNoticed;
        row.Priority = RankOf(request.Priority);
        row.NeededByUtcTicks = request.NeededBy.UtcTicks;
        row.TransportId = request.Delivery switch
        {
            PlateDeliveryRequested requested => requested.Transport.Value,
            PlateDeliveryNotRequested => null,
            var other => throw new ArgumentOutOfRangeException(nameof(request), other, "知らない搬送の頼みの様子です。"),
        };
        context.SaveChanges();
    }

    public void DeletePlateRequest(PlateRequestId request)
    {
        ArgumentNullException.ThrowIfNull(request);
        using var lease = Lease();
        var context = lease.Context;
        if (context.PlateRequests.Find(request.Value) is { } row)
        {
            context.PlateRequests.Remove(row);
            context.SaveChanges();
        }
    }

    public void SavePlacedPlate(DeviceSerialNumber device, int place, PlateTypeId plateType)
    {
        ArgumentNullException.ThrowIfNull(plateType);
        using var lease = Lease();
        var context = lease.Context;
        var row = context.PlacedPlates.Find(device.Value, place);
        if (row is null)
        {
            row = new PlacedPlateRow { DeviceSerialNumber = device.Value, Place = place };
            context.PlacedPlates.Add(row);
        }

        row.PlateTypeId = plateType.Value;
        context.SaveChanges();
    }

    public void DeletePlacedPlate(DeviceSerialNumber device, int place)
    {
        using var lease = Lease();
        var context = lease.Context;
        if (context.PlacedPlates.Find(device.Value, place) is { } row)
        {
            context.PlacedPlates.Remove(row);
            context.SaveChanges();
        }
    }

    public void SaveConsumable(StoredConsumable record)
    {
        ArgumentNullException.ThrowIfNull(record);
        using var lease = Lease();
        var context = lease.Context;
        var row = context.Consumables.Find(record.Id.Value);
        if (row is null)
        {
            row = new ConsumableRow { Id = record.Id.Value };
            context.Consumables.Add(row);
        }

        row.VarietyId = record.Variety is KnownVariety variety ? variety.Variety.Value : null;
        row.Kind = record.Kind is KnownStoredKind kind ? kind.Kind.Id : null;
        row.Condition = record.Condition.ToString();
        row.Location = HistoryCodec.EncodeLocation(record.Location);
        row.Check = record.Check.ToString();
        row.ArrivalOrder = record.Arrival is ArrivedAt arrival ? arrival.Order : null;
        row.ArrivedAtUtcTicks = record.Arrival is ArrivedAt arrivedAt ? arrivedAt.At.UtcTicks : null;
        row.OriginStationSerialNumber = record.Origin is KnownOrigin origin ? origin.Station.Value : null;
        row.DiscardRequestedBy = record.Discard is DiscardRequested discard ? discard.Device.Value : null;
        row.ShipmentRequestedAtUtcTicks = record.Shipment is ShipmentWaiting shipment ? shipment.RequestedAt.UtcTicks : null;
        row.DesignatedTo = record.Designation is DeviceTargeted designated ? designated.Device.Value : null;
        row.ArrivedUnregistered = record.ArrivedUnregistered;
        context.SaveChanges();
    }

    public void DeleteConsumable(ConsumableId id)
    {
        ArgumentNullException.ThrowIfNull(id);
        using var lease = Lease();
        var context = lease.Context;
        if (context.Consumables.Find(id.Value) is { } row)
        {
            context.Consumables.Remove(row);
            context.SaveChanges();
        }
    }

    public void SaveOutstandingReplenishment(OutstandingReplenishment outstanding)
    {
        ArgumentNullException.ThrowIfNull(outstanding);
        var (variety, count, since) = outstanding;
        ArgumentNullException.ThrowIfNull(variety);
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        using var lease = Lease();
        var context = lease.Context;
        var row = context.OutstandingReplenishments.Find(variety.Value);
        if (count == 0)
        {
            if (row is not null)
            {
                context.OutstandingReplenishments.Remove(row);
                context.SaveChanges();
            }

            return;
        }

        if (row is null)
        {
            // 待ちはじめた時刻は、行を作るとき（0 から増えたとき）だけ残す
            row = new OutstandingReplenishmentRow { VarietyId = variety.Value, WaitingSince = since.ToUniversalTime() };
            context.OutstandingReplenishments.Add(row);
        }

        row.Count = count;
        context.SaveChanges();
    }

    /// <summary>行から、消耗品の記録を作る。</summary>
    private static StoredConsumable ToStoredConsumable(ConsumableRow row) =>
        new(
            new ConsumableId(row.Id),
            row.VarietyId is { } variety ? ConsumableVariety.Of(new VarietyId(variety)) : ConsumableVariety.Unknown,
            StoredKindOf(row.Kind),
            Enum.Parse<ConsumableCondition>(row.Condition),
            HistoryCodec.DecodeLocation(row.Location),
            Enum.Parse<NeedsCheckReason>(row.Check))
        {
            Arrival = row.ArrivalOrder is { } order && row.ArrivedAtUtcTicks is { } at ? StoredArrival.Of(order, new DateTimeOffset(at, TimeSpan.Zero)) : StoredArrival.None,
            Origin = row.OriginStationSerialNumber is { } origin ? ConsumableOrigin.From(new StationSerialNumber(origin)) : ConsumableOrigin.Unknown,
            Discard = row.DiscardRequestedBy is { } discard ? StoredDiscard.By(new DeviceSerialNumber(discard)) : StoredDiscard.None,
            Shipment = row.ShipmentRequestedAtUtcTicks is { } requestedAt ? StoredShipment.Requested(new DateTimeOffset(requestedAt, TimeSpan.Zero)) : StoredShipment.None,
            Designation = row.DesignatedTo is { } designated ? DeviceTarget.To(new DeviceSerialNumber(designated)) : DeviceTarget.None,
            ArrivedUnregistered = row.ArrivedUnregistered,
        };

    public void SavePlateRecovery(DeviceSerialNumber device, int place, DateTimeOffset decidedAt, PlateRecoveryReason reason)
    {
        ArgumentNullException.ThrowIfNull(device);
        using var lease = Lease();
        var context = lease.Context;
        var row = context.PlateRecoveries.Find(device.Value, place);
        if (row is null)
        {
            row = new PlateRecoveryRow { DeviceSerialNumber = device.Value, Place = place };
            context.PlateRecoveries.Add(row);
        }

        row.DecidedAtUtcTicks = decidedAt.UtcTicks;
        row.Reason = reason.ToString();
        context.SaveChanges();
    }

    public void DeletePlateRecovery(DeviceSerialNumber device, int place)
    {
        ArgumentNullException.ThrowIfNull(device);
        using var lease = Lease();
        var context = lease.Context;
        if (context.PlateRecoveries.Find(device.Value, place) is { } row)
        {
            context.PlateRecoveries.Remove(row);
            context.SaveChanges();
        }
    }

    public void SavePlateNeededSince(DeviceSerialNumber device, int place, DateTimeOffset since)
    {
        ArgumentNullException.ThrowIfNull(device);
        using var lease = Lease();
        var context = lease.Context;
        var row = context.PlateNeededSince.Find(device.Value, place);
        if (row is null)
        {
            row = new PlateNeededSinceRow { DeviceSerialNumber = device.Value, Place = place };
            context.PlateNeededSince.Add(row);
        }

        row.SinceUtcTicks = since.UtcTicks;
        context.SaveChanges();
    }

    public void DeletePlateNeededSince(DeviceSerialNumber device, int place)
    {
        ArgumentNullException.ThrowIfNull(device);
        using var lease = Lease();
        var context = lease.Context;
        if (context.PlateNeededSince.Find(device.Value, place) is { } row)
        {
            context.PlateNeededSince.Remove(row);
            context.SaveChanges();
        }
    }

    public void SavePlatePlaceToCheck(DeviceSerialNumber device, int place)
    {
        ArgumentNullException.ThrowIfNull(device);
        using var lease = Lease();
        var context = lease.Context;
        if (context.PlatePlacesToCheck.Find(device.Value, place) is null)
        {
            context.PlatePlacesToCheck.Add(new PlatePlaceToCheckRow { DeviceSerialNumber = device.Value, Place = place });
            context.SaveChanges();
        }
    }

    public void DeletePlatePlaceToCheck(DeviceSerialNumber device, int place)
    {
        ArgumentNullException.ThrowIfNull(device);
        using var lease = Lease();
        var context = lease.Context;
        if (context.PlatePlacesToCheck.Find(device.Value, place) is { } row)
        {
            context.PlatePlacesToCheck.Remove(row);
            context.SaveChanges();
        }
    }

    public void SaveRefusedStation(StationSerialNumber station)
    {
        ArgumentNullException.ThrowIfNull(station);
        using var lease = Lease();
        var context = lease.Context;
        if (context.RefusedStations.Find(station.Value) is null)
        {
            context.RefusedStations.Add(new RefusedStationRow { StationSerialNumber = station.Value });
            context.SaveChanges();
        }
    }

    public void DeleteRefusedStation(StationSerialNumber station)
    {
        ArgumentNullException.ThrowIfNull(station);
        using var lease = Lease();
        var context = lease.Context;
        if (context.RefusedStations.Find(station.Value) is { } row)
        {
            context.RefusedStations.Remove(row);
            context.SaveChanges();
        }
    }

    public void SaveSetupError(DeviceSerialNumber device, VarietyId variety)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(variety);
        using var lease = Lease();
        var context = lease.Context;
        if (context.SetupErrors.Find(device.Value, variety.Value) is null)
        {
            context.SetupErrors.Add(new SetupErrorRow { DeviceSerialNumber = device.Value, VarietyId = variety.Value });
            context.SaveChanges();
        }
    }

    public void DeleteSetupErrors(DeviceSerialNumber device)
    {
        ArgumentNullException.ThrowIfNull(device);
        using var lease = Lease();
        var context = lease.Context;
        context.SetupErrors.RemoveRange(context.SetupErrors.Where(e => e.DeviceSerialNumber == device.Value));
        context.SaveChanges();
    }

    /// <summary>行から、頼んだプレートを作る。</summary>
    private static PlateRequestRecord ToPlateRequest(PlateRequestRow row)
    {
        static string[] Lines(string text) => text.Length == 0 ? [] : text.Split('\n');
        return new PlateRequestRecord(
            new PlateRequestId(row.Id),
            new DeviceSerialNumber(row.DeviceSerialNumber),
            row.Place,
            new StationSerialNumber(row.StationSerialNumber),
            new PlateTypeId(row.PlateTypeId),
            [.. Lines(row.Contents).Select(line => line.Split('=') is [var variety, var count]
                ? new PlaceCount(new VarietyId(variety), int.Parse(count, System.Globalization.CultureInfo.InvariantCulture))
                : throw new InvalidOperationException($"頼んだプレート {row.Id} の中身が壊れています（{line}）。"))],
            [.. Lines(row.Designated).Select(id => new ConsumableId(id))],
            new DateTimeOffset(row.RequestedAtUtcTicks, TimeSpan.Zero),
            Enum.Parse<PlateRequestStage>(row.Stage),
            [.. Lines(row.Made).Select(id => new ConsumableId(id))],
            row.UnansweredNoticed)
        {
            Priority = row.Priority is { } rank ? DevicePriority.Rank(rank) : DevicePriority.Unranked,
            NeededBy = new DateTimeOffset(row.NeededByUtcTicks, TimeSpan.Zero),
            Delivery = row.TransportId is { } transport ? PlateDelivery.By(new TransportId(transport)) : PlateDelivery.NotRequested,
        };
    }

    /// <summary>設定の行の ID（1行だけ）。</summary>
    private const int SettingsId = 1;

    /// <summary>ステーションが扱える消耗品の種類の行。</summary>
    private static IEnumerable<StationKindRow> KindRows(StationLayout layout) =>
        layout.Kinds.Select(kind => new StationKindRow { StationSerialNumber = layout.Id.Value, KindId = kind.Id });

    public void DeleteStation(StationSerialNumber station)
    {
        using var lease = Lease();
        var context = lease.Context;
        if (context.Stations.Find(station.Value) is { } row)
        {
            context.Stations.Remove(row);
            context.SaveChanges();
        }
    }
}
