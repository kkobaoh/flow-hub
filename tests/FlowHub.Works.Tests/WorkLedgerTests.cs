using FlowHub.Equipment.Contracts;
using FlowHub.Works.Contracts;
using Microsoft.Extensions.Time.Testing;
using static FlowHub.Works.Tests.WorkSite;

namespace FlowHub.Works.Tests;

/// <summary>ワークの入庫（ローダーの「入庫した」が先、レシピ・サイズ・優先度の指定があと）とワークの記録のテスト。</summary>
public class WorkLedgerTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 8, 9, 0, 0, TimeSpan.Zero);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private sealed record Fixture(IWorkLedger Ledger, IWorkSettings Settings, RecordingPublisher Events, FakeTimeProvider Time);

    /// <summary>
    /// ローダー LD0001（そのままで入庫、フレームで出庫、置ける数 2）、装置 FR0001（そのまま → フレーム）と DC0001（フレーム → フレーム）、
    /// レシピ R1（FR0001 → DC0001）と R2（DC0001 だけ）、サイズ 12インチ。
    /// </summary>
    private static async Task<Fixture> SetupAsync()
    {
        var time = new FakeTimeProvider(Start);
        var site = await StandardAsync(Token);
        await site.Settings.AddRecipeAsync(R1, Token);
        await site.Settings.AddRecipeAsync(new Recipe(new RecipeId("R2"), [Step(Dc1)]), Token);
        await site.Settings.AddSizeAsync(new WorkSizeId("12インチ"), Token);
        var events = new RecordingPublisher();
        return new Fixture(InMemoryWorks.CreateLedger(site.Settings, events, time), site.Settings, events, time);
    }

    [Fact]
    public async Task 入庫したワークはローダーの入庫する形で指定を待っているとして記録する()
    {
        var f = await SetupAsync();

        var entered = await f.Ledger.ReportEnteredAsync(Ld1, ReadWorkId.Of(new WorkId("W-1")), Token);

        Assert.Equal(new WorkId("W-1"), Assert.IsType<WorkEntered>(entered).Work);
        var work = Assert.Single(f.Ledger.Works());
        Assert.Equal((new WorkId("W-1"), WorkForm.Bare, WorkEntrySource.Loader(Ld1), Start, Start), (work.Id, work.Form, work.EntrySource, work.EnteredAt, work.WaitingSince));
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
    public async Task 上位システムの側からの指定は上位システムが指定する現場でだけ受けて取り消すと指定を待っているに戻る()
    {
        var f = await SetupAsync();
        await f.Ledger.ReportEnteredAsync(Ld1, ReadWorkId.Of(new WorkId("W-1")), Token);

        // 画面で指定する現場（既定）では、上位システムの側からは指定しない
        Assert.Equal(DesignationResult.DesignatedOnScreen, await f.Ledger.DesignateAsUpstreamAsync(new WorkId("W-1"), new RecipeId("R2"), new WorkSizeId("12インチ"), WorkPriority.None, Token));
        Assert.Equal(DesignationWithdrawal.NotDesignated, await f.Ledger.WithdrawDesignationAsync(new WorkId("W-1"), Token));

        await f.Settings.SetDesignationSourceAsync(DesignationSource.Upstream, Token);
        Assert.Equal(DesignationResult.Designated, await f.Ledger.DesignateAsUpstreamAsync(new WorkId("W-1"), new RecipeId("R1"), new WorkSizeId("12インチ"), WorkPriority.Rank(1), Token));
        Assert.IsType<WorkDesignated>(Assert.Single(f.Ledger.Works()).Stage);

        // まだ運び始めていないので、取り消せる。取り消したら、指定し直せる
        Assert.Equal(DesignationWithdrawal.Withdrawn, await f.Ledger.WithdrawDesignationAsync(new WorkId("W-1"), Token));
        Assert.IsType<AwaitingDesignation>(Assert.Single(f.Ledger.Works()).Stage);
        Assert.Equal(DesignationWithdrawal.WorkNotFound, await f.Ledger.WithdrawDesignationAsync(new WorkId("W-9"), Token));
        Assert.Equal(DesignationResult.Designated, await f.Ledger.DesignateAsUpstreamAsync(new WorkId("W-1"), new RecipeId("R1"), new WorkSizeId("12インチ"), WorkPriority.None, Token));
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
    public async Task 仮のIDの頭TMPで始まるIDを読んだら読めなかったのと同じに仮のIDを付ける()
    {
        var f = await SetupAsync();

        var entered = await f.Ledger.ReportEnteredAsync(Ld1, ReadWorkId.Of(new WorkId("TMP-000009")), Token);
        var lower = await f.Ledger.ReportEnteredAsync(Ld1, ReadWorkId.Of(new WorkId("tmp-1")), Token);

        Assert.Equal(new WorkId("TMP-000001"), Assert.IsType<WorkEnteredTemporarily>(entered).Work);
        Assert.Equal(new WorkId("TMP-000002"), Assert.IsType<WorkEnteredTemporarily>(lower).Work);
        Assert.All(f.Events.Published.OfType<WorkGivenTemporaryId>(), n => Assert.IsType<IdUnreadable>(n.Reason));
    }

    [Fact]
    public async Task 仮のIDを直すときにTMPで始まるIDを入れたら形の誤りとして断る()
    {
        var f = await SetupAsync();
        await f.Ledger.ReportEnteredAsync(Ld1, ReadWorkId.Unreadable, Token);

        await Assert.ThrowsAsync<ArgumentException>(() => f.Ledger.ReplaceTemporaryIdAsync(new WorkId("TMP-000001"), new WorkId("TMP-000005"), Token));

        Assert.Equal(new WorkId("TMP-000001"), Assert.Single(f.Ledger.Works()).Id);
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
    public async Task 仮のIDと置ける数を超えたことを一度に知らせるときは別々のイベントIDで同じ相関IDにする()
    {
        var f = await SetupAsync();
        await f.Ledger.ReportEnteredAsync(Ld1, ReadWorkId.Of(new WorkId("W-1")), Token);
        await f.Ledger.ReportEnteredAsync(Ld1, ReadWorkId.Of(new WorkId("W-2")), Token);

        await f.Ledger.ReportEnteredAsync(Ld1, ReadWorkId.Unreadable, Token);

        var temporary = Assert.Single(f.Events.Published.OfType<WorkGivenTemporaryId>()).Metadata;
        var over = Assert.Single(f.Events.Published.OfType<LoaderOverfilled>()).Metadata;
        Assert.NotEqual(temporary.EventId, over.EventId);
        Assert.Equal(temporary.CorrelationId, over.CorrelationId);
    }

    [Fact]
    public async Task 設定のないローダーや登録にないローダーからの入庫は断る()
    {
        var f = await SetupAsync();

        Assert.IsType<EntryLoaderUnknown>(await f.Ledger.ReportEnteredAsync(new LoaderSerialNumber("LD0009"), ReadWorkId.Of(new WorkId("W-1")), Token));
        Assert.Empty(f.Ledger.Works());
        var unknown = Assert.Single(f.Events.Published.OfType<WorkEntryFromUnknownLoader>()); // 画面とログに1回知らせる
        Assert.Equal((new LoaderSerialNumber("LD0009"), ReadWorkId.Of(new WorkId("W-1"))), (unknown.Loader, unknown.Read));
    }

    [Fact]
    public async Task 上位が知らせたローダーの上のワークは置ける数を超えても記録して知らせず同じIDと設定のないローダーは断る()
    {
        var f = await SetupAsync();
        Assert.Equal(FoundOnLoaderResult.Recorded, await f.Ledger.ReportFoundOnLoaderAsync(Ld1, new WorkId("W-1"), Token));
        Assert.Equal(FoundOnLoaderResult.Recorded, await f.Ledger.ReportFoundOnLoaderAsync(Ld1, new WorkId("W-2"), Token));

        // 置ける数（2）を超える
        Assert.Equal(FoundOnLoaderResult.Recorded, await f.Ledger.ReportFoundOnLoaderAsync(Ld1, new WorkId("W-3"), Token));

        Assert.Equal(3, f.Ledger.Works().Count);
        var work = f.Ledger.Works().Single(w => w.Id == new WorkId("W-3"));
        Assert.Equal((WorkForm.Bare, WorkEntrySource.Loader(Ld1), new OnLoader(Ld1), Start), (work.Form, work.EntrySource, work.Location, work.EnteredAt));
        Assert.Empty(f.Events.Published.OfType<LoaderOverfilled>());
        Assert.Equal(FoundOnLoaderResult.AlreadyRegistered, await f.Ledger.ReportFoundOnLoaderAsync(Ld1, new WorkId("W-1"), Token));
        Assert.Equal(FoundOnLoaderResult.LoaderNotHandlingWorks, await f.Ledger.ReportFoundOnLoaderAsync(new LoaderSerialNumber("LD0009"), new WorkId("W-4"), Token));
        Assert.Equal(3, f.Ledger.Works().Count);
        Assert.Empty(f.Events.Published.OfType<WorkGivenTemporaryId>());
    }

    [Fact]
    public async Task 上位が知らせた装置の上のワークは装置の出す形で記録し同じIDとワークの設定のない装置は断る()
    {
        var f = await SetupAsync();

        Assert.Equal(FoundOnDeviceResult.Recorded, await f.Ledger.ReportFoundOnDeviceAsync(Fr1, new WorkId("W-1"), Token));

        var work = Assert.Single(f.Ledger.Works());
        Assert.Equal(
            (new WorkId("W-1"), WorkForm.Framed, WorkEntrySource.Device(Fr1), new OnDevice(Fr1, DeviceWorkPhase.Processing), Start),
            (work.Id, work.Form, work.EntrySource, work.Location, work.EnteredAt));
        Assert.IsType<AwaitingDesignation>(work.Stage);
        Assert.Equal(FoundOnDeviceResult.AlreadyRegistered, await f.Ledger.ReportFoundOnDeviceAsync(Dc1, new WorkId("W-1"), Token));
        Assert.Equal(FoundOnDeviceResult.DeviceNotHandlingWorks, await f.Ledger.ReportFoundOnDeviceAsync(new DeviceSerialNumber("XX0009"), new WorkId("W-2"), Token));
        Assert.Single(f.Ledger.Works());

        // 出庫先が決まらないので、指定は断る（インテグレーテッドでの動きは、まだ決まっていない）
        Assert.Equal(DesignationResult.EntrySourceNotLoader, await f.Ledger.DesignateAsync(new WorkId("W-1"), new RecipeId("R2"), new WorkSizeId("12インチ"), WorkPriority.None, Token));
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
    public async Task 仮のIDを直したら直す前と直したあとのIDを知らせる()
    {
        var f = await SetupAsync();
        await f.Ledger.ReportEnteredAsync(Ld1, ReadWorkId.Unreadable, Token);
        var number = Assert.Single(f.Ledger.Works()).Number;

        await f.Ledger.ReplaceTemporaryIdAsync(new WorkId("TMP-000001"), new WorkId("W-2"), Token);

        var replaced = Assert.Single(f.Events.Published.OfType<WorkTemporaryIdReplaced>());
        Assert.Equal((number, new WorkId("TMP-000001"), new WorkId("W-2")), (replaced.Number, replaced.Temporary, replaced.Actual));
        Assert.Equal("work:W-2", replaced.Metadata.CorrelationId);
    }

    [Fact]
    public async Task IDを直す前のIDで届いた取り出されたも同じワークの知らせとして受ける()
    {
        var f = await SetupAsync();
        await f.Ledger.ReportEnteredAsync(Ld1, ReadWorkId.Unreadable, Token);
        await f.Ledger.ReplaceTemporaryIdAsync(new WorkId("TMP-000001"), new WorkId("W-2"), Token);

        Assert.Equal([new WorkId("TMP-000001")], Assert.Single(f.Ledger.Works()).PreviousIds.Ids);
        Assert.Equal(TakenOutResult.Removed, await f.Ledger.ReportTakenOutAsync(Ld1, new WorkId("TMP-000001"), Token));

        Assert.Empty(f.Ledger.Works());
        Assert.Equal(new WorkId("W-2"), Assert.Single(f.Events.Published.OfType<WorkRemoved>()).Work);
    }

    [Fact]
    public async Task 直す前の仮のIDと同じIDを読んでも別の仮のIDになり直す前のIDの知らせは直したワークの知らせとして受ける()
    {
        // 2026-12-17 に書き直した：仮の ID の頭で始まる ID は読めなかったのと同じに扱うので、直す前の仮の ID と同じ ID のワークは、もうできない
        var f = await SetupAsync();
        await f.Ledger.ReportEnteredAsync(Ld1, ReadWorkId.Unreadable, Token);
        await f.Ledger.ReplaceTemporaryIdAsync(new WorkId("TMP-000001"), new WorkId("W-2"), Token);
        await f.Ledger.ReportEnteredAsync(Ld1, ReadWorkId.Of(new WorkId("TMP-000001")), Token);

        Assert.Equal(TakenOutResult.Removed, await f.Ledger.ReportTakenOutAsync(Ld1, new WorkId("TMP-000001"), Token));

        Assert.Equal(new WorkId("TMP-000002"), Assert.Single(f.Ledger.Works()).Id); // 直す前の ID の知らせで、W-2 を取り出した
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
