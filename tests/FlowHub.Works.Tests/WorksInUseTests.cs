using FlowHub.Equipment;
using FlowHub.Equipment.Contracts;
using FlowHub.Map.Contracts;
using FlowHub.Works.Application;
using FlowHub.Works.Contracts;
using Microsoft.Extensions.Time.Testing;

namespace FlowHub.Works.Tests;

/// <summary>
/// ワークを使っているローダーと装置の設定のテスト（docs/domain/system.md「ワークを使っているローダーと装置の設定」）。
/// そのローダー・装置を使うワーク（いる、戻る予定、行く予定）があるあいだは、消す・形を変える・ワークの設定を外すことを断る。
/// </summary>
public class WorksInUseTests
{
    private static readonly LoaderSerialNumber Ld1 = WorkSite.Ld1;
    private static readonly DeviceSerialNumber Fr1 = WorkSite.Fr1; // そのまま → フレーム
    private static readonly DeviceSerialNumber Dc1 = WorkSite.Dc1; // フレーム → フレーム
    private static readonly PanelId LoaderPanel = new("L1");
    private static readonly DateTimeOffset Start = new(2026, 12, 11, 9, 0, 0, TimeSpan.Zero);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>いつもの現場に、そのワークを置いたワークの記録を開き、ワークの設定に「使っているか」を答える口をつなぐ。</summary>
    private static async Task<(WorkSite Site, WorkLedger Ledger)> SetupAsync(params WorkRecord[] works)
    {
        var site = await WorkSite.StandardAsync(Token);
        var (ledger, _) = await site.OpenLedgerAsync(works, new RecordingPublisher(), new FakeTimeProvider(Start), Token);
        ledger.AttachToSettings();
        return (site, ledger);
    }

    private static Task<WorkSettingChangeResult> UpdateLoaderAsync(WorkSite site, LoaderWorkSetting setting, PanelId? panel = null) =>
        site.Settings.UpdateLoaderAsync(new LoaderRegistration(Ld1, panel ?? LoaderPanel, new LoaderKind("LD")), setting, site.Panels, Token);

    [Fact]
    public async Task ワークがいるローダーは消せず形も変えられないが置ける数は変えられワークがいなくなれば消せる()
    {
        var (site, ledger) = await SetupAsync(new WorkRecord(TestWorkNumbers.Of(new WorkId("W-1")), new WorkId("W-1"), WorkForm.Bare, new OnLoader(Ld1), WorkEntrySource.Loader(Ld1), Start, Start, new AwaitingDesignation()));

        Assert.Equal(WorkSettingChangeResult.UsedByWorks, await site.Settings.RemoveLoaderAsync(Ld1, Token));
        Assert.Equal(WorkSettingChangeResult.UsedByWorks, await UpdateLoaderAsync(site, new LoaderWorkSetting(WorkForm.Framed, WorkForm.Framed, 2)));
        Assert.Equal(WorkSettingChangeResult.UsedByWorks, await UpdateLoaderAsync(site, new LoaderWorkSetting(WorkForm.Bare, WorkForm.Bare, 2)));
        Assert.Equal(new LoaderWorkSetting(WorkForm.Bare, WorkForm.Framed, 2), Assert.IsType<LoaderConfigured>(Assert.Single(site.Settings.Loaders()).Setting).Setting);
        Assert.Contains(site.Devices.ListLoaders(), l => l.SerialNumber == Ld1); // 登録も残る

        Assert.Equal(WorkSettingChangeResult.Saved, await UpdateLoaderAsync(site, new LoaderWorkSetting(WorkForm.Bare, WorkForm.Framed, 3)));

        await ledger.RemoveAsync(new WorkId("W-1"), Token);
        Assert.Equal(WorkSettingChangeResult.Saved, await site.Settings.RemoveLoaderAsync(Ld1, Token));
    }

