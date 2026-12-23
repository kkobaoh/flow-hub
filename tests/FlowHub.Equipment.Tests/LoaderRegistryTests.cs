using FlowHub.Equipment.Contracts;
using FlowHub.Map.Contracts;

namespace FlowHub.Equipment.Tests;

/// <summary>ローダーの登録（シリアルナンバー、受け渡しパネル）のテスト。DB に残さない登録を使う。</summary>
public class LoaderRegistryTests
{
    private static readonly LoaderSerialNumber Ld1 = new("LD0001");
    private static readonly LoaderSerialNumber Ld2 = new("LD0002");
    private static readonly IReadOnlySet<PanelId> Panels = new HashSet<PanelId> { new("P1"), new("P2"), new("P3") };

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static LoaderRegistration Loader(LoaderSerialNumber serial, string panel) => new(serial, new PanelId(panel), new LoaderKind("LD"));

    [Fact]
    public async Task 加えたローダーをシリアルナンバーの順に並べ探せる()
    {
        var registry = InMemoryEquipment.Create();

        Assert.Equal(RegistrationResult.Saved, await registry.AddAsync(Loader(Ld2, "P2"), Panels, Token));
        Assert.Equal(RegistrationResult.Saved, await registry.AddAsync(Loader(Ld1, "P1"), Panels, Token));

        Assert.Equal([Loader(Ld1, "P1"), Loader(Ld2, "P2")], registry.ListLoaders());
        Assert.Equal(Loader(Ld1, "P1"), Assert.IsType<RegisteredLoader>(registry.Find(Ld1)).Registration);
        Assert.IsType<UnknownLoader>(registry.Find(new LoaderSerialNumber("LD0009")));
    }

    [Fact]
    public async Task 同じシリアルナンバーは2回加えられない()
    {
        var registry = InMemoryEquipment.Create();
        await registry.AddAsync(Loader(Ld1, "P1"), Panels, Token);

        Assert.Equal(RegistrationResult.AlreadyRegistered, await registry.AddAsync(Loader(Ld1, "P2"), Panels, Token));
    }

    [Fact]
    public async Task 装置とステーションとローダーは同じ受け渡しパネルを使えない()
    {
        var registry = InMemoryEquipment.Create();
        await registry.AddAsync(new DeviceRegistration(new DeviceSerialNumber("DR0001"), new PanelId("P1"), new DeviceKind("DR")), Panels, Token);
        await registry.AddAsync(Loader(Ld1, "P2"), Panels, Token);
        await registry.AddAsync(new StationRegistration(new StationSerialNumber("ST0001"), new PanelId("P3")), Panels, Token);

        Assert.Equal(RegistrationResult.PanelUnavailable, await registry.AddAsync(Loader(Ld2, "P3"), Panels, Token));
        Assert.Equal(RegistrationResult.PanelUnavailable, await registry.AddAsync(new StationRegistration(new StationSerialNumber("ST0002"), new PanelId("P2")), Panels, Token));
        Assert.Equal(RegistrationResult.PanelUnavailable, await registry.AddAsync(Loader(Ld2, "P1"), Panels, Token));
        Assert.Equal(RegistrationResult.PanelUnavailable, await registry.AddAsync(Loader(Ld2, "P2"), Panels, Token));
        Assert.Equal(RegistrationResult.PanelUnavailable, await registry.AddAsync(Loader(Ld2, "X9"), Panels, Token));
        Assert.Equal(RegistrationResult.PanelUnavailable, await registry.AddAsync(new DeviceRegistration(new DeviceSerialNumber("DR0002"), new PanelId("P2"), new DeviceKind("DR")), Panels, Token));
    }

    [Fact]
    public async Task 受け渡しパネルを変えられ変えなければ使えるパネルの一覧になくてもよい()
    {
        var registry = InMemoryEquipment.Create();
        await registry.AddAsync(Loader(Ld1, "P1"), Panels, Token);
        await registry.AddAsync(Loader(Ld2, "P2"), Panels, Token);

        Assert.Equal(RegistrationResult.Saved, await registry.UpdateAsync(Loader(Ld1, "P3"), Panels, Token));
        Assert.Equal(RegistrationResult.PanelUnavailable, await registry.UpdateAsync(Loader(Ld1, "P2"), Panels, Token));
        Assert.Equal(RegistrationResult.Saved, await registry.UpdateAsync(Loader(Ld1, "P3"), new HashSet<PanelId>(), Token));
        Assert.Equal(RegistrationResult.NotFound, await registry.UpdateAsync(Loader(new LoaderSerialNumber("LD0009"), "P1"), Panels, Token));

        Assert.Equal(Loader(Ld1, "P3"), Assert.IsType<RegisteredLoader>(registry.Find(Ld1)).Registration);
    }

    [Fact]
    public async Task ローダーを消せ消したパネルはまた使える()
    {
        var registry = InMemoryEquipment.Create();
        await registry.AddAsync(Loader(Ld1, "P1"), Panels, Token);

        Assert.Equal(RegistrationResult.Saved, await registry.RemoveAsync(Ld1, Token));
        Assert.Equal(RegistrationResult.NotFound, await registry.RemoveAsync(Ld1, Token));
        Assert.Equal(RegistrationResult.Saved, await registry.AddAsync(Loader(Ld2, "P1"), Panels, Token));
    }
}
