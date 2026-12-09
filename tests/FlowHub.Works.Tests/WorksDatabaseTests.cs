using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment;
using FlowHub.Equipment.Contracts;
using FlowHub.Map.Contracts;
using FlowHub.Works.Contracts;
using FlowHub.Works.Infrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace FlowHub.Works.Tests;

/// <summary>ワークの設定を DB に残すテスト。メモリ上の SQLite を使う（同じ接続を開いている間だけ中身が残る）。</summary>
public sealed class WorksDatabaseTests : IDisposable
{
    private static readonly DeviceSerialNumber Dr1 = new("DR0001");

    private readonly SqliteConnection _connection = new("Data Source=:memory:");

    public WorksDatabaseTests() => _connection.Open();

    public void Dispose() => _connection.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>装置 DR0001 を登録した、装置の登録（起動のたびに作り直す。使っている相手は DB に残らない）。</summary>
    private static async Task<IEquipmentRegistry> DevicesAsync()
    {
        var devices = InMemoryEquipment.Create();
        await devices.AddAsync(new DeviceRegistration(Dr1, new PanelId("D1"), new DeviceKind("DR")), new HashSet<PanelId> { new("D1") }, Token);
        return devices;
    }

    /// <summary>設定を開く。同じ接続を使うので、開き直すと「次に起動したとき」と同じになる。</summary>
    private Task<IWorkSettings> OpenAsync(IEquipmentRegistry devices) =>
        WorksDatabase.OpenAsync(
            builder => builder.UseSqlite(_connection),
            (context, cancellationToken) => context.Database.EnsureCreatedAsync(cancellationToken),
            devices,
            new IgnoringPublisher(),
            TimeProvider.System,
            Token);

    private sealed class IgnoringPublisher : IEventPublisher
    {
        public Task PublishAsync<TEvent>(TEvent integrationEvent, CancellationToken cancellationToken)
            where TEvent : IIntegrationEvent => Task.CompletedTask;
    }

    [Fact]
    public async Task 加えたサイズとフレームの種類は開き直しても残り消したものは残らない()
    {
        var settings = await OpenAsync(await DevicesAsync());
        await settings.AddSizeAsync(new WorkSizeId("12インチ"), Token);
        await settings.AddSizeAsync(new WorkSizeId("8インチ"), Token);
        await settings.DeleteSizeAsync(new WorkSizeId("8インチ"), Token);
        await settings.AddFrameTypeAsync(new FrameTypeId("FR"), Token);

        var reopened = await OpenAsync(await DevicesAsync());

        Assert.Equal([new WorkSizeId("12インチ")], reopened.Sizes());
        Assert.Equal([new FrameTypeId("FR")], reopened.FrameTypes());
    }

    [Fact]
    public async Task 入庫の指定をするもとは開き直しても残る()
    {
        var settings = await OpenAsync(await DevicesAsync());
        Assert.Equal(DesignationSource.Screen, settings.DesignationSource());
        await settings.SetDesignationSourceAsync(DesignationSource.Upstream, Token);

        var reopened = await OpenAsync(await DevicesAsync());

        Assert.Equal(DesignationSource.Upstream, reopened.DesignationSource());
    }

    [Fact]
    public async Task ワークを運ぶキャリアの種類は開き直しても残る()
    {
        var settings = await OpenAsync(await DevicesAsync());
        await settings.SetCarrierAsync(WorkForm.Framed, new CarrierTypeId("frame-carrier"), Token);
        await settings.SetCarrierAsync(WorkForm.Framed, new CarrierTypeId("frame-carrier-2"), Token);

        var reopened = await OpenAsync(await DevicesAsync());

        Assert.Equal(WorkCarrier.Of(new CarrierTypeId("frame-carrier-2")), reopened.CarrierFor(WorkForm.Framed));
        Assert.Equal(WorkCarrier.NotSet, reopened.CarrierFor(WorkForm.Bare));
    }

    [Fact]
    public async Task 装置のワークの設定は開き直しても残り起動したらその装置を使っている相手になる()
    {
        var settings = await OpenAsync(await DevicesAsync());
        await settings.AddDeviceSettingAsync(new DeviceWorkSetting(Dr1, WorkForm.Bare, WorkForm.Framed, 2), Token);

        var devices = await DevicesAsync();
        var reopened = await OpenAsync(devices);

        Assert.Equal([new DeviceWorkSetting(Dr1, WorkForm.Bare, WorkForm.Framed, 2)], reopened.DeviceSettings());
        Assert.Equal(RegistrationResult.InUse, await devices.RemoveAsync(Dr1, Token));
    }

