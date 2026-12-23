using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment;
using FlowHub.Equipment.Contracts;
using FlowHub.Map.Contracts;
using FlowHub.Works.Contracts;
using FlowHub.Works.Domain;
using FlowHub.Works.Infrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;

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
            new FakeTimeProvider(),
            Token);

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
        await settings.AddLoaderAsync(new LoaderRegistration(loader, new PanelId("L1"), new LoaderKind("LD")), new LoaderWorkSetting(WorkForm.Bare, WorkForm.Framed, 3), new HashSet<PanelId> { new("L1") }, Token);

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
        await settings.AddLoaderAsync(new LoaderRegistration(loader, new PanelId("L1"), new LoaderKind("LD")), new LoaderWorkSetting(WorkForm.Bare, WorkForm.Framed, 3), new HashSet<PanelId> { new("L1") }, Token);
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
    public async Task 入庫のもとが装置のワークは開き直しても入庫のもとが装置のまま残る()
    {
        var devices = await DevicesAsync();
        var settings = await OpenAsync(devices);
        await settings.AddDeviceSettingAsync(new DeviceWorkSetting(Dr1, WorkForm.Bare, WorkForm.Framed, 1), Token);
        var ledger = await OpenLedgerAsync(settings);
        Assert.Equal(FoundOnDeviceResult.Recorded, await ledger.ReportFoundOnDeviceAsync(Dr1, new WorkId("W-1"), Token));

        var reopened = await OpenLedgerAsync(await OpenAsync(devices));

        Assert.Equal(WorkEntrySource.Device(Dr1), Assert.Single(reopened.Works()).EntrySource);
        Assert.Equal(ledger.Works(), reopened.Works());
    }

    [Fact]
    public async Task ワークの変わらない内部の番号はIDを直しても変わらず開き直しても残り外したワークの番号も使い直さない()
    {
        var devices = await DevicesAsync();
        var settings = await OpenAsync(devices);
        var loader = new LoaderSerialNumber("LD0001");
        await settings.AddLoaderAsync(new LoaderRegistration(loader, new PanelId("L1"), new LoaderKind("LD")), new LoaderWorkSetting(WorkForm.Bare, WorkForm.Framed, 3), new HashSet<PanelId> { new("L1") }, Token);
        var ledger = await OpenLedgerAsync(settings);
        await ledger.ReportEnteredAsync(loader, ReadWorkId.Of(new WorkId("W-1")), Token);
        await ledger.ReportEnteredAsync(loader, ReadWorkId.Unreadable, Token);
        await ledger.ReportEnteredAsync(loader, ReadWorkId.Of(new WorkId("W-3")), Token);
        await ledger.ReplaceTemporaryIdAsync(new WorkId("TMP-000001"), new WorkId("W-2"), Token);
        await ledger.RemoveAsync(new WorkId("W-3"), Token); // 最後に付けた番号のワークを外した

        var reopened = await OpenLedgerAsync(await OpenAsync(devices));
        await reopened.ReportEnteredAsync(loader, ReadWorkId.Of(new WorkId("W-4")), Token);

        Assert.Equal(
            [("W-1", 1L), ("W-2", 2L), ("W-4", 4L)],
            reopened.Works().Select(w => (w.Id.Value, w.Number.Value)));
    }

    [Fact]
    public async Task 直す前のIDは開き直しても残り直す前のIDで届いた知らせを受けられる()
    {
        var devices = await DevicesAsync();
        var settings = await OpenAsync(devices);
        var loader = new LoaderSerialNumber("LD0001");
        await settings.AddLoaderAsync(new LoaderRegistration(loader, new PanelId("L1"), new LoaderKind("LD")), new LoaderWorkSetting(WorkForm.Bare, WorkForm.Framed, 3), new HashSet<PanelId> { new("L1") }, Token);
        var ledger = await OpenLedgerAsync(settings);
        await ledger.ReportEnteredAsync(loader, ReadWorkId.Unreadable, Token);
        await ledger.ReplaceTemporaryIdAsync(new WorkId("TMP-000001"), new WorkId("W-2"), Token);

        var reopened = await OpenLedgerAsync(await OpenAsync(devices));

        Assert.Equal(ledger.Works(), reopened.Works());
        Assert.Equal([new WorkId("TMP-000001")], Assert.Single(reopened.Works()).PreviousIds.Ids);
        Assert.Equal(TakenOutResult.Removed, await reopened.ReportTakenOutAsync(loader, new WorkId("TMP-000001"), Token));
        Assert.Empty((await OpenLedgerAsync(await OpenAsync(devices))).Works()); // 外したワークの直す前の ID も残らない
    }

    [Fact]
    public async Task 受け入れできるの知らせと装置の上のワークは開き直しても残る()
    {
        var devices = await DevicesAsync();
        var settings = await OpenAsync(devices);
        var loader = new LoaderSerialNumber("LD0001");
        await settings.AddDeviceSettingAsync(new DeviceWorkSetting(Dr1, WorkForm.Bare, WorkForm.Framed, 1), Token);
        await settings.AddLoaderAsync(new LoaderRegistration(loader, new PanelId("L1"), new LoaderKind("LD")), new LoaderWorkSetting(WorkForm.Bare, WorkForm.Framed, 3), new HashSet<PanelId> { new("L1") }, Token);
        var ledger = await OpenLedgerAsync(settings);
        await ledger.ReportDeviceAcceptingAsync(Dr1, Token);
        await ledger.ReportLoaderAcceptingAsync(loader, Token);

        // 装置の上のワーク（届け終えるところは、まだ作っていないので、保存先へ直に書く）
        var repository = new DbWorkLedgerRepository(() => new WorksDbContext(new DbContextOptionsBuilder<WorksDbContext>().UseSqlite(_connection).Options));
        var recipe = new Recipe(new RecipeId("R1"), [new RecipeStep([new RecipeStepDevice(Dr1, new DeviceDataName("cut"))])]);
        var onDevice = new WorkRecord(
            new WorkNumber(1),
            new WorkId("W-1"),
            WorkForm.Bare,
            new OnDevice(Dr1, DeviceWorkPhase.Finished),
            WorkEntrySource.Loader(loader),
            DateTimeOffset.UnixEpoch,
            DateTimeOffset.UnixEpoch.AddMinutes(1),
            new WorkDesignated(recipe, new WorkSizeId("12インチ"), WorkPriority.None, 1));
        await repository.SaveAsync([new LedgerWrite.SaveWork(onDevice)], Token);

        var reopened = await OpenLedgerAsync(await OpenAsync(devices));

        Assert.Equal(ledger.Acceptances(), reopened.Acceptances());
        Assert.Equal([onDevice], reopened.Works());
    }

    [Fact]
    public async Task 受け入れできるの知らせを捨てると捨てた数を返し開き直しても残らずワークの記録は残る()
    {
        var devices = await DevicesAsync();
        var settings = await OpenAsync(devices);
        var loader = new LoaderSerialNumber("LD0001");
        await settings.AddDeviceSettingAsync(new DeviceWorkSetting(Dr1, WorkForm.Bare, WorkForm.Framed, 1), Token);
        await settings.AddLoaderAsync(new LoaderRegistration(loader, new PanelId("L1"), new LoaderKind("LD")), new LoaderWorkSetting(WorkForm.Bare, WorkForm.Framed, 3), new HashSet<PanelId> { new("L1") }, Token);
        var ledger = await OpenLedgerAsync(settings);
        await ledger.ReportEnteredAsync(loader, ReadWorkId.Of(new WorkId("W-1")), Token);
        await ledger.ReportDeviceAcceptingAsync(Dr1, Token);
        await ledger.ReportLoaderAcceptingAsync(loader, Token);

        Assert.Equal(2, await ledger.ForgetAcceptancesAsync(Token));

        Assert.Empty(ledger.Acceptances());
        var reopened = await OpenLedgerAsync(await OpenAsync(devices));
        Assert.Empty(reopened.Acceptances());
        Assert.Equal(ledger.Works(), reopened.Works());
        Assert.Equal(0, await reopened.ForgetAcceptancesAsync(Token)); // 何もなければ 0
    }

    /// <summary>テーブルを作った、ワークの記録の保存先（DB）。</summary>
    private async Task<DbWorkLedgerRepository> LedgerRepositoryAsync()
    {
        WorksDbContext Create() => new(new DbContextOptionsBuilder<WorksDbContext>().UseSqlite(_connection).Options);
        await using (var context = Create())
        {
            await context.Database.EnsureCreatedAsync(Token);
        }

        return new DbWorkLedgerRepository(Create);
    }

    private static WorkRecord LoaderWork(string id, int completedSteps = 0) => new(
        TestWorkNumbers.Of(new WorkId(id)),
        new WorkId(id),
        WorkForm.Bare,
        new OnLoader(new LoaderSerialNumber("LD0001")),
        WorkEntrySource.Loader(new LoaderSerialNumber("LD0001")),
        DateTimeOffset.UnixEpoch,
        DateTimeOffset.UnixEpoch,
        new WorkDesignated(
            new Recipe(new RecipeId("R1"), [new RecipeStep([new RecipeStepDevice(Dr1, new DeviceDataName("cut"))]), new RecipeStep([new RecipeStepDevice(Dr1, new DeviceDataName("cut-2"))])]),
            new WorkSizeId("12インチ"),
            WorkPriority.None,
            completedSteps));

    [Fact]
    public async Task 一つの判断で書くものは一回で残し途中で失敗したらどれも残さない()
    {
        var repository = await LedgerRepositoryAsync();
        var acceptance = new AcceptanceSignal(WorkAcceptor.Device(Dr1), DateTimeOffset.UnixEpoch);
        await repository.SaveAsync([new LedgerWrite.SaveWork(LoaderWork("W-1")), new LedgerWrite.SaveWork(LoaderWork("W-2")), new LedgerWrite.SaveAcceptance(acceptance)], Token);

        // W-1 を、もうある W-2 へ付け替えようとして失敗する（その前の書き込みも残さない）
        await Assert.ThrowsAsync<DbUpdateException>(() => repository.SaveAsync(
            [new LedgerWrite.SaveWork(LoaderWork("W-5")), new LedgerWrite.SaveTemporaryNumber(5), new LedgerWrite.DeleteAcceptance(acceptance.Acceptor), new LedgerWrite.RenameWork(new WorkId("W-1"), LoaderWork("W-2"))],
            Token));

        var loaded = await repository.LoadAsync(Token);
        Assert.Equal([LoaderWork("W-1"), LoaderWork("W-2")], loaded.Sorted().Works);
        Assert.Equal(0, loaded.LastTemporaryNumber);
        Assert.Equal([acceptance], loaded.Acceptances);
    }

    [Fact]
    public async Task 一回で同じワークを二度書いたら後のほうが残り消したものは残らない()
    {
        var repository = await LedgerRepositoryAsync();
        await repository.SaveAsync([new LedgerWrite.SaveWork(LoaderWork("W-1")), new LedgerWrite.SaveWork(LoaderWork("W-2"))], Token);

        await repository.SaveAsync(
            [new LedgerWrite.SaveWork(LoaderWork("W-1", 1)), new LedgerWrite.SaveWork(LoaderWork("W-1", 2)), new LedgerWrite.DeleteWork(new WorkId("W-2")), new LedgerWrite.RenameWork(new WorkId("W-1"), LoaderWork("W-3", 2))],
            Token);

        Assert.Equal([LoaderWork("W-3", 2)], (await repository.LoadAsync(Token)).Works);
    }

    private Task<IWorkLedger> OpenLedgerAsync(IWorkSettings settings) =>
        WorksDatabase.OpenLedgerAsync(builder => builder.UseSqlite(_connection), settings, new IgnoringPublisher(), new FakeTimeProvider(), Token);

    [Fact]
    public async Task ワークの設定のある装置が装置の登録になければ起動を止める()
    {
        var settings = await OpenAsync(await DevicesAsync());
        await settings.AddDeviceSettingAsync(new DeviceWorkSetting(Dr1, WorkForm.Bare, WorkForm.Framed, 2), Token);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => OpenAsync(InMemoryEquipment.Create()));
        Assert.Contains("DR0001", error.Message, StringComparison.Ordinal);
    }
}
