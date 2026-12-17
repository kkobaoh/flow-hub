using System.Diagnostics.CodeAnalysis;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.Map.Contracts;

namespace FlowHub.Equipment.Application;

/// <summary>配車とつながない登録（初期データの投入、テストの下ごしらえ、DB を使わない組み立て）が使う：搬送はない。</summary>
internal sealed class NoTransports : ITransportEndpoints
{
    public static NoTransports Instance { get; } = new();

    public bool HasTransportWith(string endpoint) => false;
}

/// <summary>受け渡す相手の登録のまとまり（どちらも、シリアルナンバーの順）。</summary>
internal sealed record EquipmentRegistrations(IReadOnlyList<DeviceRegistration> Devices, IReadOnlyList<StationRegistration> Stations)
{
    /// <summary>ローダー（シリアルナンバーの順）。</summary>
    public IReadOnlyList<LoaderRegistration> Loaders { get; init; } = [];

    /// <summary>装置を使っている相手（DB には残さない。相手が起動のたびに付け直す）。</summary>
    public IReadOnlyDictionary<DeviceSerialNumber, IReadOnlySet<EquipmentHolder>> Holders { get; init; } = new Dictionary<DeviceSerialNumber, IReadOnlySet<EquipmentHolder>>();

    /// <summary>使っている相手ごとの、同じ種類でなければならない装置の組（DB には残さない）。</summary>
    public IReadOnlyDictionary<EquipmentHolder, IReadOnlyList<DeviceKindGroup>> KindGroups { get; init; } = new Dictionary<EquipmentHolder, IReadOnlyList<DeviceKindGroup>>();

    /// <summary>その装置の種類をそう変えたら、ほかの装置と種類がずれる組の名前（名前の順）。</summary>
    public IReadOnlyList<string> KindConflicts(DeviceSerialNumber device, DeviceKind kind) =>
        [.. KindGroups.Values.SelectMany(g => g)
            .Where(g => g.Devices.Contains(device)
                && g.Devices.Any(other => other != device && Devices.FirstOrDefault(d => d.SerialNumber == other) is { } registered && registered.Kind != kind))
            .Select(g => g.Label)
            .Distinct()
            .Order(StringComparer.Ordinal)];

    public IReadOnlySet<EquipmentHolder> HoldersOf(DeviceSerialNumber device) =>
        Holders.TryGetValue(device, out var holders) ? holders : new HashSet<EquipmentHolder>();

    public EquipmentRegistrations WithHolders(DeviceSerialNumber device, IReadOnlySet<EquipmentHolder> holders)
    {
        var next = Holders.Where(pair => pair.Key != device).ToDictionary(pair => pair.Key, pair => pair.Value);
        if (holders.Count > 0)
        {
            next[device] = holders;
        }

        return this with { Holders = next };
    }

    public static EquipmentRegistrations Empty { get; } = new([], []);

    /// <summary>
    /// 受け渡しパネルを使えるか：使えるパネルで、ほかの装置もステーションもローダーも使っていない（<paramref name="self"/> 自身は除く）。
    /// </summary>
    public bool IsPanelFree(PanelId panel, object self, IReadOnlySet<PanelId> availablePanels) =>
        availablePanels.Contains(panel)
        && !Devices.Any(d => !Equals(d.SerialNumber, self) && d.TransferPanel == panel)
        && !Stations.Any(s => !Equals(s.SerialNumber, self) && s.TransferPanel == panel)
        && !Loaders.Any(l => !Equals(l.SerialNumber, self) && l.TransferPanel == panel);

    public EquipmentRegistrations Sorted() => this with
    {
        Devices = [.. Devices.OrderBy(d => d.SerialNumber.Value, StringComparer.Ordinal)],
        Stations = [.. Stations.OrderBy(s => s.SerialNumber.Value, StringComparer.Ordinal)],
        Loaders = [.. Loaders.OrderBy(l => l.SerialNumber.Value, StringComparer.Ordinal)],
    };
}