    [Fact]
    public async Task ローダーの設定は開き直しても残り登録になければ起動を止める()
    {
        var devices = await DevicesAsync();
        var settings = await OpenAsync(devices);
        var loader = new LoaderSerialNumber("LD0001");
        await settings.AddLoaderAsync(new LoaderRegistration(loader, new PanelId("L1")), new LoaderWorkSetting(WorkForm.Bare, WorkForm.Framed, 3), new HashSet<PanelId> { new("L1") }, Token);

        var reopened = await OpenAsync(devices);
        Assert.Equal(new LoaderWorkSetting(WorkForm.Bare, WorkForm.Framed, 3), Assert.IsType<LoaderConfigured>(Assert.Single(reopened.Loaders()).Setting).Setting);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(async () => await OpenAsync(await DevicesAsync()));
        Assert.Contains("LD0001", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task レシピは工程と装置の並びのまま開き直しても残り消したレシピは残らない()
    {
        var devices = await DevicesAsync();
        var settings = await OpenAsync(devices);
        await settings.AddDeviceSettingAsync(new DeviceWorkSetting(Dr1, WorkForm.Bare, WorkForm.Bare, 1), Token);
        var recipe = new Recipe(new RecipeId("R1"), [new RecipeStep([new RecipeStepDevice(Dr1, new DeviceDataName("cut-12"))]), new RecipeStep([new RecipeStepDevice(Dr1, new DeviceDataName("cut-8"))])]);
        await settings.AddRecipeAsync(recipe, Token);
        await settings.AddRecipeAsync(new Recipe(new RecipeId("R2"), [new RecipeStep([new RecipeStepDevice(Dr1, new DeviceDataName("x"))])]), Token);
        await settings.RemoveRecipeAsync(new RecipeId("R2"), Token);

        var reopened = await OpenAsync(await DevicesAsync());

        Assert.Equal([recipe], reopened.Recipes());
    }

    [Fact]
    public async Task ワークの記録と写したレシピと仮のIDの通し番号は開き直しても残る()
    {
        var devices = await DevicesAsync();
        var settings = await OpenAsync(devices);
        var loader = new LoaderSerialNumber("LD0001");
        await settings.AddDeviceSettingAsync(new DeviceWorkSetting(Dr1, WorkForm.Bare, WorkForm.Framed, 1), Token);
        await settings.AddLoaderAsync(new LoaderRegistration(loader, new PanelId("L1")), new LoaderWorkSetting(WorkForm.Bare, WorkForm.Framed, 3), new HashSet<PanelId> { new("L1") }, Token);
        await settings.AddRecipeAsync(new Recipe(new RecipeId("R1"), [new RecipeStep([new RecipeStepDevice(Dr1, new DeviceDataName("cut"))])]), Token);
        await settings.AddSizeAsync(new WorkSizeId("12インチ"), Token);
        var ledger = await OpenLedgerAsync(settings);
        await ledger.ReportEnteredAsync(loader, ReadWorkId.Of(new WorkId("W-1")), Token);
        await ledger.ReportEnteredAsync(loader, ReadWorkId.Unreadable, Token);
        await ledger.DesignateAsync(new WorkId("W-1"), new RecipeId("R1"), new WorkSizeId("12インチ"), WorkPriority.Rank(2), Token);

        var reopened = await OpenLedgerAsync(await OpenAsync(devices));

        Assert.Equal(ledger.Works(), reopened.Works());
        Assert.Equal(new WorkId("TMP-000002"), Assert.IsType<WorkEnteredTemporarily>(await reopened.ReportEnteredAsync(loader, ReadWorkId.Unreadable, Token)).Work);
    }

    [Fact]
    public async Task 受け入れできるの知らせと装置の上のワークは開き直しても残る()
    {
        var devices = await DevicesAsync();
        var settings = await OpenAsync(devices);
        var loader = new LoaderSerialNumber("LD0001");
        await settings.AddDeviceSettingAsync(new DeviceWorkSetting(Dr1, WorkForm.Bare, WorkForm.Framed, 1), Token);
        await settings.AddLoaderAsync(new LoaderRegistration(loader, new PanelId("L1")), new LoaderWorkSetting(WorkForm.Bare, WorkForm.Framed, 3), new HashSet<PanelId> { new("L1") }, Token);
        var ledger = await OpenLedgerAsync(settings);
        await ledger.ReportDeviceAcceptingAsync(Dr1, Token);
        await ledger.ReportLoaderAcceptingAsync(loader, Token);

        // 装置の上のワーク（届け終えるところは、まだ作っていないので、保存先へ直に書く）
        var repository = new DbWorkLedgerRepository(() => new WorksDbContext(new DbContextOptionsBuilder<WorksDbContext>().UseSqlite(_connection).Options));
        var recipe = new Recipe(new RecipeId("R1"), [new RecipeStep([new RecipeStepDevice(Dr1, new DeviceDataName("cut"))])]);
        var onDevice = new WorkRecord(
            new WorkId("W-1"),
            WorkForm.Bare,
            new OnDevice(Dr1, DeviceWorkPhase.Finished),
            loader,
            DateTimeOffset.UnixEpoch,
            DateTimeOffset.UnixEpoch.AddMinutes(1),
            new WorkDesignated(recipe, new WorkSizeId("12インチ"), WorkPriority.None, 1));
        await repository.SaveWorkAsync(onDevice, Token);

        var reopened = await OpenLedgerAsync(await OpenAsync(devices));

        Assert.Equal(ledger.Acceptances(), reopened.Acceptances());
        Assert.Equal([onDevice], reopened.Works());
    }

    private Task<IWorkLedger> OpenLedgerAsync(IWorkSettings settings) =>
        WorksDatabase.OpenLedgerAsync(builder => builder.UseSqlite(_connection), settings, new IgnoringPublisher(), TimeProvider.System, Token);

    [Fact]
    public async Task ワークの設定のある装置が装置の登録になければ起動を止める()
    {
        var settings = await OpenAsync(await DevicesAsync());
        await settings.AddDeviceSettingAsync(new DeviceWorkSetting(Dr1, WorkForm.Bare, WorkForm.Framed, 2), Token);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => OpenAsync(InMemoryEquipment.Create()));
        Assert.Contains("DR0001", error.Message, StringComparison.Ordinal);
    }
}
