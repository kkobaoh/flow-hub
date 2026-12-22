using FlowHub.Equipment;
using FlowHub.Equipment.Contracts;
using FlowHub.Map.Contracts;
using FlowHub.Works.Application;
using FlowHub.Works.Contracts;
using Microsoft.Extensions.Time.Testing;

namespace FlowHub.Works.Tests;

/// <summary>装置のワークの設定（受け取る形、出す形、持てる数）のテスト。DB に残さない設定を使う。</summary>
public class DeviceWorkSettingTests
{
    private static readonly DeviceSerialNumber Dr1 = new("DR0001");
    private static readonly DeviceSerialNumber Dr2 = new("DR0002");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>装置 DR0001 と DR0002 を登録した装置の登録と、ワークの設定。</summary>
    private static async Task<(IWorkSettings Works, IEquipmentRegistry Devices)> SetupAsync()
    {
        var site = await WorkSite.CreateAsync([Dr1, Dr2], [], Token);
        return (site.Settings, site.Devices);
    }

    [Fact]
    public void 持てる数は1以上で形は決めた値だけ()
    {
        Assert.Equal(2, new DeviceWorkSetting(Dr1, WorkForm.Bare, WorkForm.Framed, 2).Capacity);
        Assert.Throws<ArgumentOutOfRangeException>(() => new DeviceWorkSetting(Dr1, WorkForm.Bare, WorkForm.Framed, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new DeviceWorkSetting(Dr1, (WorkForm)9, WorkForm.Framed, 1));
    }

    [Fact]
    public async Task ワークの設定を決め変え外せ決めた装置は消せない()
    {
        var (works, devices) = await SetupAsync();

        Assert.Equal(WorkSettingChangeResult.Saved, await works.AddDeviceSettingAsync(new DeviceWorkSetting(Dr2, WorkForm.Bare, WorkForm.Framed, 1), Token));
        Assert.Equal(WorkSettingChangeResult.Saved, await works.AddDeviceSettingAsync(new DeviceWorkSetting(Dr1, WorkForm.Framed, WorkForm.Framed, 2), Token));
        Assert.Equal(WorkSettingChangeResult.AlreadyRegistered, await works.AddDeviceSettingAsync(new DeviceWorkSetting(Dr1, WorkForm.Bare, WorkForm.Bare, 1), Token));
        Assert.Equal([Dr1, Dr2], works.DeviceSettings().Select(s => s.Device));
        Assert.Equal(RegistrationResult.InUse, await devices.RemoveAsync(Dr1, Token));

        Assert.Equal(WorkSettingChangeResult.Saved, await works.UpdateDeviceSettingAsync(new DeviceWorkSetting(Dr1, WorkForm.Bare, WorkForm.Framed, 3), Token));
        Assert.Equal(new DeviceWorkSetting(Dr1, WorkForm.Bare, WorkForm.Framed, 3), works.DeviceSettings()[0]);

        Assert.Equal(WorkSettingChangeResult.Saved, await works.RemoveDeviceSettingAsync(Dr1, Token));
        Assert.Equal(WorkSettingChangeResult.NotFound, await works.RemoveDeviceSettingAsync(Dr1, Token));
        Assert.Equal(WorkSettingChangeResult.NotFound, await works.UpdateDeviceSettingAsync(new DeviceWorkSetting(Dr1, WorkForm.Bare, WorkForm.Bare, 1), Token));
        Assert.Equal(RegistrationResult.Saved, await devices.RemoveAsync(Dr1, Token));
    }

    [Fact]
    public async Task ワークの設定を保存できなかったら装置を使っている相手から外れてもとに戻す()
    {
        var devices = InMemoryEquipment.Create();
        await devices.AddAsync(new DeviceRegistration(Dr1, new PanelId("D1"), new DeviceKind("DR")), new HashSet<PanelId> { new("D1") }, Token);
        using var works = new WorkSettingsService(new FailingSettingsRepository { FailDeviceSave = true }, devices, new IgnoringPublisher(), new FakeTimeProvider());

        await Assert.ThrowsAsync<IOException>(() => works.AddDeviceSettingAsync(new DeviceWorkSetting(Dr1, WorkForm.Bare, WorkForm.Framed, 1), Token));

        Assert.Empty(works.DeviceSettings());
        Assert.Equal(RegistrationResult.Saved, await devices.RemoveAsync(Dr1, Token)); // 使っている相手が残っていれば、消せない
    }

    [Fact]
    public async Task 登録にない装置にはワークの設定を決められない()
    {
        var (works, _) = await SetupAsync();

        Assert.Equal(WorkSettingChangeResult.NotFound, await works.AddDeviceSettingAsync(new DeviceWorkSetting(new DeviceSerialNumber("DR0009"), WorkForm.Bare, WorkForm.Bare, 1), Token));
        Assert.Empty(works.DeviceSettings());
    }
}
