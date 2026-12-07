using FlowHub.Equipment.Application;
using FlowHub.Equipment.Contracts;
using FlowHub.Equipment.Infrastructure;

namespace FlowHub.Equipment;

/// <summary>
/// DB に残さない、受け渡す相手の登録を作る（テストと、DB を使わない組み立てのため）。DB に残すものは <see cref="EquipmentDatabase"/>。
/// </summary>
public static class InMemoryEquipment
{
    /// <summary>まだ何も登録していない、DB に残さない装置の登録。</summary>
    public static IDeviceRegistry CreateDevices() => new DeviceRegistry(new InMemoryDeviceRegistryRepository());

    /// <summary>何も残さない保存先（登録は、<see cref="DeviceRegistry"/> がメモリに持つ）。</summary>
    private sealed class InMemoryDeviceRegistryRepository : IDeviceRegistryRepository
    {
        public Task<IReadOnlyList<DeviceRegistration>> LoadAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<DeviceRegistration>>([]);

        public Task SaveAsync(DeviceRegistration device, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task DeleteAsync(DeviceSerialNumber device, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