/// <summary>
/// 受け渡す相手の種類（装置、ステーション、ローダー）ごとに違うところ：登録の並びの読み書き、シリアルナンバー、受け渡しパネル、残し方、断る決まり。
/// 加える・変える・消すの流れは、種類によらず同じ（<see cref="EquipmentRegistry"/>）。
/// </summary>
internal sealed class PartnerKind<TRegistration, TSerial>(
    Func<EquipmentRegistrations, IReadOnlyList<TRegistration>> list,
    Func<EquipmentRegistrations, IReadOnlyList<TRegistration>, EquipmentRegistrations> withList,
    Func<TRegistration, TSerial> serialOf,
    Func<TRegistration, PanelId> panelOf,
    Func<TSerial, string> referenceOf,
    Func<TRegistration, CancellationToken, Task> saveAsync,
    Func<TSerial, CancellationToken, Task> deleteAsync)
    where TRegistration : class
    where TSerial : notnull
{
    /// <summary>受け渡しの相手の参照（搬送の頼みの搬送元・搬送先と同じ値。<see cref="TransferPartnerReference"/>）。</summary>
    public Func<TSerial, string> ReferenceOf { get; } = referenceOf;

    /// <summary>登録のまとまりのうち、この種類の並び。</summary>
    public Func<EquipmentRegistrations, IReadOnlyList<TRegistration>> List { get; } = list;

    /// <summary>この種類の並びを入れ替えた、登録のまとまり。</summary>
    public Func<EquipmentRegistrations, IReadOnlyList<TRegistration>, EquipmentRegistrations> WithList { get; } = withList;

    public Func<TRegistration, TSerial> SerialOf { get; } = serialOf;

    public Func<TRegistration, PanelId> PanelOf { get; } = panelOf;

    /// <summary>加えるか、同じシリアルナンバーの登録を書き換えて残す。</summary>
    public Func<TRegistration, CancellationToken, Task> SaveAsync { get; } = saveAsync;

    public Func<TSerial, CancellationToken, Task> DeleteAsync { get; } = deleteAsync;

    /// <summary>変える前と後の登録から、変えるのを断るか（<see cref="RegistrationResult.KindConflict"/>）。決まりのない種類は断らない。</summary>
    public Func<EquipmentRegistrations, TRegistration, TRegistration, bool> ConflictsOnUpdate { get; init; } = (_, _, _) => false;

    /// <summary>使っている相手がいて、消せないか（<see cref="RegistrationResult.InUse"/>）。決まりのない種類は消せる。</summary>
    public Func<EquipmentRegistrations, TSerial, bool> InUse { get; init; } = (_, _) => false;

    /// <summary>その登録のシリアルナンバーが <paramref name="serial"/> か。</summary>
    public bool Has(TRegistration registration, TSerial serial) => EqualityComparer<TSerial>.Default.Equals(SerialOf(registration), serial);

    /// <summary>並びから、シリアルナンバーの登録を探す。</summary>
    public bool TryFind(IReadOnlyList<TRegistration> registrations, TSerial serial, [NotNullWhen(true)] out TRegistration? found)
    {
        found = registrations.FirstOrDefault(r => Has(r, serial));
        return found is not null;
    }
}

/// <summary>受け渡す相手の登録を残す先。</summary>
internal interface IEquipmentRepository
{
    Task<EquipmentRegistrations> LoadAsync(CancellationToken cancellationToken);

    /// <summary>加えるか、同じシリアルナンバーの登録を書き換える。</summary>
    Task SaveAsync(DeviceRegistration device, CancellationToken cancellationToken);

    Task DeleteAsync(DeviceSerialNumber device, CancellationToken cancellationToken);

    /// <summary>加えるか、同じシリアルナンバーの登録を書き換える。</summary>
    Task SaveAsync(StationRegistration station, CancellationToken cancellationToken);

    Task DeleteAsync(StationSerialNumber station, CancellationToken cancellationToken);

    /// <summary>加えるか、同じシリアルナンバーの登録を書き換える。</summary>
    Task SaveAsync(LoaderRegistration loader, CancellationToken cancellationToken);

