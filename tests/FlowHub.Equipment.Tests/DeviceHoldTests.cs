using FlowHub.Equipment.Contracts;
using FlowHub.Map.Contracts;

namespace FlowHub.Equipment.Tests;

/// <summary>装置を使っている相手（ワークの管理など）がいるあいだは、装置を消せないことのテスト。</summary>
public class DeviceHoldTests
{
    private static readonly DeviceSerialNumber Dr1 = new("DR0001");
    private static readonly EquipmentHolder Works = new("works");
    private static readonly IReadOnlySet<PanelId> Panels = new HashSet<PanelId> { new("D1") };

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 使っている相手がいる装置は消せず手放したら消せる()
    {
        var registry = InMemoryEquipment.Create();
        await registry.AddAsync(new DeviceRegistration(Dr1, new PanelId("D1"), new DeviceKind("DR")), Panels, Token);

        Assert.Equal(RegistrationResult.Saved, await registry.HoldAsync(Dr1, Works, Token));
        Assert.Equal([Works], Assert.IsType<RegisteredDevice>(registry.Find(Dr1)).Holders);
        Assert.Equal(RegistrationResult.InUse, await registry.RemoveAsync(Dr1, Token));

        Assert.Equal(RegistrationResult.Saved, await registry.ReleaseAsync(Dr1, Works, Token));
        Assert.Empty(Assert.IsType<RegisteredDevice>(registry.Find(Dr1)).Holders);
        Assert.Equal(RegistrationResult.Saved, await registry.RemoveAsync(Dr1, Token));
    }

    [Fact]
    public async Task 登録にない装置は使えず手放すのは何度でもよい()
    {
        var registry = InMemoryEquipment.Create();

        Assert.Equal(RegistrationResult.NotFound, await registry.HoldAsync(Dr1, Works, Token));
        Assert.Equal(RegistrationResult.Saved, await registry.ReleaseAsync(Dr1, Works, Token));
    }

    [Fact]
    public void 使っている相手の名前は空にできない()
    {
        Assert.ThrowsAny<ArgumentException>(() => new EquipmentHolder(" "));
    }
}
