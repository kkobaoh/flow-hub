using FlowHub.Equipment.Contracts;
using FlowHub.Map.Contracts;

namespace FlowHub.Equipment.Tests;

/// <summary>
/// 同じ装置の種類でなければならない装置の組（レシピの同じ工程など）のテスト。組の中で種類がずれる変え方は断る。
/// 組は、使っている相手（要求元）ごとに、まるごと置き換える。
/// </summary>
public class DeviceKindGroupTests
{
    private static readonly DeviceSerialNumber Dr1 = new("DR0001");
    private static readonly DeviceSerialNumber Dr2 = new("DR0002");
    private static readonly DeviceSerialNumber Dr3 = new("DR0003");
    private static readonly EquipmentHolder Works = new("works");
    private static readonly EquipmentHolder Consumables = new("consumables");
    private static readonly IReadOnlySet<PanelId> Panels = new HashSet<PanelId> { new("D1"), new("D2"), new("D3"), new("D4") };

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static DeviceRegistration Device(DeviceSerialNumber serial, string panel, string kind = "DR") => new(serial, new PanelId(panel), new DeviceKind(kind));

    private static DeviceKindGroup Group(string label, params DeviceSerialNumber[] devices) => new(label, devices.ToHashSet());

    /// <summary>DR0001（D1）、DR0002（D2）、DR0003（D3）を、どれも種類 DR で登録する。</summary>
    private static async Task<IEquipmentRegistry> RegistryAsync()
    {
        var registry = InMemoryEquipment.Create();
        await registry.AddAsync(Device(Dr1, "D1"), Panels, Token);
        await registry.AddAsync(Device(Dr2, "D2"), Panels, Token);
        await registry.AddAsync(Device(Dr3, "D3"), Panels, Token);
        return registry;
    }

    [Fact]
    public async Task 組の中で種類がずれる変え方は断り登録は変えない()
    {
        var registry = await RegistryAsync();
        await registry.SetKindGroupsAsync(Works, [Group("レシピ R1 の工程2", Dr1, Dr2), Group("レシピ R1 の工程1", Dr1, Dr2)], Token);

        var result = await registry.UpdateAsync(Device(Dr1, "D1", "GR"), Panels, Token);

        Assert.Equal(RegistrationResult.KindConflict, result);
        Assert.Equal(Device(Dr1, "D1"), Assert.IsType<RegisteredDevice>(registry.Find(Dr1)).Registration);
        Assert.Equal(["レシピ R1 の工程1", "レシピ R1 の工程2"], registry.KindConflicts(Dr1, new DeviceKind("GR"))); // 断ったわけ（名前の順）
    }

    [Fact]
    public async Task 組の中で種類がずれない変え方は通る()
    {
        var registry = await RegistryAsync();
        await registry.SetKindGroupsAsync(Works, [Group("レシピ R1 の工程1", Dr1, Dr2), Group("レシピ R1 の工程2", Dr3, new DeviceSerialNumber("DR0009"))], Token);

        Assert.Empty(registry.KindConflicts(Dr3, new DeviceKind("GR")));
        Assert.Equal(RegistrationResult.Saved, await registry.UpdateAsync(Device(Dr3, "D3", "GR"), Panels, Token)); // 組のほかの装置（DR0009）は登録にないので、ずれない
        Assert.Equal(RegistrationResult.Saved, await registry.UpdateAsync(Device(Dr1, "D4"), Panels, Token)); // 種類を変えなければ、組にあっても変えられる
        Assert.Empty(registry.KindConflicts(Dr1, new DeviceKind("DR"))); // 今と同じ種類は、ずれない
    }

    [Fact]
    public async Task 組は相手ごとにまるごと置き換える()
    {
        var registry = await RegistryAsync();
        await registry.SetKindGroupsAsync(Works, [Group("ワークの組", Dr1, Dr2)], Token);
        await registry.SetKindGroupsAsync(Consumables, [Group("消耗品の組", Dr1, Dr3)], Token);
        Assert.Equal(["ワークの組", "消耗品の組"], registry.KindConflicts(Dr1, new DeviceKind("GR")));

        await registry.SetKindGroupsAsync(Works, [Group("ワークの新しい組", Dr2, Dr3)], Token); // ワークの管理の組だけを置き換える

        Assert.Equal(["消耗品の組"], registry.KindConflicts(Dr1, new DeviceKind("GR")));
        Assert.Equal(RegistrationResult.KindConflict, await registry.UpdateAsync(Device(Dr1, "D1", "GR"), Panels, Token));

        await registry.SetKindGroupsAsync(Consumables, [], Token); // 空で置き換えると、その相手の組はなくなる

        Assert.Equal(RegistrationResult.Saved, await registry.UpdateAsync(Device(Dr1, "D1", "GR"), Panels, Token));
        Assert.Equal(["ワークの新しい組"], registry.KindConflicts(Dr2, new DeviceKind("GR")));
    }
}