    Task DeleteAsync(LoaderSerialNumber loader, CancellationToken cancellationToken);
}

/// <summary>
/// 受け渡す相手（装置、ステーション、ローダー）の登録。登録はメモリに持ち、変えるたびに先に保存する（保存に失敗したら、メモリは変えない）。
/// 受け渡しパネルが相手の間で重ならないことを、1つのロックの中で確かめる。
/// 加える・変える・消すの流れは3種類で共通にし、種類ごとの違いは <see cref="PartnerKind{TRegistration, TSerial}"/> に持たせる。
/// </summary>
/// <param name="transports">
/// 配車にある、まだ終わっていない搬送の受け渡しの相手。その相手との搬送があるあいだは、受け渡しパネルを変えさせない（ロックを取る順番は、Equipment → 配車）。
/// </param>
internal sealed class EquipmentRegistry(IEquipmentRepository repository, ITransportEndpoints transports) : IEquipmentRegistry, IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>装置。種類を変えて組がずれるなら断り、使っている相手がいるあいだは消させない。</summary>
    private readonly PartnerKind<DeviceRegistration, DeviceSerialNumber> _devices = new(
        r => r.Devices,
        (r, devices) => r with { Devices = devices },
        d => d.SerialNumber,
        d => d.TransferPanel,
        TransferPartnerReference.Of,
        repository.SaveAsync,
        repository.DeleteAsync)
    {
        // 種類を変えると、同じ種類でなければならない組（レシピの同じ工程など）でずれるなら、断る
        ConflictsOnUpdate = (current, before, after) => before.Kind != after.Kind && current.KindConflicts(after.SerialNumber, after.Kind).Count > 0,
        InUse = (current, device) => current.HoldersOf(device).Count > 0,
    };

    /// <summary>ステーション。</summary>
    private readonly PartnerKind<StationRegistration, StationSerialNumber> _stations = new(
        r => r.Stations,
        (r, stations) => r with { Stations = stations },
        s => s.SerialNumber,
        s => s.TransferPanel,
        TransferPartnerReference.Of,
        repository.SaveAsync,
        repository.DeleteAsync);

    /// <summary>ローダー。</summary>
    private readonly PartnerKind<LoaderRegistration, LoaderSerialNumber> _loaders = new(
        r => r.Loaders,
        (r, loaders) => r with { Loaders = loaders },
        l => l.SerialNumber,
        l => l.TransferPanel,
        TransferPartnerReference.Of,
        repository.SaveAsync,
        repository.DeleteAsync);

    /// <summary>登録。読む側は、作り直したまとまりを、そのまま読む。</summary>
    private volatile EquipmentRegistrations _registrations = EquipmentRegistrations.Empty;

    /// <summary>残してある登録を読む（起動のとき）。</summary>
    public async Task LoadAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _registrations = (await repository.LoadAsync(cancellationToken).ConfigureAwait(false)).Sorted();
        }
        finally
        {
            _gate.Release();
        }
    }

    public IReadOnlyList<DeviceRegistration> ListDevices() => _registrations.Devices;

    public IReadOnlyList<StationRegistration> ListStations() => _registrations.Stations;

    public IReadOnlyList<LoaderRegistration> ListLoaders() => _registrations.Loaders;

    public LoaderLookup Find(LoaderSerialNumber loader)
    {
        ArgumentNullException.ThrowIfNull(loader);
        return _loaders.TryFind(_registrations.Loaders, loader, out var found) ? new RegisteredLoader(found) : LoaderLookup.Unknown;
    }

    public DeviceLookup Find(DeviceSerialNumber device)
    {
        ArgumentNullException.ThrowIfNull(device);
        var current = _registrations;
        return _devices.TryFind(current.Devices, device, out var found) ? new RegisteredDevice(found, current.HoldersOf(device)) : DeviceLookup.Unknown;
    }

    public StationLookup Find(StationSerialNumber station)
    {
        ArgumentNullException.ThrowIfNull(station);
        return _stations.TryFind(_registrations.Stations, station, out var found) ? new RegisteredStation(found) : StationLookup.Unknown;
    }

    public Task<RegistrationResult> AddAsync(DeviceRegistration device, IReadOnlySet<PanelId> availablePanels, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(availablePanels);
        return AddAsync(_devices, device, availablePanels, cancellationToken);
    }

    public Task<RegistrationResult> UpdateAsync(DeviceRegistration device, IReadOnlySet<PanelId> availablePanels, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(availablePanels);
        return UpdateAsync(_devices, device, availablePanels, cancellationToken);
    }

    public Task<RegistrationResult> RemoveAsync(DeviceSerialNumber device, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        return RemoveAsync(_devices, device, cancellationToken);
    }

    public Task<RegistrationResult> HoldAsync(DeviceSerialNumber device, EquipmentHolder holder, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(holder);
        return ChangeAsync(
            current => Task.FromResult(current.Devices.Any(d => d.SerialNumber == device)
                ? (RegistrationResult.Saved, current.WithHolders(device, new HashSet<EquipmentHolder>(current.HoldersOf(device)) { holder }))
                : (RegistrationResult.NotFound, current)),
            cancellationToken);
    }

    public async Task SetKindGroupsAsync(EquipmentHolder holder, IReadOnlyList<DeviceKindGroup> groups, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(holder);
        ArgumentNullException.ThrowIfNull(groups);
        DeviceKindGroup[] copied = [.. groups];
        await ChangeAsync(
            current => Task.FromResult((RegistrationResult.Saved, current with
            {
                KindGroups = new Dictionary<EquipmentHolder, IReadOnlyList<DeviceKindGroup>>(current.KindGroups) { [holder] = copied },
            })),
            cancellationToken).ConfigureAwait(false);
    }

    public IReadOnlyList<string> KindConflicts(DeviceSerialNumber device, DeviceKind kind)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(kind);
        return _registrations.KindConflicts(device, kind);
    }

    public Task<RegistrationResult> ReleaseAsync(DeviceSerialNumber device, EquipmentHolder holder, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(holder);
        return ChangeAsync(
            current => Task.FromResult((RegistrationResult.Saved, current.WithHolders(device, current.HoldersOf(device).Where(h => h != holder).ToHashSet()))),
            cancellationToken);
    }

    public Task<RegistrationResult> AddAsync(StationRegistration station, IReadOnlySet<PanelId> availablePanels, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(station);
        ArgumentNullException.ThrowIfNull(availablePanels);
        return AddAsync(_stations, station, availablePanels, cancellationToken);
    }

    public Task<RegistrationResult> UpdateAsync(StationRegistration station, IReadOnlySet<PanelId> availablePanels, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(station);
        ArgumentNullException.ThrowIfNull(availablePanels);
        return UpdateAsync(_stations, station, availablePanels, cancellationToken);
    }

    public Task<RegistrationResult> RemoveAsync(StationSerialNumber station, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(station);
        return RemoveAsync(_stations, station, cancellationToken);
    }

    public Task<RegistrationResult> AddAsync(LoaderRegistration loader, IReadOnlySet<PanelId> availablePanels, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(loader);
        ArgumentNullException.ThrowIfNull(availablePanels);
        return AddAsync(_loaders, loader, availablePanels, cancellationToken);
    }

    public Task<RegistrationResult> UpdateAsync(LoaderRegistration loader, IReadOnlySet<PanelId> availablePanels, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(loader);
        ArgumentNullException.ThrowIfNull(availablePanels);
        return UpdateAsync(_loaders, loader, availablePanels, cancellationToken);
    }

    public Task<RegistrationResult> RemoveAsync(LoaderSerialNumber loader, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(loader);
        return RemoveAsync(_loaders, loader, cancellationToken);
    }

    public void Dispose() => _gate.Dispose();

    /// <summary>加える：同じシリアルナンバーの登録がなく、受け渡しパネルが空いているときだけ、残してから加える。</summary>
    private Task<RegistrationResult> AddAsync<TRegistration, TSerial>(
        PartnerKind<TRegistration, TSerial> kind, TRegistration registration, IReadOnlySet<PanelId> availablePanels, CancellationToken cancellationToken)
        where TRegistration : class
        where TSerial : notnull
    {
        var serial = kind.SerialOf(registration);
        return ChangeAsync(
            async current =>
            {
                var registered = kind.List(current);
                if (registered.Any(r => kind.Has(r, serial)))
                {
                    return (RegistrationResult.AlreadyRegistered, current);
                }

                if (!current.IsPanelFree(kind.PanelOf(registration), serial, availablePanels))
                {
                    return (RegistrationResult.PanelUnavailable, current);
                }

                await kind.SaveAsync(registration, cancellationToken).ConfigureAwait(false);
                return (RegistrationResult.Saved, kind.WithList(current, [.. registered, registration]));
            },
            cancellationToken);
    }

    /// <summary>
    /// 変える：登録があり、受け渡しパネルを変えるなら空いていて、種類ごとの断る決まりに当たらないときだけ、残してから入れ替える。
    /// </summary>
    private Task<RegistrationResult> UpdateAsync<TRegistration, TSerial>(
        PartnerKind<TRegistration, TSerial> kind, TRegistration registration, IReadOnlySet<PanelId> availablePanels, CancellationToken cancellationToken)
        where TRegistration : class
        where TSerial : notnull
    {
        var serial = kind.SerialOf(registration);
        return ChangeAsync(
            async current =>
            {
                var registered = kind.List(current);
                if (!kind.TryFind(registered, serial, out var before))
                {
                    return (RegistrationResult.NotFound, current);
                }

                if (kind.PanelOf(before) != kind.PanelOf(registration))
                {
                    // その相手との搬送がまだ終わっていなければ、走っている AGV の行き先が変わらないように断る
                    if (transports.HasTransportWith(kind.ReferenceOf(serial)))
                    {
                        return (RegistrationResult.TransferInProgress, current);
                    }

                    if (!current.IsPanelFree(kind.PanelOf(registration), serial, availablePanels))
                    {
                        return (RegistrationResult.PanelUnavailable, current);
                    }
                }

                if (kind.ConflictsOnUpdate(current, before, registration))
                {
                    return (RegistrationResult.KindConflict, current);
                }

                await kind.SaveAsync(registration, cancellationToken).ConfigureAwait(false);
                return (RegistrationResult.Saved, kind.WithList(current, [.. registered.Where(r => !kind.Has(r, serial)), registration]));
            },
            cancellationToken);
    }

    /// <summary>消す：登録があり、使っている相手がいないときだけ、残してから消す。</summary>
    private Task<RegistrationResult> RemoveAsync<TRegistration, TSerial>(
        PartnerKind<TRegistration, TSerial> kind, TSerial serial, CancellationToken cancellationToken)
        where TRegistration : class
        where TSerial : notnull
    {
        return ChangeAsync(
            async current =>
            {
                var registered = kind.List(current);
                if (!registered.Any(r => kind.Has(r, serial)))
                {
                    return (RegistrationResult.NotFound, current);
                }

                if (kind.InUse(current, serial))
                {
                    return (RegistrationResult.InUse, current);
                }

                await kind.DeleteAsync(serial, cancellationToken).ConfigureAwait(false);
                return (RegistrationResult.Saved, kind.WithList(current, [.. registered.Where(r => !kind.Has(r, serial))]));
            },
            cancellationToken);
    }

    /// <summary>登録を変える。1つずつ順に行い、保存できたときだけメモリを入れ替える。</summary>
    private async Task<RegistrationResult> ChangeAsync(
        Func<EquipmentRegistrations, Task<(RegistrationResult Result, EquipmentRegistrations Next)>> change,
        CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var (result, next) = await change(_registrations).ConfigureAwait(false);
            _registrations = next.Sorted();
            return result;
        }
        finally
        {
            _gate.Release();
        }
    }
}
