using FlowHub.Equipment.Contracts;
using FlowHub.Map.Contracts;
using FlowHub.Works.Application;
using FlowHub.Works.Contracts;

namespace FlowHub.Works.Tests;

/// <summary>レシピ（工程の順。工程は、装置とデバイスデータの名前の組を1つ以上）のテスト。</summary>
public class RecipeTests
{
    private static readonly DeviceSerialNumber Fr1 = new("FR0001"); // フレームに載せる装置（そのまま → フレーム）
    private static readonly DeviceSerialNumber Dc1 = new("DC0001"); // フレームのワークを加工する装置
    private static readonly DeviceSerialNumber Dc2 = new("DC0002"); // 同じ種類の装置
    private static readonly DeviceSerialNumber Gr1 = new("GR0001"); // 種類の違う装置（フレーム → フレーム）
    private static readonly DeviceSerialNumber Br1 = new("BR0001"); // そのままのワークだけを受け取る装置
    private static readonly DeviceSerialNumber Nw1 = new("NW0001"); // ワークを扱わない装置

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static RecipeStepDevice Use(DeviceSerialNumber device, string data = "D-1") => new(device, new DeviceDataName(data));

    private static RecipeStep Step(params RecipeStepDevice[] devices) => new(devices);

    private static Recipe RecipeOf(string id, params RecipeStep[] steps) => new(new RecipeId(id), steps);

    /// <summary>装置を登録し、ワークの設定を決めたワークの管理。</summary>
    private static async Task<IWorkSettings> SetupAsync() => (await SetupWithDevicesAsync()).Works;

    /// <summary>装置を登録し、ワークの設定を決めたワークの管理と、装置の登録。</summary>
    private static async Task<(IWorkSettings Works, IEquipmentRegistry Devices)> SetupWithDevicesAsync()
    {
        var site = await WorkSite.CreateAsync(
            [Fr1, Dc1, Dc2, Gr1, Br1, Nw1],
            [
                new DeviceWorkSetting(Fr1, WorkForm.Bare, WorkForm.Framed, 1),
                new DeviceWorkSetting(Dc1, WorkForm.Framed, WorkForm.Framed, 1),
                new DeviceWorkSetting(Dc2, WorkForm.Framed, WorkForm.Framed, 1),
                new DeviceWorkSetting(Gr1, WorkForm.Framed, WorkForm.Framed, 1),
                new DeviceWorkSetting(Br1, WorkForm.Bare, WorkForm.Bare, 1),
            ],
            Token);
        return (site.Settings, site.Devices);
    }

    private static DeviceRegistration Registration(IEquipmentRegistry devices, DeviceSerialNumber device) =>
        ((RegisteredDevice)devices.Find(device)).Registration;

    [Fact]
    public async Task レシピで同じ工程に並んだ装置の種類を変えてずれるなら断り1台だけの工程の装置は変えられる()
    {
        var (works, devices) = await SetupWithDevicesAsync();
        await works.AddRecipeAsync(RecipeOf("R1", Step(Use(Fr1)), Step(Use(Dc1), Use(Dc2))), Token);
        var panels = new HashSet<PanelId>();

        var dc1 = Registration(devices, Dc1);
        var fr1 = Registration(devices, Fr1);
        Assert.Equal(RegistrationResult.KindConflict, await devices.UpdateAsync(dc1 with { Kind = new DeviceKind("GR") }, panels, Token));
        Assert.Equal(["レシピ R1 の工程2"], devices.KindConflicts(Dc1, new DeviceKind("GR")));
        Assert.Equal(RegistrationResult.Saved, await devices.UpdateAsync(fr1 with { Kind = new DeviceKind("FX") }, panels, Token));
        Assert.Equal(RegistrationResult.Saved, await devices.UpdateAsync(dc1 with { TransferPanel = dc1.TransferPanel }, panels, Token)); // 種類を変えなければ、変えられる

        await works.RemoveRecipeAsync(new RecipeId("R1"), Token);
        Assert.Equal(RegistrationResult.Saved, await devices.UpdateAsync(dc1 with { Kind = new DeviceKind("GR") }, panels, Token));
    }

    /// <summary>種類の組の置き換えか、レシピの保存を失敗させられるワークの管理（装置 DC0001 と DC0002 は、フレームのワークを加工する同じ種類の装置）。</summary>
    private static async Task<(WorkSettingsService Works, KindGroupsFailingRegistry Devices, FailingSettingsRepository Repository)> FailingSetupAsync()
    {
        var devices = new KindGroupsFailingRegistry(FlowHub.Equipment.InMemoryEquipment.Create());
        var repository = new FailingSettingsRepository();
        var works = new WorkSettingsService(repository, devices, new IgnoringPublisher(), new Microsoft.Extensions.Time.Testing.FakeTimeProvider());
        foreach (var device in new[] { Dc1, Dc2 })
        {
            await devices.AddAsync(new DeviceRegistration(device, new PanelId(device.Value), new DeviceKind("DC")), new HashSet<PanelId> { new(device.Value) }, Token);
            Assert.Equal(WorkSettingChangeResult.Saved, await works.AddDeviceSettingAsync(new DeviceWorkSetting(device, WorkForm.Framed, WorkForm.Framed, 1), Token));
        }

        return (works, devices, repository);
    }

