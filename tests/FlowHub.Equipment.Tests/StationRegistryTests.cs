using FlowHub.Equipment.Contracts;
using FlowHub.Map.Contracts;

namespace FlowHub.Equipment.Tests;

/// <summary>ステーションの登録（シリアルナンバー、受け渡しパネル）のテスト。DB に残さない登録を使う。</summary>
public class StationRegistryTests
{
    private static readonly StationSerialNumber St1 = new("ST0001");
    private static readonly StationSerialNumber St2 = new("ST0002");
    private static readonly IReadOnlySet<PanelId> Panels = new HashSet<PanelId> { new("P1"), new("P2"), new("P3") };

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static StationRegistration Station(StationSerialNumber serial, string panel) => new(serial, new PanelId(panel));

    [Fact]
    public async Task 加えたステーションをシリアルナンバーの順に並べ探せる()
    {
        var registry = InMemoryEquipment.Create();

        Assert.Equal(RegistrationResult.Saved, await registry.AddAsync(Station(St2, "P2"), Panels, Token));
        Assert.Equal(RegistrationResult.Saved, await registry.AddAsync(Station(St1, "P1"), Panels, Token));

        Assert.Equal([Station(St1, "P1"), Station(St2, "P2")], registry.ListStations());
        Assert.Equal(Station(St1, "P1"), Assert.IsType<RegisteredStation>(registry.Find(St1)).Registration);
        Assert.IsType<UnknownStation>(registry.Find(new StationSerialNumber("ST0009")));
    }

    [Fact]
    public async Task 同じシリアルナンバーは2回加えられない()
    {
        var registry = InMemoryEquipment.Create();
        await registry.AddAsync(Station(St1, "P1"), Panels, Token);

        Assert.Equal(RegistrationResult.AlreadyRegistered, await registry.AddAsync(Station(St1, "P2"), Panels, Token));
    }

    [Fact]
    public async Task 装置とステーションは同じ受け渡しパネルを使えない()
    {
        var registry = InMemoryEquipment.Create();
        await registry.AddAsync(new DeviceRegistration(new DeviceSerialNumber("DR0001"), new PanelId("P1"), new DeviceKind("DR")), Panels, Token);
        await registry.AddAsync(Station(St1, "P2"), Panels, Token);

        Assert.Equal(RegistrationResult.PanelUnavailable, await registry.AddAsync(Station(St2, "P1"), Panels, Token));
        Assert.Equal(RegistrationResult.PanelUnavailable, await registry.AddAsync(Station(St2, "P2"), Panels, Token));
        Assert.Equal(RegistrationResult.PanelUnavailable, await registry.AddAsync(Station(St2, "X9"), Panels, Token));
        Assert.Equal(RegistrationResult.PanelUnavailable, await registry.AddAsync(new DeviceRegistration(new DeviceSerialNumber("DR0002"), new PanelId("P2"), new DeviceKind("DR")), Panels, Token));
    }

    [Fact]
    public async Task 受け渡しパネルを変えられ変えなければ使えるパネルの一覧になくてもよい()
    {
        var registry = InMemoryEquipment.Create();
        await registry.AddAsync(Station(St1, "P1"), Panels, Token);
        await registry.AddAsync(Station(St2, "P2"), Panels, Token);

        Assert.Equal(RegistrationResult.Saved, await registry.UpdateAsync(Station(St1, "P3"), Panels, Token));
        Assert.Equal(RegistrationResult.PanelUnavailable, await registry.UpdateAsync(Station(St1, "P2"), Panels, Token));
        Assert.Equal(RegistrationResult.Saved, await registry.UpdateAsync(Station(St1, "P3"), new HashSet<PanelId>(), Token));
        Assert.Equal(RegistrationResult.NotFound, await registry.UpdateAsync(Station(new StationSerialNumber("ST0009"), "P1"), Panels, Token));

        Assert.Equal(Station(St1, "P3"), Assert.IsType<RegisteredStation>(registry.Find(St1)).Registration);
    }

    [Fact]
    public async Task ステーションを消せ消したパネルはまた使える()
    {
        var registry = InMemoryEquipment.Create();
        await registry.AddAsync(Station(St1, "P1"), Panels, Token);

        Assert.Equal(RegistrationResult.Saved, await registry.RemoveAsync(St1, Token));
        Assert.Equal(RegistrationResult.NotFound, await registry.RemoveAsync(St1, Token));
        Assert.Equal(RegistrationResult.Saved, await registry.AddAsync(Station(St2, "P1"), Panels, Token));
    }
}
