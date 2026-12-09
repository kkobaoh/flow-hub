using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Equipment;
using FlowHub.Equipment.Contracts;
using FlowHub.Map.Contracts;
using FlowHub.Works.Contracts;


namespace FlowHub.Works.Tests;

/// <summary>ワークの入庫（ローダーの「入庫した」が先、レシピ・サイズ・優先度の指定があと）とワークの記録のテスト。</summary>
public class WorkLedgerTests
{
    private static readonly LoaderSerialNumber Ld1 = new("LD0001");
    private static readonly DeviceSerialNumber Fr1 = new("FR0001"); // そのまま → フレーム
    private static readonly DeviceSerialNumber Dc1 = new("DC0001"); // フレーム → フレーム
    private static readonly DateTimeOffset Start = new(2026, 12, 8, 9, 0, 0, TimeSpan.Zero);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private sealed class RecordingPublisher : IEventPublisher
    {
        public List<IIntegrationEvent> Published { get; } = [];

        public Task PublishAsync<TEvent>(TEvent integrationEvent, CancellationToken cancellationToken)
            where TEvent : IIntegrationEvent
        {
            Published.Add(integrationEvent);
            return Task.CompletedTask;
        }
    }

    private sealed record Fixture(IWorkLedger Ledger, IWorkSettings Settings, RecordingPublisher Events, ManualTimeProvider Time);

    /// <summary>
    /// ローダー LD0001（そのままで入庫、フレームで出庫、置ける数 2）、装置 FR0001（そのまま → フレーム）と DC0001（フレーム → フレーム）、
    /// レシピ R1（FR0001 → DC0001）と R2（DC0001 だけ）、サイズ 12インチ。
    /// </summary>
    private static async Task<Fixture> SetupAsync()
    {
        var time = new ManualTimeProvider(Start);
        var devices = InMemoryEquipment.Create();
        var panels = new HashSet<PanelId> { new("P1"), new("P2"), new("L1") };
        await devices.AddAsync(new DeviceRegistration(Fr1, new PanelId("P1"), new DeviceKind("FR")), panels, Token);
        await devices.AddAsync(new DeviceRegistration(Dc1, new PanelId("P2"), new DeviceKind("DC")), panels, Token);
        var settings = InMemoryWorks.Create(devices);
        await settings.AddDeviceSettingAsync(new DeviceWorkSetting(Fr1, WorkForm.Bare, WorkForm.Framed, 1), Token);
        await settings.AddDeviceSettingAsync(new DeviceWorkSetting(Dc1, WorkForm.Framed, WorkForm.Framed, 1), Token);
        await settings.AddLoaderAsync(new LoaderRegistration(Ld1, new PanelId("L1")), new LoaderWorkSetting(WorkForm.Bare, WorkForm.Framed, 2), panels, Token);
        await settings.AddRecipeAsync(new Recipe(new RecipeId("R1"), [Step(Fr1), Step(Dc1)]), Token);
        await settings.AddRecipeAsync(new Recipe(new RecipeId("R2"), [Step(Dc1)]), Token);
        await settings.AddSizeAsync(new WorkSizeId("12インチ"), Token);
        var events = new RecordingPublisher();
        return new Fixture(InMemoryWorks.CreateLedger(settings, events, time), settings, events, time);
    }

    private static RecipeStep Step(DeviceSerialNumber device) => new([new RecipeStepDevice(device, new DeviceDataName("d"))]);

    [Fact]
    public async Task 入庫したワークはローダーの入庫する形で指定を待っているとして記録する()
    {
        var f = await SetupAsync();

        var entered = await f.Ledger.ReportEnteredAsync(Ld1, ReadWorkId.Of(new WorkId("W-1")), Token);

        Assert.Equal(new WorkId("W-1"), Assert.IsType<WorkEntered>(entered).Work);
        var work = Assert.Single(f.Ledger.Works());
        Assert.Equal((new WorkId("W-1"), WorkForm.Bare, Ld1, Start, Start), (work.Id, work.Form, work.EntryLoader, work.EnteredAt, work.WaitingSince));
        Assert.Equal(Ld1, Assert.IsType<OnLoader>(work.Location).Loader);
        Assert.IsType<AwaitingDesignation>(work.Stage);
    }

