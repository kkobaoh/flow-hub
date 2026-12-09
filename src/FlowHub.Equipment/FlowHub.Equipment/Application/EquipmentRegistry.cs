using FlowHub.Equipment.Contracts;
using FlowHub.Map.Contracts;

namespace FlowHub.Equipment.Application;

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
/// 受け渡す相手（装置、ステーション）の登録。登録はメモリに持ち、変えるたびに先に保存する（保存に失敗したら、メモリは変えない）。
/// 受け渡しパネルが装置とステーションの間で重ならないことを、1つのロックの中で確かめる。
/// </summary>
internal sealed class EquipmentRegistry(IEquipmentRepository repository) : IEquipmentRegistry, IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);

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
        return _registrations.Loaders.FirstOrDefault(l => l.SerialNumber == loader) is { } found ? new RegisteredLoader(found) : LoaderLookup.Unknown;
    }

    public DeviceLookup Find(DeviceSerialNumber device)
    {
        ArgumentNullException.ThrowIfNull(device);
        var current = _registrations;
        return current.Devices.FirstOrDefault(d => d.SerialNumber == device) is { } found ? new RegisteredDevice(found, current.HoldersOf(device)) : DeviceLookup.Unknown;
    }

    public StationLookup Find(StationSerialNumber station)
    {
        ArgumentNullException.ThrowIfNull(station);
        return _registrations.Stations.FirstOrDefault(s => s.SerialNumber == station) is { } found ? new RegisteredStation(found) : StationLookup.Unknown;
    }

    public Task<RegistrationResult> AddAsync(DeviceRegistration device, IReadOnlySet<PanelId> availablePanels, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(availablePanels);
        return ChangeAsync(
            async current =>
            {
                if (current.Devices.Any(d => d.SerialNumber == device.SerialNumber))
                {
                    return (RegistrationResult.AlreadyRegistered, current);
                }

                if (!current.IsPanelFree(device.TransferPanel, device.SerialNumber, availablePanels))
                {
                    return (RegistrationResult.PanelUnavailable, current);
                }

                await repository.SaveAsync(device, cancellationToken).ConfigureAwait(false);
                return (RegistrationResult.Saved, current with { Devices = [.. current.Devices, device] });
            },
            cancellationToken);
    }

    public Task<RegistrationResult> UpdateAsync(DeviceRegistration device, IReadOnlySet<PanelId> availablePanels, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(availablePanels);
        return ChangeAsync(
            async current =>
            {
                if (current.Devices.FirstOrDefault(d => d.SerialNumber == device.SerialNumber) is not { } before)
                {
                    return (RegistrationResult.NotFound, current);
                }

                if (before.TransferPanel != device.TransferPanel && !current.IsPanelFree(device.TransferPanel, device.SerialNumber, availablePanels))
                {
                    return (RegistrationResult.PanelUnavailable, current);
                }

                // 種類を変えると、同じ種類でなければならない組（レシピの同じ工程など）でずれるなら、断る
                if (before.Kind != device.Kind && current.KindConflicts(device.SerialNumber, device.Kind).Count > 0)
                {
                    return (RegistrationResult.KindConflict, current);
                }

                await repository.SaveAsync(device, cancellationToken).ConfigureAwait(false);
                return (RegistrationResult.Saved, current with { Devices = [.. current.Devices.Where(d => d.SerialNumber != device.SerialNumber), device] });
            },
            cancellationToken);
    }

    public Task<RegistrationResult> RemoveAsync(DeviceSerialNumber device, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        return ChangeAsync(
            async current =>
            {
                if (!current.Devices.Any(d => d.SerialNumber == device))
                {
                    return (RegistrationResult.NotFound, current);
                }

                if (current.HoldersOf(device).Count > 0)
                {
                    return (RegistrationResult.InUse, current);
                }

                await repository.DeleteAsync(device, cancellationToken).ConfigureAwait(false);
                return (RegistrationResult.Saved, current with { Devices = [.. current.Devices.Where(d => d.SerialNumber != device)] });
            },
            cancellationToken);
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
        return ChangeAsync(
            async current =>
            {
                if (current.Stations.Any(s => s.SerialNumber == station.SerialNumber))
                {
                    return (RegistrationResult.AlreadyRegistered, current);
                }

                if (!current.IsPanelFree(station.TransferPanel, station.SerialNumber, availablePanels))
                {
                    return (RegistrationResult.PanelUnavailable, current);
                }

                await repository.SaveAsync(station, cancellationToken).ConfigureAwait(false);
                return (RegistrationResult.Saved, current with { Stations = [.. current.Stations, station] });
            },
            cancellationToken);
    }

    public Task<RegistrationResult> UpdateAsync(StationRegistration station, IReadOnlySet<PanelId> availablePanels, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(station);
        ArgumentNullException.ThrowIfNull(availablePanels);
        return ChangeAsync(
            async current =>
            {
                if (current.Stations.FirstOrDefault(s => s.SerialNumber == station.SerialNumber) is not { } before)
                {
                    return (RegistrationResult.NotFound, current);
                }

                if (before.TransferPanel != station.TransferPanel && !current.IsPanelFree(station.TransferPanel, station.SerialNumber, availablePanels))
                {
                    return (RegistrationResult.PanelUnavailable, current);
                }

                await repository.SaveAsync(station, cancellationToken).ConfigureAwait(false);
                return (RegistrationResult.Saved, current with { Stations = [.. current.Stations.Where(s => s.SerialNumber != station.SerialNumber), station] });
            },
            cancellationToken);
    }

    public Task<RegistrationResult> RemoveAsync(StationSerialNumber station, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(station);
        return ChangeAsync(
            async current =>
            {
                if (!current.Stations.Any(s => s.SerialNumber == station))
                {
                    return (RegistrationResult.NotFound, current);
                }

                await repository.DeleteAsync(station, cancellationToken).ConfigureAwait(false);
                return (RegistrationResult.Saved, current with { Stations = [.. current.Stations.Where(s => s.SerialNumber != station)] });
            },
            cancellationToken);
    }

    public Task<RegistrationResult> AddAsync(LoaderRegistration loader, IReadOnlySet<PanelId> availablePanels, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(loader);
        ArgumentNullException.ThrowIfNull(availablePanels);
        return ChangeAsync(
            async current =>
            {
                if (current.Loaders.Any(s => s.SerialNumber == loader.SerialNumber))
                {
                    return (RegistrationResult.AlreadyRegistered, current);
                }

                if (!current.IsPanelFree(loader.TransferPanel, loader.SerialNumber, availablePanels))
                {
                    return (RegistrationResult.PanelUnavailable, current);
                }

                await repository.SaveAsync(loader, cancellationToken).ConfigureAwait(false);
                return (RegistrationResult.Saved, current with { Loaders = [.. current.Loaders, loader] });
            },
            cancellationToken);
    }

    public Task<RegistrationResult> UpdateAsync(LoaderRegistration loader, IReadOnlySet<PanelId> availablePanels, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(loader);
        ArgumentNullException.ThrowIfNull(availablePanels);
        return ChangeAsync(
            async current =>
            {
                if (current.Loaders.FirstOrDefault(s => s.SerialNumber == loader.SerialNumber) is not { } before)
                {
                    return (RegistrationResult.NotFound, current);
                }

                if (before.TransferPanel != loader.TransferPanel && !current.IsPanelFree(loader.TransferPanel, loader.SerialNumber, availablePanels))
                {
                    return (RegistrationResult.PanelUnavailable, current);
                }

                await repository.SaveAsync(loader, cancellationToken).ConfigureAwait(false);
                return (RegistrationResult.Saved, current with { Loaders = [.. current.Loaders.Where(s => s.SerialNumber != loader.SerialNumber), loader] });
            },
            cancellationToken);
    }

    public Task<RegistrationResult> RemoveAsync(LoaderSerialNumber loader, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(loader);
        return ChangeAsync(
            async current =>
            {
                if (!current.Loaders.Any(s => s.SerialNumber == loader))
                {
                    return (RegistrationResult.NotFound, current);
                }

                await repository.DeleteAsync(loader, cancellationToken).ConfigureAwait(false);
                return (RegistrationResult.Saved, current with { Loaders = [.. current.Loaders.Where(s => s.SerialNumber != loader)] });
            },
            cancellationToken);
    }

    public void Dispose() => _gate.Dispose();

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