    [Fact]
    public async Task ワークが戻る予定のローダーは消せない()
    {
        // 入庫したローダー LD0001 へ出庫する（いまは DC0001 の上で、最後の工程が終わった）
        var (site, _) = await SetupAsync(new WorkRecord(TestWorkNumbers.Of(new WorkId("W-1")), new WorkId("W-1"), WorkForm.Framed, new OnDevice(Dc1, DeviceWorkPhase.Finished), WorkEntrySource.Loader(Ld1), Start, Start, WorkSite.Stage(2)));

        Assert.Equal(WorkSettingChangeResult.UsedByWorks, await site.Settings.RemoveLoaderAsync(Ld1, Token));
        Assert.Equal(WorkSettingChangeResult.UsedByWorks, await UpdateLoaderAsync(site, new LoaderWorkSetting(WorkForm.Bare, WorkForm.Bare, 2)));
    }

    [Fact]
    public async Task ワークが入庫したローダーを消すのを断るので指定は止まらない()
    {
        var (site, ledger) = await SetupAsync();
        await site.Settings.AddSizeAsync(new WorkSizeId("12インチ"), Token);
        await site.Settings.AddRecipeAsync(WorkSite.R1, Token);
        var entered = Assert.IsType<WorkEntered>(await ledger.ReportEnteredAsync(Ld1, ReadWorkId.Of(new WorkId("W-1")), Token));

        Assert.Equal(WorkSettingChangeResult.UsedByWorks, await site.Settings.RemoveLoaderAsync(Ld1, Token));

        Assert.Equal(DesignationResult.Designated, await ledger.DesignateAsync(entered.Work, WorkSite.R1.Id, new WorkSizeId("12インチ"), WorkPriority.None, Token));
    }

    [Fact]
    public async Task ワークがいる装置と行く予定の装置はワークの設定を外せず形も変えられないが持てる数は変えられる()
    {
        // W-1 は FR0001 で加工中（次は DC0001 へ行く予定）
        var (site, ledger) = await SetupAsync(new WorkRecord(TestWorkNumbers.Of(new WorkId("W-1")), new WorkId("W-1"), WorkForm.Bare, new OnDevice(Fr1, DeviceWorkPhase.Processing), WorkEntrySource.Loader(Ld1), Start, Start, WorkSite.Stage(0)));

        Assert.Equal(WorkSettingChangeResult.UsedByWorks, await site.Settings.RemoveDeviceSettingAsync(Fr1, Token));
        Assert.Equal(WorkSettingChangeResult.UsedByWorks, await site.Settings.RemoveDeviceSettingAsync(Dc1, Token));
        Assert.Equal(WorkSettingChangeResult.UsedByWorks, await site.Settings.UpdateDeviceSettingAsync(new DeviceWorkSetting(Fr1, WorkForm.Framed, WorkForm.Framed, 1), Token));
        Assert.Equal(WorkSettingChangeResult.UsedByWorks, await site.Settings.UpdateDeviceSettingAsync(new DeviceWorkSetting(Dc1, WorkForm.Bare, WorkForm.Framed, 1), Token));
        Assert.Equal(WorkSettingChangeResult.Saved, await site.Settings.UpdateDeviceSettingAsync(new DeviceWorkSetting(Dc1, WorkForm.Framed, WorkForm.Framed, 2), Token));
        Assert.Equal([Dc1, Fr1], site.Settings.DeviceSettings().Select(d => d.Device));

        await ledger.RemoveAsync(new WorkId("W-1"), Token);
        Assert.Equal(WorkSettingChangeResult.Saved, await site.Settings.RemoveDeviceSettingAsync(Fr1, Token));
    }

    // ---- 上位と連携しているときの数え方：「今そこにワークがある」と「そこへ運んでいる途中」だけ ----

    /// <summary>いつもの現場に、そのワークを置いたワークの記録を、「今ある・運んでいる途中だけ」の数え方で開く。</summary>
    /// <param name="onTheWayTo">運んでいる途中の搬送の、搬送先（組み立てが、上位との連携から読んで渡す）。</param>
    private static async Task<(WorkSite Site, WorkLedger Ledger)> SetupCountingPresenceAsync(Func<IReadOnlyCollection<WorkAcceptor>> onTheWayTo, params WorkRecord[] works)
    {
        var site = await WorkSite.StandardAsync(Token);
        var ledger = new WorkLedger(new RememberingRepository(new(works, 0)), site.Settings, new RecordingPublisher(), new FakeTimeProvider(Start))
        {
            Counting = WorkUsageCounting.PresentAndOnTheWay(onTheWayTo),
        };
        await ledger.LoadAsync(Token);
        ledger.AttachToSettings();
        return (site, ledger);
    }