    [Fact]
    public async Task 上位システムが指定する現場では画面から指定しない()
    {
        var f = await SetupAsync();
        await f.Ledger.ReportEnteredAsync(Ld1, ReadWorkId.Of(new WorkId("W-1")), Token);
        Assert.Equal(DesignationSource.Screen, f.Settings.DesignationSource());

        await f.Settings.SetDesignationSourceAsync(DesignationSource.Upstream, Token);
        var refused = await f.Ledger.DesignateAsync(new WorkId("W-1"), new RecipeId("R2"), new WorkSizeId("12インチ"), WorkPriority.None, Token);

        Assert.Equal(DesignationResult.DesignatedByUpstream, refused);
        Assert.IsType<AwaitingDesignation>(Assert.Single(f.Ledger.Works()).Stage);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => f.Settings.SetDesignationSourceAsync((DesignationSource)9, Token));
    }

    [Fact]
    public async Task 読めないときと同じIDがあるときは仮のIDを通し番号で付けて知らせる()
    {
        var f = await SetupAsync();
        await f.Ledger.ReportEnteredAsync(Ld1, ReadWorkId.Of(new WorkId("W-1")), Token);

        var unreadable = await f.Ledger.ReportEnteredAsync(Ld1, ReadWorkId.Unreadable, Token);
        var duplicated = await f.Ledger.ReportEnteredAsync(Ld1, ReadWorkId.Of(new WorkId("W-1")), Token);

        Assert.Equal(new WorkId("TMP-000001"), Assert.IsType<WorkEnteredTemporarily>(unreadable).Work);
        Assert.Equal(new WorkId("TMP-000002"), Assert.IsType<WorkEnteredTemporarily>(duplicated).Work);
        var notices = f.Events.Published.OfType<WorkGivenTemporaryId>().ToArray();
        Assert.IsType<IdUnreadable>(notices[0].Reason);
        Assert.Equal(new WorkId("W-1"), Assert.IsType<IdDuplicated>(notices[1].Reason).Read);
    }

    [Fact]
    public async Task 置ける数を超えて入庫しても受け付けて食い違いを知らせる()
    {
        var f = await SetupAsync();
        await f.Ledger.ReportEnteredAsync(Ld1, ReadWorkId.Of(new WorkId("W-1")), Token);
        await f.Ledger.ReportEnteredAsync(Ld1, ReadWorkId.Of(new WorkId("W-2")), Token);

        await f.Ledger.ReportEnteredAsync(Ld1, ReadWorkId.Of(new WorkId("W-3")), Token);

        Assert.Equal(3, f.Ledger.Works().Count);
        var over = Assert.Single(f.Events.Published.OfType<LoaderOverfilled>());
        Assert.Equal((Ld1, 3, 2), (over.Loader, over.Count, over.Capacity));
    }

    [Fact]
    public async Task 設定のないローダーや登録にないローダーからの入庫は断る()
    {
        var f = await SetupAsync();

        Assert.IsType<EntryLoaderUnknown>(await f.Ledger.ReportEnteredAsync(new LoaderSerialNumber("LD0009"), ReadWorkId.Of(new WorkId("W-1")), Token));
        Assert.Empty(f.Ledger.Works());
    }

    [Fact]
    public async Task 指定するとレシピを写してサイズと優先度を持ち待ち始めた時刻を指定の時刻にする()
    {
        var f = await SetupAsync();
        await f.Ledger.ReportEnteredAsync(Ld1, ReadWorkId.Of(new WorkId("W-1")), Token);
        f.Time.Advance(TimeSpan.FromMinutes(3));

        Assert.Equal(DesignationResult.Designated, await f.Ledger.DesignateAsync(new WorkId("W-1"), new RecipeId("R1"), new WorkSizeId("12インチ"), WorkPriority.Rank(2), Token));
        await f.Settings.UpdateRecipeAsync(new Recipe(new RecipeId("R1"), [Step(Fr1)]), Token); // 直しても、写したレシピは変わらない

        var work = Assert.Single(f.Ledger.Works());
        var designated = Assert.IsType<WorkDesignated>(work.Stage);
        Assert.Equal(2, designated.Recipe.Steps.Count);
        Assert.Equal((new WorkSizeId("12インチ"), WorkPriority.Rank(2), 0), (designated.Size, designated.Priority, designated.CompletedSteps));
        Assert.Equal(Start.AddMinutes(3), work.WaitingSince);
        Assert.Equal(DesignationResult.AlreadyDesignated, await f.Ledger.DesignateAsync(new WorkId("W-1"), new RecipeId("R1"), new WorkSizeId("12インチ"), WorkPriority.None, Token));
    }

    [Fact]
    public async Task 最初の工程が受け取る形か最後の工程が出す形が合わない指定と知らないものの指定は断る()
    {
        var f = await SetupAsync();
        await f.Ledger.ReportEnteredAsync(Ld1, ReadWorkId.Of(new WorkId("W-1")), Token);
        await f.Settings.AddRecipeAsync(new Recipe(new RecipeId("R3"), [Step(Fr1), Step(Dc1)]), Token);
        await f.Settings.UpdateDeviceSettingAsync(new DeviceWorkSetting(Dc1, WorkForm.Framed, WorkForm.Bare, 1), Token);

        Assert.Equal(DesignationResult.InputFormMismatch, await f.Ledger.DesignateAsync(new WorkId("W-1"), new RecipeId("R2"), new WorkSizeId("12インチ"), WorkPriority.None, Token));
        Assert.Equal(DesignationResult.OutputFormMismatch, await f.Ledger.DesignateAsync(new WorkId("W-1"), new RecipeId("R3"), new WorkSizeId("12インチ"), WorkPriority.None, Token));
        Assert.Equal(DesignationResult.RecipeNotFound, await f.Ledger.DesignateAsync(new WorkId("W-1"), new RecipeId("X"), new WorkSizeId("12インチ"), WorkPriority.None, Token));
        Assert.Equal(DesignationResult.SizeNotFound, await f.Ledger.DesignateAsync(new WorkId("W-1"), new RecipeId("R1"), new WorkSizeId("6インチ"), WorkPriority.None, Token));
        Assert.Equal(DesignationResult.WorkNotFound, await f.Ledger.DesignateAsync(new WorkId("W-9"), new RecipeId("R1"), new WorkSizeId("12インチ"), WorkPriority.None, Token));
        Assert.IsType<AwaitingDesignation>(Assert.Single(f.Ledger.Works()).Stage);
    }

    [Fact]
    public async Task 指定が済んだワークの優先度を変えられ指定を待っているワークは変えられない()
    {
        var f = await SetupAsync();
        await f.Ledger.ReportEnteredAsync(Ld1, ReadWorkId.Of(new WorkId("W-1")), Token);

        Assert.Equal(WorkChangeResult.NotDesignated, await f.Ledger.ChangePriorityAsync(new WorkId("W-1"), WorkPriority.Rank(1), Token));
        await f.Ledger.DesignateAsync(new WorkId("W-1"), new RecipeId("R1"), new WorkSizeId("12インチ"), WorkPriority.None, Token);
        Assert.Equal(WorkChangeResult.Saved, await f.Ledger.ChangePriorityAsync(new WorkId("W-1"), WorkPriority.Rank(1), Token));
        Assert.Equal(WorkPriority.Rank(1), Assert.IsType<WorkDesignated>(Assert.Single(f.Ledger.Works()).Stage).Priority);
        Assert.Equal(WorkChangeResult.NotFound, await f.Ledger.ChangePriorityAsync(new WorkId("W-9"), WorkPriority.Rank(1), Token));
    }

    [Fact]
    public async Task 仮のIDだけを本当のIDに直せほかと同じIDには直せない()
    {
        var f = await SetupAsync();
        await f.Ledger.ReportEnteredAsync(Ld1, ReadWorkId.Of(new WorkId("W-1")), Token);
        await f.Ledger.ReportEnteredAsync(Ld1, ReadWorkId.Unreadable, Token);

        Assert.Equal(WorkChangeResult.NotTemporary, await f.Ledger.ReplaceTemporaryIdAsync(new WorkId("W-1"), new WorkId("W-5"), Token));
        Assert.Equal(WorkChangeResult.AlreadyRegistered, await f.Ledger.ReplaceTemporaryIdAsync(new WorkId("TMP-000001"), new WorkId("W-1"), Token));
        Assert.Equal(WorkChangeResult.Saved, await f.Ledger.ReplaceTemporaryIdAsync(new WorkId("TMP-000001"), new WorkId("W-2"), Token));

        Assert.Equal(["W-1", "W-2"], f.Ledger.Works().Select(w => w.Id.Value));
        Assert.All(f.Ledger.Works(), w => Assert.Equal(WorkIdOrigin.Read, w.Origin));
    }

    [Fact]
    public async Task ワークが使っているサイズは消せずワークを取り除いたら消せる()
    {
        var f = await SetupAsync();
        await f.Ledger.ReportEnteredAsync(Ld1, ReadWorkId.Of(new WorkId("W-1")), Token);
        await f.Ledger.DesignateAsync(new WorkId("W-1"), new RecipeId("R1"), new WorkSizeId("12インチ"), WorkPriority.None, Token);

        Assert.Equal(WorkSettingChangeResult.InUse, await f.Settings.DeleteSizeAsync(new WorkSizeId("12インチ"), Token));

        await f.Ledger.RemoveAsync(new WorkId("W-1"), Token);
        Assert.Equal(WorkSettingChangeResult.Saved, await f.Settings.DeleteSizeAsync(new WorkSizeId("12インチ"), Token));
    }

    [Fact]
    public async Task 取り除いたワークは記録から外す()
    {
        var f = await SetupAsync();
        await f.Ledger.ReportEnteredAsync(Ld1, ReadWorkId.Of(new WorkId("W-1")), Token);

        Assert.Equal(WorkChangeResult.Saved, await f.Ledger.RemoveAsync(new WorkId("W-1"), Token));
        Assert.Equal(WorkChangeResult.NotFound, await f.Ledger.RemoveAsync(new WorkId("W-1"), Token));
        Assert.Empty(f.Ledger.Works());
    }

    [Fact]
    public void 優先度は1以上で入れなければ順位なし()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => WorkPriority.Rank(0));
        Assert.NotEqual(WorkPriority.None, WorkPriority.Rank(1));
        Assert.Equal(WorkPriority.Rank(3), WorkPriority.Rank(3));
    }
}
