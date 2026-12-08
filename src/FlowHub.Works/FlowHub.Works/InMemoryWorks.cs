using FlowHub.Equipment.Contracts;
using FlowHub.Works.Application;
using FlowHub.Works.Contracts;
using FlowHub.Works.Infrastructure;

namespace FlowHub.Works;

/// <summary>
/// DB に残さない、ワークの設定を作る（テストと、DB を使わない組み立てのため）。DB に残すものは <see cref="WorksDatabase"/>。
/// </summary>
public static class InMemoryWorks
{
    /// <summary>まだ何も登録していない、DB に残さないワークの設定。</summary>
    /// <param name="devices">装置の登録（ワークの設定のある装置を、使っている相手にする）。</param>
    public static IWorkSettings Create(IDeviceRegistry devices) => new WorkSettingsService(new InMemoryWorkSettingsRepository(), devices);

    /// <summary>何も残さない保存先（設定は、<see cref="WorkSettingsService"/> がメモリに持つ）。</summary>
    private sealed class InMemoryWorkSettingsRepository : IWorkSettingsRepository
    {
        public Task<WorkSettingsSnapshot> LoadAsync(CancellationToken cancellationToken) => Task.FromResult(WorkSettingsSnapshot.Empty);

        public Task AddSizeAsync(WorkSizeId size, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task DeleteSizeAsync(WorkSizeId size, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task AddFrameTypeAsync(FrameTypeId frameType, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task DeleteFrameTypeAsync(FrameTypeId frameType, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task SaveDeviceSettingAsync(DeviceWorkSetting setting, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task DeleteDeviceSettingAsync(DeviceSerialNumber device, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