    [Fact]
    public async Task 上位と連携しているときは戻る予定のローダーと行く予定の装置を数えず今ワークがあるところだけを数える()
    {
        // W-1 は LD0001 から入庫して、いまは FR0001 の上（レシピが残っていて、次は DC0001。インテグレーテッドなら、LD0001 も DC0001 も使っている）
        var (site, ledger) = await SetupCountingPresenceAsync(
            () => [],
            new WorkRecord(TestWorkNumbers.Of(new WorkId("W-1")), new WorkId("W-1"), WorkForm.Bare, new OnDevice(Fr1, DeviceWorkPhase.Processing), WorkEntrySource.Loader(Ld1), Start, Start, WorkSite.Stage(0)));

        Assert.Equal(WorkSettingChangeResult.UsedByWorks, await site.Settings.UpdateDeviceSettingAsync(new DeviceWorkSetting(Fr1, WorkForm.Framed, WorkForm.Framed, 1), Token)); // 今ある
        Assert.Equal(WorkSettingChangeResult.Saved, await UpdateLoaderAsync(site, new LoaderWorkSetting(WorkForm.Bare, WorkForm.Bare, 2))); // 戻る予定は数えない
        Assert.Equal(WorkSettingChangeResult.Saved, await site.Settings.RemoveLoaderAsync(Ld1, Token));
        Assert.Equal(WorkSettingChangeResult.Saved, await site.Settings.UpdateDeviceSettingAsync(new DeviceWorkSetting(Dc1, WorkForm.Bare, WorkForm.Framed, 1), Token)); // 行く予定は数えない

        await ledger.RemoveAsync(new WorkId("W-1"), Token);
        Assert.Equal(WorkSettingChangeResult.Saved, await site.Settings.UpdateDeviceSettingAsync(new DeviceWorkSetting(Fr1, WorkForm.Framed, WorkForm.Framed, 1), Token));
    }

    [Fact]
    public async Task 上位と連携しているときはそこへ運んでいる途中の搬送先も使っていると数える()
    {
        // W-1 は AGV の中で、DC0001 へ運んでいる途中（LD0001 から入庫した）
        List<WorkAcceptor> onTheWayTo = [WorkAcceptor.Device(Dc1)];
        var (site, _) = await SetupCountingPresenceAsync(
            () => onTheWayTo,
            new WorkRecord(TestWorkNumbers.Of(new WorkId("W-1")), new WorkId("W-1"), WorkForm.Framed, new InAgv(new FlowHub.Dispatching.Contracts.TransportId(1)), WorkEntrySource.Loader(Ld1), Start, Start, new AwaitingDesignation()));

        Assert.Equal(WorkSettingChangeResult.UsedByWorks, await site.Settings.RemoveDeviceSettingAsync(Dc1, Token));
        Assert.Equal(WorkSettingChangeResult.UsedByWorks, await site.Settings.UpdateDeviceSettingAsync(new DeviceWorkSetting(Dc1, WorkForm.Bare, WorkForm.Framed, 1), Token));
        Assert.Equal(WorkSettingChangeResult.Saved, await site.Settings.RemoveLoaderAsync(Ld1, Token)); // 入庫したローダーは、数えない

        onTheWayTo.Clear(); // 搬送が終わった
        Assert.Equal(WorkSettingChangeResult.Saved, await site.Settings.RemoveDeviceSettingAsync(Dc1, Token));
    }

