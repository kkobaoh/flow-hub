using FlowHub.Equipment.Application;
using FlowHub.Equipment.Contracts;
using FlowHub.Map.Contracts;

namespace FlowHub.Equipment.Tests;

/// <summary>保存に失敗したら、メモリーの登録は変えないことのテスト（失敗する保存先の偽物を使う）。</summary>
public class EquipmentSaveFailureTests
{
    private static readonly DeviceSerialNumber Dr1 = new("DR0001");
    private static readonly IReadOnlySet<PanelId> Panels = new HashSet<PanelId> { new("D1"), new("D2") };

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static DeviceRegistration Device(string panel, string kind = "DR") => new(Dr1, new PanelId(panel), new DeviceKind(kind));

    [Fact]
    public async Task 加えるときに保存に失敗したら例外を伝え登録は増やさない()
    {
        var repository = new FailingEquipmentRepository { Fail = true };
        using var registry = new EquipmentRegistry(repository, NoTransports.Instance);

        await Assert.ThrowsAsync<IOException>(() => registry.AddAsync(Device("D1"), Panels, Token));

        Assert.Empty(registry.ListDevices());
        repository.Fail = false;
        Assert.Equal(RegistrationResult.Saved, await registry.AddAsync(Device("D1"), Panels, Token)); // 失敗のあとも、同じ頼みをやり直せる
    }

    [Fact]
    public async Task 変えるときに保存に失敗したら例外を伝え前の登録のままにする()
    {
        var repository = new FailingEquipmentRepository();
        using var registry = new EquipmentRegistry(repository, NoTransports.Instance);
        await registry.AddAsync(Device("D1"), Panels, Token);
        repository.Fail = true;

        await Assert.ThrowsAsync<IOException>(() => registry.UpdateAsync(Device("D2", "GR"), Panels, Token));

        Assert.Equal(Device("D1"), Assert.IsType<RegisteredDevice>(registry.Find(Dr1)).Registration);
    }

    [Fact]
    public async Task 消すときに保存に失敗したら例外を伝え登録は残す()
    {
        var repository = new FailingEquipmentRepository();
        using var registry = new EquipmentRegistry(repository, NoTransports.Instance);
        await registry.AddAsync(Device("D1"), Panels, Token);
        repository.Fail = true;

        await Assert.ThrowsAsync<IOException>(() => registry.RemoveAsync(Dr1, Token));

        Assert.Equal([Device("D1")], registry.ListDevices());
    }
}
