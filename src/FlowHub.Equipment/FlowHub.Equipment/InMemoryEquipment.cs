using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Equipment.Application;
using FlowHub.Equipment.Contracts;
using FlowHub.Equipment.Domain;
using FlowHub.Equipment.Infrastructure;

namespace FlowHub.Equipment;

/// <summary>
/// DB に残さない、受け渡す相手の登録を作る（テストと、DB を使わない組み立てのため）。DB に残すものは <see cref="EquipmentDatabase"/>。
/// </summary>
public static class InMemoryEquipment
{
    /// <summary>まだ何も登録していない、DB に残さない受け渡す相手（装置、ステーション）の登録。</summary>
    public static IEquipmentRegistry Create() => new EquipmentRegistry(new InMemoryEquipmentRepository(), NoTransports.Instance);

    /// <summary>
    /// まだ何も登録していない、DB に残さない登録。<paramref name="transports"/> に、まだ終わっていない搬送があるあいだは、その相手の受け渡しパネルを変えさせない。
    /// </summary>
    public static IEquipmentRegistry Create(Dispatching.Contracts.ITransportEndpoints transports)
    {
        ArgumentNullException.ThrowIfNull(transports);
        return new EquipmentRegistry(new InMemoryEquipmentRepository(), transports);
    }

    /// <summary>受け渡しの窓口を作る（出した許可はメモリーにだけ持つ。DB を使う組み立てでも、これを使う）。</summary>
    /// <param name="gateway">受け渡しの相手に、許可を出すポート。</param>
    /// <param name="publisher">完了を、許可を出した要求元へ届ける（<see cref="TransferReported"/>）。</param>
    public static TransferDesk CreateTransferDesk(ITransferGateway gateway, IEventPublisher publisher, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(gateway);
        ArgumentNullException.ThrowIfNull(publisher);
        ArgumentNullException.ThrowIfNull(timeProvider);
        return new TransferDesk(gateway, publisher, timeProvider);
    }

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
