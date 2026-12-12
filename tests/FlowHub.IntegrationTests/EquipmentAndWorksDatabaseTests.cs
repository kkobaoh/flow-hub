using FlowHub.Api.Database;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.Equipment.Infrastructure;
using FlowHub.Map.Contracts;
using FlowHub.Works.Contracts;
using FlowHub.Works.Infrastructure;

namespace FlowHub.IntegrationTests;

/// <summary>
/// 受け渡す相手（Equipment）とワークの管理（Works）の DB を、ローカルの PostgreSQL で確かめる（マイグレーションを当て、残して読み直す）。
/// </summary>
public class EquipmentAndWorksDatabaseTests
{
    private static readonly DeviceSerialNumber Device = new("DR0001");
    private static readonly LoaderSerialNumber Loader = new("LD0001");
    private static readonly IReadOnlySet<PanelId> Panels = new HashSet<PanelId> { new("D1"), new("S1"), new("L1") };

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private sealed class IgnoringPublisher : IEventPublisher
    {
        public Task PublishAsync<TEvent>(TEvent integrationEvent, CancellationToken cancellationToken)
            where TEvent : IIntegrationEvent => Task.CompletedTask;
    }

    private static Task<IEquipmentRegistry> OpenEquipmentAsync(DatabaseOptions options) =>
        EquipmentDatabase.OpenAsync(
            builder => Databases.Configure(builder, options, EquipmentDatabase.Schema),
            (context, cancellationToken) => Databases.InitializeAsync(context, options, cancellationToken),
            Token);

    private static Task<IWorkSettings> OpenSettingsAsync(DatabaseOptions options, IEquipmentRegistry equipment) =>
        WorksDatabase.OpenAsync(
            builder => Databases.Configure(builder, options, WorksDatabase.Schema),
            (context, cancellationToken) => Databases.InitializeAsync(context, options, cancellationToken),
            equipment,
            new IgnoringPublisher(),
            TimeProvider.System,
            Token);

    private static Task<IWorkLedger> OpenLedgerAsync(DatabaseOptions options, IWorkSettings settings) =>
        WorksDatabase.OpenLedgerAsync(builder => Databases.Configure(builder, options, WorksDatabase.Schema), settings, new IgnoringPublisher(), TimeProvider.System, Token);

    [Fact]
    public async Task マイグレーションを当てて装置とステーションとローダーの登録を残し読み直せる()
    {
        var options = LocalPostgres.Options();
        await LocalPostgres.DropSchemaAsync(options, WorksDatabase.Schema, Token);
        await LocalPostgres.DropSchemaAsync(options, EquipmentDatabase.Schema, Token);

        var equipment = await OpenEquipmentAsync(options);
        await equipment.AddAsync(new DeviceRegistration(Device, new PanelId("D1"), new DeviceKind("DR")), Panels, Token);
        await equipment.AddAsync(new StationRegistration(new StationSerialNumber("ST0001"), new PanelId("S1")), Panels, Token);
        await equipment.AddAsync(new LoaderRegistration(Loader, new PanelId("L1")), Panels, Token);

        var reopened = await OpenEquipmentAsync(options);

        Assert.Equal([new DeviceRegistration(Device, new PanelId("D1"), new DeviceKind("DR"))], reopened.ListDevices());
        Assert.Equal([new StationRegistration(new StationSerialNumber("ST0001"), new PanelId("S1"))], reopened.ListStations());
        Assert.Equal([new LoaderRegistration(Loader, new PanelId("L1"))], reopened.ListLoaders());
    }

    [Fact]
    public async Task マイグレーションを当ててワークの設定とレシピとワークの記録を残し読み直せる()
    {
        var options = LocalPostgres.Options();
        await LocalPostgres.DropSchemaAsync(options, WorksDatabase.Schema, Token);
        await LocalPostgres.DropSchemaAsync(options, EquipmentDatabase.Schema, Token);
        var equipment = await OpenEquipmentAsync(options);
        await equipment.AddAsync(new DeviceRegistration(Device, new PanelId("D1"), new DeviceKind("DR")), Panels, Token);

        var settings = await OpenSettingsAsync(options, equipment);
        await settings.AddSizeAsync(new WorkSizeId("12インチ"), Token);
        await settings.AddFrameTypeAsync(new FrameTypeId("標準フレーム"), Token);
        await settings.AddDeviceSettingAsync(new DeviceWorkSetting(Device, WorkForm.Bare, WorkForm.Framed, 2), Token);
        await settings.AddLoaderAsync(new LoaderRegistration(Loader, new PanelId("L1")), new LoaderWorkSetting(WorkForm.Bare, WorkForm.Framed, 3), Panels, Token);
        var recipe = new Recipe(new RecipeId("R1"), [new RecipeStep([new RecipeStepDevice(Device, new DeviceDataName("cut-12"))])]);
        Assert.Equal(RecipeChange.Saved, (await settings.AddRecipeAsync(recipe, Token)).Change);
        var ledger = await OpenLedgerAsync(options, settings);
        await ledger.ReportEnteredAsync(Loader, ReadWorkId.Of(new WorkId("W-1")), Token);
        await ledger.ReportEnteredAsync(Loader, ReadWorkId.Unreadable, Token);
        Assert.Equal(DesignationResult.Designated, await ledger.DesignateAsync(new WorkId("W-1"), new RecipeId("R1"), new WorkSizeId("12インチ"), WorkPriority.Rank(2), Token));
        Assert.Equal(WorkChangeResult.Saved, await ledger.ReplaceTemporaryIdAsync(new WorkId("TMP-000001"), new WorkId("W-2"), Token));

        var reopenedSettings = await OpenSettingsAsync(options, await OpenEquipmentAsync(options));
        var reopenedLedger = await OpenLedgerAsync(options, reopenedSettings);

        Assert.Equal([new WorkSizeId("12インチ")], reopenedSettings.Sizes());
        Assert.Equal([new FrameTypeId("標準フレーム")], reopenedSettings.FrameTypes());
        Assert.Equal([new DeviceWorkSetting(Device, WorkForm.Bare, WorkForm.Framed, 2)], reopenedSettings.DeviceSettings());
        Assert.Equal(new LoaderWorkSetting(WorkForm.Bare, WorkForm.Framed, 3), Assert.IsType<LoaderConfigured>(Assert.Single(reopenedSettings.Loaders()).Setting).Setting);
        Assert.Equal([recipe], reopenedSettings.Recipes());
        Assert.Equal(ledger.Works(), reopenedLedger.Works());
        Assert.Equal([new WorkId("TMP-000001")], reopenedLedger.Works().Single(w => w.Id == new WorkId("W-2")).PreviousIds.Ids); // 直す前の ID
        Assert.Equal(new WorkId("TMP-000002"), Assert.IsType<WorkEnteredTemporarily>(await reopenedLedger.ReportEnteredAsync(Loader, ReadWorkId.Unreadable, Token)).Work);
    }
}