    [Fact]
    public async Task 種類の組を置き換えられなければレシピを残さず何も変えない()
    {
        var (works, devices, repository) = await FailingSetupAsync();
        using var _ = works;
        devices.FailKindGroups = true;

        await Assert.ThrowsAsync<InvalidOperationException>(() => works.AddRecipeAsync(RecipeOf("R1", Step(Use(Dc1), Use(Dc2))), Token));

        Assert.Empty(repository.SavedRecipes); // 組を置き換えてから、レシピを残す（docs/domain/system.md「状態を変える処理の順番」）
        Assert.Empty(works.Recipes());
    }

    [Fact]
    public async Task レシピを残せなければ置き換えた種類の組を戻して何も変えない()
    {
        var (works, devices, repository) = await FailingSetupAsync();
        using var _ = works;
        repository.FailRecipeSave = true;

        await Assert.ThrowsAsync<IOException>(() => works.AddRecipeAsync(RecipeOf("R1", Step(Use(Dc1), Use(Dc2))), Token));

        Assert.Empty(works.Recipes());
        Assert.Empty(devices.KindConflicts(Dc1, new DeviceKind("GR"))); // 組は、前（組なし）に戻した
    }

    [Fact]
    public void レシピは工程が1つ以上で工程は装置が1つ以上で同じ装置を2回並べない()
    {
        Assert.ThrowsAny<ArgumentException>(() => new Recipe(new RecipeId("R"), []));
        Assert.ThrowsAny<ArgumentException>(() => new RecipeStep([]));
        Assert.ThrowsAny<ArgumentException>(() => Step(Use(Dc1), Use(Dc1, "D-2")));
        Assert.ThrowsAny<ArgumentException>(() => new DeviceDataName(" "));
        Assert.ThrowsAny<ArgumentException>(() => new RecipeId(""));
        Assert.Equal(RecipeOf("R", Step(Use(Dc1))), RecipeOf("R", Step(Use(Dc1))));
    }

    [Fact]
    public async Task 形がつながり同じ種類の装置どうしのレシピは保存でき名前の順に並ぶ()
    {
        var works = await SetupAsync();

        var saved = await works.AddRecipeAsync(RecipeOf("R2", Step(Use(Fr1)), Step(Use(Dc1, "cut-12"), Use(Dc2, "cut-12b")), Step(Use(Gr1))), Token);
        await works.AddRecipeAsync(RecipeOf("R1", Step(Use(Br1))), Token);

        Assert.Equal(RecipeChange.Saved, saved.Change);
        Assert.Empty(saved.Problems);
        Assert.Equal(["R1", "R2"], works.Recipes().Select(r => r.Id.Value));
        Assert.Equal(RecipeChange.AlreadyRegistered, (await works.AddRecipeAsync(RecipeOf("R1", Step(Use(Br1))), Token)).Change);
    }

    [Fact]
    public async Task ワークを扱わない装置と種類の違う装置と形のつながらない工程はどこが合わないかを返して断る()
    {
        var works = await SetupAsync();

        var result = await works.AddRecipeAsync(RecipeOf("R", Step(Use(Nw1)), Step(Use(Dc1), Use(Gr1)), Step(Use(Br1))), Token);

        Assert.Equal(RecipeChange.Invalid, result.Change);
        Assert.Equal(
            [
                new DeviceNotHandlingWorks(1, Nw1),
                new DeviceKindsDiffer(2),
                new FormsDisconnected(3, Dc1, Br1),
                new FormsDisconnected(3, Gr1, Br1),
            ],
            result.Problems);
        Assert.Empty(works.Recipes());
    }

    [Fact]
    public async Task レシピを直して消せ名前のないレシピは見つからない()
    {
        var works = await SetupAsync();
        await works.AddRecipeAsync(RecipeOf("R", Step(Use(Br1))), Token);

        Assert.Equal(RecipeChange.Saved, (await works.UpdateRecipeAsync(RecipeOf("R", Step(Use(Fr1)), Step(Use(Dc1))), Token)).Change);
        Assert.Equal(RecipeOf("R", Step(Use(Fr1)), Step(Use(Dc1))), works.Recipes().Single());
        Assert.Equal(RecipeChange.NotFound, (await works.UpdateRecipeAsync(RecipeOf("X", Step(Use(Br1))), Token)).Change);
        Assert.Equal(RecipeChange.Invalid, (await works.UpdateRecipeAsync(RecipeOf("R", Step(Use(Dc1)), Step(Use(Br1))), Token)).Change);

        Assert.Equal(WorkSettingChangeResult.Saved, await works.RemoveRecipeAsync(new RecipeId("R"), Token));
        Assert.Equal(WorkSettingChangeResult.NotFound, await works.RemoveRecipeAsync(new RecipeId("R"), Token));
    }

    [Fact]
    public async Task レシピで使っている装置はワークの設定を外せずつながらなくなる形には変えられない()
    {
        var works = await SetupAsync();
        await works.AddRecipeAsync(RecipeOf("R", Step(Use(Fr1)), Step(Use(Dc1))), Token);

        Assert.Equal(WorkSettingChangeResult.InUse, await works.RemoveDeviceSettingAsync(Dc1, Token));
        Assert.Equal(WorkSettingChangeResult.InUse, await works.UpdateDeviceSettingAsync(new DeviceWorkSetting(Dc1, WorkForm.Bare, WorkForm.Framed, 1), Token));
        Assert.Equal(WorkSettingChangeResult.Saved, await works.UpdateDeviceSettingAsync(new DeviceWorkSetting(Dc1, WorkForm.Framed, WorkForm.Bare, 3), Token));
        Assert.Equal(WorkSettingChangeResult.Saved, await works.RemoveDeviceSettingAsync(Gr1, Token));
    }
}
