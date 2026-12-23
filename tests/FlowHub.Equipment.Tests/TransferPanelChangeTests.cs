using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.Map.Contracts;

namespace FlowHub.Equipment.Tests;

/// <summary>
/// 受け渡しの相手との搬送がまだ終わっていないあいだは、その相手の受け渡しパネルを変えさせない（走っている AGV の行き先が変わらないように。
/// docs/domain/system.md「レビューの指摘から推奨で決定したもの」の「受け渡しパネルの変更」）。
/// </summary>
public class TransferPanelChangeTests
{
    private static readonly DeviceSerialNumber Dr1 = new("DR0001");
    private static readonly StationSerialNumber St1 = new("ST0001");
    private static readonly LoaderSerialNumber Ld1 = new("LD0001");
    private static readonly IReadOnlySet<PanelId> Panels = new HashSet<PanelId> { new("P1"), new("P2"), new("P3"), new("P4") };

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>配車にある、まだ終わっていない搬送の受け渡しの相手（テストが決める）。</summary>
    private sealed class FakeTransports : ITransportPartnerUsage
    {
        public HashSet<string> Endpoints { get; } = [];

        public bool HasTransportWith(string endpoint) => Endpoints.Contains(endpoint);
    }

    [Fact]
    public async Task 搬送がまだ終わっていない装置の受け渡しパネルは変えられず終われば変えられる()
    {
        var transports = new FakeTransports();
        var registry = InMemoryEquipment.Create(transports);
        await registry.AddAsync(new DeviceRegistration(Dr1, new PanelId("P1"), new DeviceKind("DR")), Panels, Token);
        transports.Endpoints.Add("device:DR0001");

        Assert.Equal(RegistrationResult.TransferInProgress, await registry.UpdateAsync(new DeviceRegistration(Dr1, new PanelId("P2"), new DeviceKind("DR")), Panels, Token));
        Assert.Equal(new PanelId("P1"), Assert.IsType<RegisteredDevice>(registry.Find(Dr1)).Registration.TransferPanel);

        // 受け渡しパネルを変えないなら、ほかの項目（装置の種類）は変えられる
        Assert.Equal(RegistrationResult.Saved, await registry.UpdateAsync(new DeviceRegistration(Dr1, new PanelId("P1"), new DeviceKind("GR")), Panels, Token));

        transports.Endpoints.Clear();
        Assert.Equal(RegistrationResult.Saved, await registry.UpdateAsync(new DeviceRegistration(Dr1, new PanelId("P2"), new DeviceKind("GR")), Panels, Token));
    }

    [Fact]
    public async Task 搬送がまだ終わっていないステーションとローダーの受け渡しパネルも変えられない()
    {
        var transports = new FakeTransports();
        var registry = InMemoryEquipment.Create(transports);
        await registry.AddAsync(new StationRegistration(St1, new PanelId("P1")), Panels, Token);
        await registry.AddAsync(new LoaderRegistration(Ld1, new PanelId("P2"), new LoaderKind("LD")), Panels, Token);
        transports.Endpoints.Add("station:ST0001");
        transports.Endpoints.Add("loader:LD0001");

        Assert.Equal(RegistrationResult.TransferInProgress, await registry.UpdateAsync(new StationRegistration(St1, new PanelId("P3")), Panels, Token));
        Assert.Equal(RegistrationResult.TransferInProgress, await registry.UpdateAsync(new LoaderRegistration(Ld1, new PanelId("P4"), new LoaderKind("LD")), Panels, Token));
        Assert.Equal([new StationRegistration(St1, new PanelId("P1"))], registry.ListStations());
        Assert.Equal([new LoaderRegistration(Ld1, new PanelId("P2"), new LoaderKind("LD"))], registry.ListLoaders());
    }

    [Fact]
    public async Task ほかの相手との搬送があっても受け渡しパネルは変えられる()
    {
        var transports = new FakeTransports();
        var registry = InMemoryEquipment.Create(transports);
        await registry.AddAsync(new DeviceRegistration(Dr1, new PanelId("P1"), new DeviceKind("DR")), Panels, Token);
        transports.Endpoints.Add("device:DR0002");

        Assert.Equal(RegistrationResult.Saved, await registry.UpdateAsync(new DeviceRegistration(Dr1, new PanelId("P2"), new DeviceKind("DR")), Panels, Token));
    }
}
