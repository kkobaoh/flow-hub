using FlowHub.Equipment.Contracts;
using FlowHub.Map.Contracts;

namespace FlowHub.Equipment.Tests;

/// <summary>装置の登録（シリアルナンバー、受け渡しパネル、装置の種類）のテスト。DB に残さない登録を使う。</summary>
public class DeviceRegistryTests
{
    private static readonly DeviceSerialNumber Dr1 = new("DR0001");
    private static readonly DeviceSerialNumber Dr2 = new("DR0002");
    private static readonly IReadOnlySet<PanelId> Panels = new HashSet<PanelId> { new("D1"), new("D2"), new("D3") };

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static DeviceRegistration Device(DeviceSerialNumber serial, string panel, string kind = "DR") => new(serial, new PanelId(panel), new DeviceKind(kind));

    [Fact]
    public async Task 加えた装置をシリアルナンバーの順に並べ探せる()
    {
        var registry = InMemoryEquipment.Create();

        Assert.Equal(RegistrationResult.Saved, await registry.AddAsync(Device(Dr2, "D2"), Panels, Token));
        Assert.Equal(RegistrationResult.Saved, await registry.AddAsync(Device(Dr1, "D1"), Panels, Token));

        Assert.Equal([Device(Dr1, "D1"), Device(Dr2, "D2")], registry.ListDevices());
        Assert.Equal(Device(Dr1, "D1"), Assert.IsType<RegisteredDevice>(registry.Find(Dr1)).Registration);
        Assert.IsType<UnknownDevice>(registry.Find(new DeviceSerialNumber("DR0009")));
    }

    [Fact]
    public async Task 同じシリアルナンバーは2回加えられない()
    {
        var registry = InMemoryEquipment.Create();
        await registry.AddAsync(Device(Dr1, "D1"), Panels, Token);

        Assert.Equal(RegistrationResult.AlreadyRegistered, await registry.AddAsync(Device(Dr1, "D2"), Panels, Token));
        Assert.Equal([Device(Dr1, "D1")], registry.ListDevices());
    }

    [Fact]
    public async Task 使える受け渡しパネルでないかほかの装置が使っているパネルには加えられない()
    {
        var registry = InMemoryEquipment.Create();
        await registry.AddAsync(Device(Dr1, "D1"), Panels, Token);

        Assert.Equal(RegistrationResult.PanelUnavailable, await registry.AddAsync(Device(Dr2, "X9"), Panels, Token));
        Assert.Equal(RegistrationResult.PanelUnavailable, await registry.AddAsync(Device(Dr2, "D1"), Panels, Token));
        Assert.Equal([Device(Dr1, "D1")], registry.ListDevices());
    }

    [Fact]
    public async Task 受け渡しパネルと装置の種類を変えられる()
    {
        var registry = InMemoryEquipment.Create();
        await registry.AddAsync(Device(Dr1, "D1"), Panels, Token);
        await registry.AddAsync(Device(Dr2, "D2"), Panels, Token);

        Assert.Equal(RegistrationResult.Saved, await registry.UpdateAsync(Device(Dr1, "D3", "GR"), Panels, Token));
        Assert.Equal(RegistrationResult.PanelUnavailable, await registry.UpdateAsync(Device(Dr1, "D2", "GR"), Panels, Token));
        Assert.Equal(RegistrationResult.NotFound, await registry.UpdateAsync(Device(new DeviceSerialNumber("DR0009"), "D1"), Panels, Token));

        Assert.Equal(Device(Dr1, "D3", "GR"), Assert.IsType<RegisteredDevice>(registry.Find(Dr1)).Registration);
    }

    [Fact]
    public async Task 受け渡しパネルを変えなければ使えるパネルの一覧になくても装置の種類を変えられる()
    {
        // マップを公開し直して、今のパネルが受け渡しパネルでなくなっていても、ほかの項目は変えられる
        var registry = InMemoryEquipment.Create();
        await registry.AddAsync(Device(Dr1, "D1"), Panels, Token);

        Assert.Equal(RegistrationResult.Saved, await registry.UpdateAsync(Device(Dr1, "D1", "GR"), new HashSet<PanelId>(), Token));
    }

    [Fact]
    public async Task 装置を消せ消したパネルはまた使える()
    {
        var registry = InMemoryEquipment.Create();
        await registry.AddAsync(Device(Dr1, "D1"), Panels, Token);

        Assert.Equal(RegistrationResult.Saved, await registry.RemoveAsync(Dr1, Token));
        Assert.Equal(RegistrationResult.NotFound, await registry.RemoveAsync(Dr1, Token));
        Assert.Equal(RegistrationResult.Saved, await registry.AddAsync(Device(Dr2, "D1"), Panels, Token));
    }
}