    /// <summary>
    /// いつもの現場（装置 FR0001・DC0001、ローダー LD0001、レシピ R1、サイズ 12インチ）を、ローダーの設定とサイズを消すときに待たせられる保存先で組み、
    /// ワークの記録をつなぐ。
    /// </summary>
    private static async Task<(WorkSettingsService Settings, WorkLedger Ledger, HoldingSettingsRepository Repository)> SetupHoldingAsync()
    {
        var registry = InMemoryEquipment.Create();
        var panels = new HashSet<PanelId> { new("P1"), new("P2"), LoaderPanel };
        await registry.AddAsync(new DeviceRegistration(Fr1, new PanelId("P1"), new DeviceKind("FR")), panels, Token);
        await registry.AddAsync(new DeviceRegistration(Dc1, new PanelId("P2"), new DeviceKind("DC")), panels, Token);
        var repository = new HoldingSettingsRepository();
        var settings = new WorkSettingsService(repository, registry, new IgnoringPublisher(), new FakeTimeProvider(Start));
        await settings.AddDeviceSettingAsync(new DeviceWorkSetting(Fr1, WorkForm.Bare, WorkForm.Framed, 1), Token);
        await settings.AddDeviceSettingAsync(new DeviceWorkSetting(Dc1, WorkForm.Framed, WorkForm.Framed, 1), Token);
        await settings.AddLoaderAsync(new LoaderRegistration(Ld1, LoaderPanel, new LoaderKind("LD")), new LoaderWorkSetting(WorkForm.Bare, WorkForm.Framed, 2), panels, Token);
        await settings.AddSizeAsync(new WorkSizeId("12インチ"), Token);
        await settings.AddRecipeAsync(WorkSite.R1, Token);
        var ledger = new WorkLedger(new RememberingRepository(new([], 0)), settings, new RecordingPublisher(), new FakeTimeProvider(Start));
        await ledger.LoadAsync(Token);
        ledger.AttachToSettings();
        return (settings, ledger, repository);
    }

    [Fact]
    public async Task ローダーを使っていないと確かめてから消すまでに届いた入庫はローダーを消し終えてから扱う()
    {
        var (settings, ledger, repository) = await SetupHoldingAsync();
        repository.HoldDeletes = true;

        var removing = settings.RemoveLoaderAsync(Ld1, Token);
        await repository.DeleteStarted.Task.WaitAsync(Token); // 使っていないと確かめて、設定を消しているところ
        var entering = ledger.ReportEnteredAsync(Ld1, ReadWorkId.Of(new WorkId("W-1")), Token);
        await Task.Delay(50, Token); // 入庫が、消し終えるのを待たずに進むなら、ここで済む
        repository.ReleaseDeletes();

        Assert.Equal(WorkSettingChangeResult.Saved, await removing);
        Assert.IsType<EntryLoaderUnknown>(await entering);
        Assert.Empty(ledger.Works());
    }

    [Fact]
    public async Task サイズを使っていないと確かめてから消すまでに届いた指定はサイズを消し終えてから扱う()
    {
        var (settings, ledger, repository) = await SetupHoldingAsync();
        var entered = Assert.IsType<WorkEntered>(await ledger.ReportEnteredAsync(Ld1, ReadWorkId.Of(new WorkId("W-1")), Token));
        repository.HoldDeletes = true;

        var deleting = settings.DeleteSizeAsync(new WorkSizeId("12インチ"), Token);
        await repository.DeleteStarted.Task.WaitAsync(Token);
        var designating = ledger.DesignateAsync(entered.Work, WorkSite.R1.Id, new WorkSizeId("12インチ"), WorkPriority.None, Token);
        await Task.Delay(50, Token);
        repository.ReleaseDeletes();

        Assert.Equal(WorkSettingChangeResult.Saved, await deleting);
        Assert.Equal(DesignationResult.SizeNotFound, await designating);
    }

    [Fact]
    public async Task 終えた工程の装置にはワークがいなければ使っていない()
    {
        // W-1 は DC0001 で最後の工程を終えた（FR0001 の工程は終わり、もう行かない）
        var (site, _) = await SetupAsync(new WorkRecord(TestWorkNumbers.Of(new WorkId("W-1")), new WorkId("W-1"), WorkForm.Framed, new OnDevice(Dc1, DeviceWorkPhase.Finished), WorkEntrySource.Loader(Ld1), Start, Start, WorkSite.Stage(2)));

        Assert.Equal(WorkSettingChangeResult.UsedByWorks, await site.Settings.RemoveDeviceSettingAsync(Dc1, Token));
        Assert.Equal(WorkSettingChangeResult.Saved, await site.Settings.RemoveDeviceSettingAsync(Fr1, Token));
    }
}
