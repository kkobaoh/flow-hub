using FlowHub.Equipment.Application;
using FlowHub.Equipment.Contracts;
using FlowHub.Equipment.Infrastructure;

namespace FlowHub.Equipment;

/// <summary>
/// DB に残さない、受け渡す相手の登録を作る（テストと、DB を使わない組み立てのため）。DB に残すものは <see cref="EquipmentDatabase"/>。
/// </summary>
public static class InMemoryEquipment
{
    /// <summary>まだ何も登録していない、DB に残さない受け渡す相手（装置、ステーション）の登録。</summary>
    public static IEquipmentRegistry Create() => new EquipmentRegistry(new InMemoryEquipmentRepository());

    /// <summary>何も残さない保存先（登録は、<see cref="EquipmentRegistry"/> がメモリに持つ）。</summary>
    private sealed class InMemoryEquipmentRepository : IEquipmentRepository
    {
        public Task<EquipmentRegistrations> LoadAsync(CancellationToken cancellationToken) => Task.FromResult(EquipmentRegistrations.Empty);

        public Task SaveAsync(DeviceRegistration device, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task DeleteAsync(DeviceSerialNumber device, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task SaveAsync(StationRegistration station, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task DeleteAsync(StationSerialNumber station, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task SaveAsync(LoaderRegistration loader, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task DeleteAsync(LoaderSerialNumber loader, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
