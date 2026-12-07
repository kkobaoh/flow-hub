using FlowHub.Equipment.Contracts;
using FlowHub.Map.Contracts;

namespace FlowHub.Equipment.Application;

/// <summary>装置の登録を残す先。</summary>
internal interface IDeviceRegistryRepository
{
    Task<IReadOnlyList<DeviceRegistration>> LoadAsync(CancellationToken cancellationToken);

    /// <summary>加えるか、同じシリアルナンバーの登録を書き換える。</summary>
    Task SaveAsync(DeviceRegistration device, CancellationToken cancellationToken);

    Task DeleteAsync(DeviceSerialNumber device, CancellationToken cancellationToken);
}

/// <summary>
/// 装置の登録（シリアルナンバー、受け渡しパネル、装置の種類）。登録はメモリに持ち、変えるたびに先に保存する（保存に失敗したら、メモリは変えない）。
/// </summary>
internal sealed class DeviceRegistry(IDeviceRegistryRepository repository) : IDeviceRegistry, IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>登録（シリアルナンバーの順）。読む側は、作り直した並びを、そのまま読む。</summary>
    private volatile IReadOnlyList<DeviceRegistration> _devices = [];

    /// <summary>残してある登録を読む（起動のとき）。</summary>
    public async Task LoadAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _devices = Sorted(await repository.LoadAsync(cancellationToken).ConfigureAwait(false));
        }
        finally
        {
            _gate.Release();
        }
    }

    public IReadOnlyList<DeviceRegistration> List() => _devices;

    public DeviceLookup Find(DeviceSerialNumber device)
    {
        ArgumentNullException.ThrowIfNull(device);
        return _devices.FirstOrDefault(d => d.SerialNumber == device) is { } found ? new RegisteredDevice(found) : new UnknownDevice();
    }

    public Task<DeviceRegistrationResult> AddAsync(DeviceRegistration device, IReadOnlySet<PanelId> availablePanels, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(availablePanels);
        return ChangeAsync(
            async devices =>
            {
                if (devices.Any(d => d.SerialNumber == device.SerialNumber))
                {
                    return (DeviceRegistrationResult.AlreadyRegistered, devices);
                }

                if (!IsPanelAvailable(device, devices, availablePanels))
                {
                    return (DeviceRegistrationResult.PanelUnavailable, devices);
                }

                await repository.SaveAsync(device, cancellationToken).ConfigureAwait(false);
                return (DeviceRegistrationResult.Saved, [.. devices, device]);
            },
            cancellationToken);
    }

    public Task<DeviceRegistrationResult> UpdateAsync(DeviceRegistration device, IReadOnlySet<PanelId> availablePanels, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(availablePanels);
        return ChangeAsync(
            async devices =>
            {
                if (devices.FirstOrDefault(d => d.SerialNumber == device.SerialNumber) is not { } before)
                {
                    return (DeviceRegistrationResult.NotFound, devices);
                }

                if (before.TransferPanel != device.TransferPanel && !IsPanelAvailable(device, devices, availablePanels))
                {
                    return (DeviceRegistrationResult.PanelUnavailable, devices);
                }

                await repository.SaveAsync(device, cancellationToken).ConfigureAwait(false);
                return (DeviceRegistrationResult.Saved, [.. devices.Where(d => d.SerialNumber != device.SerialNumber), device]);
            },
            cancellationToken);
    }

    public Task<DeviceRegistrationResult> RemoveAsync(DeviceSerialNumber device, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        return ChangeAsync(
            async devices =>
            {
                if (!devices.Any(d => d.SerialNumber == device))
                {
                    return (DeviceRegistrationResult.NotFound, devices);
                }

                await repository.DeleteAsync(device, cancellationToken).ConfigureAwait(false);
                return (DeviceRegistrationResult.Saved, [.. devices.Where(d => d.SerialNumber != device)]);
            },
            cancellationToken);
    }

    public void Dispose() => _gate.Dispose();

    /// <summary>使えるパネルで、ほかの装置が使っていないか。</summary>
    private static bool IsPanelAvailable(DeviceRegistration device, IReadOnlyList<DeviceRegistration> devices, IReadOnlySet<PanelId> availablePanels) =>
        availablePanels.Contains(device.TransferPanel)
        && !devices.Any(d => d.SerialNumber != device.SerialNumber && d.TransferPanel == device.TransferPanel);

    /// <summary>登録を変える。1つずつ順に行い、保存できたときだけメモリを入れ替える。</summary>
    private async Task<DeviceRegistrationResult> ChangeAsync(
        Func<IReadOnlyList<DeviceRegistration>, Task<(DeviceRegistrationResult Result, IReadOnlyList<DeviceRegistration> Devices)>> change,
        CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var (result, devices) = await change(_devices).ConfigureAwait(false);
            _devices = Sorted(devices);
            return result;
        }
        finally
        {
            _gate.Release();
        }
    }

    private static DeviceRegistration[] Sorted(IEnumerable<DeviceRegistration> devices) =>
        [.. devices.OrderBy(d => d.SerialNumber.Value, StringComparer.Ordinal)];
}
