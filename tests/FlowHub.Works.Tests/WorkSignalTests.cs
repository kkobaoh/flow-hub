using FlowHub.Equipment.Contracts;
using FlowHub.Works.Application;
using FlowHub.Works.Contracts;
using Microsoft.Extensions.Time.Testing;

namespace FlowHub.Works.Tests;

/// <summary>
/// 装置とローダーの知らせ（「受け入れできる」「出庫を受け入れできる」「加工が終わった」）を覚えるテスト。
/// 「受け入れできる」は知らせ1回で1個。まだ使っていない知らせに、同じ知らせが重なっても1回とみなす。
/// </summary>
public class WorkSignalTests
{
    private static readonly LoaderSerialNumber Ld1 = new("LD0001");
    private static readonly LoaderSerialNumber Ld9 = new("LD0009"); // 登録にないローダー
    private static readonly DeviceSerialNumber Fr1 = new("FR0001"); // そのまま → フレーム
    private static readonly DeviceSerialNumber Dc1 = new("DC0001"); // フレーム → フレーム
    private static readonly DeviceSerialNumber Nw1 = new("NW0001"); // ワークを扱わない装置
    private static readonly DateTimeOffset Start = new(2026, 12, 9, 9, 0, 0, TimeSpan.Zero);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private sealed record Fixture(WorkLedger Ledger, RememberingRepository Repository, IWorkSettings Settings, FakeTimeProvider Time, RecordingPublisher Events);

    /// <summary>
    /// ローダー LD0001、装置 FR0001・DC0001（ワークを扱う）と NW0001（扱わない）、レシピ R1（FR0001 → DC0001）。
    /// ワーク W-1 は FR0001 で加工中（工程 0 まで終わった）、W-2 はローダーの上。
    /// </summary>
    private static async Task<Fixture> SetupAsync()
    {
        var time = new FakeTimeProvider(Start);
        var site = await WorkSite.StandardAsync(Token, Nw1);
        var events = new RecordingPublisher();
        var (ledger, repository) = await site.OpenLedgerAsync(
            [
                new WorkRecord(TestWorkNumbers.Of(new WorkId("W-1")), new WorkId("W-1"), WorkForm.Bare, new OnDevice(Fr1, DeviceWorkPhase.Processing), WorkEntrySource.Loader(Ld1), Start, Start, WorkSite.Stage(0)),
                new WorkRecord(TestWorkNumbers.Of(new WorkId("W-2")), new WorkId("W-2"), WorkForm.Bare, new OnLoader(Ld1), WorkEntrySource.Loader(Ld1), Start, Start, WorkSite.Stage(0)),
            ],
            events,
            time,
            Token);
        return new Fixture(ledger, repository, site.Settings, time, events);
    }

    [Fact]
    public async Task 装置の受け入れできるを知らせた時刻と一緒に覚えて残す()
    {
        var f = await SetupAsync();
        f.Time.Advance(TimeSpan.FromMinutes(3));

        var result = await f.Ledger.ReportDeviceAcceptingAsync(Dc1, Token);

        Assert.Equal(SignalResult.Recorded, result);
        var acceptance = Assert.Single(f.Ledger.Acceptances());
        Assert.Equal(WorkAcceptor.Device(Dc1), acceptance.Acceptor);
        Assert.Equal(Start.AddMinutes(3), acceptance.Since);
        Assert.Equal(acceptance, Assert.Single(f.Repository.Saved.Acceptances));
    }

    [Fact]
    public async Task まだ使っていない知らせに同じ知らせが重なっても1回とみなし時刻も変えない()
    {
        var f = await SetupAsync();
        await f.Ledger.ReportDeviceAcceptingAsync(Dc1, Token);
        f.Time.Advance(TimeSpan.FromMinutes(5));

        var again = await f.Ledger.ReportDeviceAcceptingAsync(Dc1, Token);

        Assert.Equal(SignalResult.AlreadyRecorded, again);
        Assert.Equal(Start, Assert.Single(f.Ledger.Acceptances()).Since);
    }

    [Fact]
    public async Task ワークの設定のない装置と登録にないローダーの知らせは覚えない()
    {
        var f = await SetupAsync();

        Assert.Equal(SignalResult.NotWorkEquipment, await f.Ledger.ReportDeviceAcceptingAsync(Nw1, Token));
        Assert.Equal(SignalResult.NotWorkEquipment, await f.Ledger.ReportLoaderAcceptingAsync(Ld9, Token));
        Assert.Empty(f.Ledger.Acceptances());
    }

    [Fact]
    public async Task ローダーの出庫を受け入れできるも同じく覚える()
    {
        var f = await SetupAsync();

        Assert.Equal(SignalResult.Recorded, await f.Ledger.ReportLoaderAcceptingAsync(Ld1, Token));
        Assert.Equal(SignalResult.AlreadyRecorded, await f.Ledger.ReportLoaderAcceptingAsync(Ld1, Token));

        Assert.Equal(WorkAcceptor.Loader(Ld1), Assert.Single(f.Ledger.Acceptances()).Acceptor);
    }

    [Fact]
    public async Task 加工が終わったら工程を1つ進めて待ち始めた時刻を知らせの時刻にする()
    {
        var f = await SetupAsync();
        f.Time.Advance(TimeSpan.FromMinutes(7));

        var result = await f.Ledger.ReportProcessingFinishedAsync(Fr1, new WorkId("W-1"), Token);

        Assert.Equal(ProcessingFinishedResult.Recorded, result);
        var work = f.Ledger.Works().Single(w => w.Id == new WorkId("W-1"));
        Assert.Equal(new OnDevice(Fr1, DeviceWorkPhase.Finished), work.Location);
        Assert.Equal(1, Assert.IsType<WorkDesignated>(work.Stage).CompletedSteps);
        Assert.Equal(Start.AddMinutes(7), work.WaitingSince);
        Assert.Equal(work, f.Repository.Saved.Works.Single(w => w.Id == work.Id));
    }

    [Fact]
    public async Task IDを直す前のIDで届いた加工が終わったも同じワークの知らせとして受ける()
    {
        // 仮の ID TMP-000001 で加工をリクエストしたあとに、本当の ID W-5 に直した（装置は、伝えられた TMP-000001 で知らせる）
        var site = await WorkSite.StandardAsync(Token);
        var temporary = new WorkId("TMP-000001");
        var (ledger, _) = await site.OpenLedgerAsync(
            [new WorkRecord(TestWorkNumbers.Of(temporary), temporary, WorkForm.Bare, new OnDevice(Fr1, DeviceWorkPhase.Processing), WorkEntrySource.Loader(Ld1), Start, Start, WorkSite.Stage(0)) { Origin = WorkIdOrigin.Temporary }],
            new RecordingPublisher(),
            new FakeTimeProvider(Start),
            Token);
        Assert.Equal(WorkChangeResult.Saved, await ledger.ReplaceTemporaryIdAsync(temporary, new WorkId("W-5"), Token));

        Assert.Equal(ProcessingFinishedResult.Recorded, await ledger.ReportProcessingFinishedAsync(Fr1, temporary, Token));
        Assert.Equal(ProcessingFinishedResult.AlreadyFinished, await ledger.ReportProcessingFinishedAsync(Fr1, new WorkId("W-5"), Token));

        var work = Assert.Single(ledger.Works());
        Assert.Equal((new WorkId("W-5"), new OnDevice(Fr1, DeviceWorkPhase.Finished)), (work.Id, work.Location));
    }

    [Fact]
    public async Task 加工が終わったが重なって届いても工程は1つだけ進める()
    {
        var f = await SetupAsync();
        await f.Ledger.ReportProcessingFinishedAsync(Fr1, new WorkId("W-1"), Token);
        f.Time.Advance(TimeSpan.FromMinutes(1));

        var again = await f.Ledger.ReportProcessingFinishedAsync(Fr1, new WorkId("W-1"), Token);

        Assert.Equal(ProcessingFinishedResult.AlreadyFinished, again);
        var work = f.Ledger.Works().Single(w => w.Id == new WorkId("W-1"));
        Assert.Equal(1, Assert.IsType<WorkDesignated>(work.Stage).CompletedSteps);
        Assert.Equal(Start, work.WaitingSince);
    }

    [Fact]
    public async Task 知らないワークとその装置にないワークの加工が終わったは記録を変えない()
    {
        var f = await SetupAsync();
        var before = f.Ledger.Works();

        Assert.Equal(ProcessingFinishedResult.WorkNotFound, await f.Ledger.ReportProcessingFinishedAsync(Fr1, new WorkId("W-9"), Token));
        Assert.Equal(ProcessingFinishedResult.WorkNotOnDevice, await f.Ledger.ReportProcessingFinishedAsync(Dc1, new WorkId("W-1"), Token));
        Assert.Equal(ProcessingFinishedResult.WorkNotOnDevice, await f.Ledger.ReportProcessingFinishedAsync(Fr1, new WorkId("W-2"), Token));

        Assert.Equal(before, f.Ledger.Works());
        Assert.Equal(
            [
                (Fr1, new WorkId("W-9"), ProcessingFinishedResult.WorkNotFound),
                (Dc1, new WorkId("W-1"), ProcessingFinishedResult.WorkNotOnDevice),
                (Fr1, new WorkId("W-2"), ProcessingFinishedResult.WorkNotOnDevice),
            ],
            f.Events.Published.OfType<ProcessingFinishedMismatched>().Select(e => (e.Device, e.Work, e.Result)));
    }

    [Fact]
    public async Task 重なって届いた加工が終わったは記録と合わないとして知らせない()
    {
        var f = await SetupAsync();
        await f.Ledger.ReportProcessingFinishedAsync(Fr1, new WorkId("W-1"), Token);

        Assert.Equal(ProcessingFinishedResult.AlreadyFinished, await f.Ledger.ReportProcessingFinishedAsync(Fr1, new WorkId("W-1"), Token));

        Assert.Empty(f.Events.Published.OfType<ProcessingFinishedMismatched>());
    }

    [Fact]
    public async Task 装置のワークの設定がなくなっていたら加工が終わったを記録せず形を推測しない()
    {
        var f = await SetupAsync();
        Assert.Equal(WorkSettingChangeResult.Saved, await f.Settings.RemoveDeviceSettingAsync(Fr1, Token));
        var before = f.Ledger.Works();

        var result = await f.Ledger.ReportProcessingFinishedAsync(Fr1, new WorkId("W-1"), Token);

        Assert.Equal(ProcessingFinishedResult.DeviceNotHandlingWorks, result);
        Assert.Equal(before, f.Ledger.Works());
        Assert.Equal(new OnDevice(Fr1, DeviceWorkPhase.Processing), f.Repository.Saved.Works.Single(w => w.Id == new WorkId("W-1")).Location);
    }

    [Fact]
    public async Task 覚えた知らせと装置の上のワークは再起動で戻る()
    {
        var f = await SetupAsync();
        await f.Ledger.ReportDeviceAcceptingAsync(Dc1, Token);
        await f.Ledger.ReportProcessingFinishedAsync(Fr1, new WorkId("W-1"), Token);

        var restarted = new WorkLedger(f.Repository, f.Settings, new IgnoringPublisher(), f.Time);
        await restarted.LoadAsync(Token);

        Assert.Equal(f.Ledger.Acceptances(), restarted.Acceptances());
        Assert.Equal(f.Ledger.Works(), restarted.Works());
    }

    [Fact]
    public async Task 加工が終わったらワークの形を装置の出す形にする()
    {
        var f = await SetupAsync();

        await f.Ledger.ReportProcessingFinishedAsync(Fr1, new WorkId("W-1"), Token);

        Assert.Equal(WorkForm.Framed, f.Ledger.Works().Single(w => w.Id == new WorkId("W-1")).Form); // FR0001 は、そのまま → フレーム
    }

    [Fact]
    public async Task 運ぶ先の候補は入庫したワークは最初の工程の装置で加工が終わったら次の工程の装置で最後ならローダー()
    {
        var f = await SetupAsync();
        WorkRecord Work(string id) => f.Ledger.Works().Single(w => w.Id == new WorkId(id));

        Assert.Equal([WorkAcceptor.Device(Fr1)], Work("W-2").NextAcceptors());
        Assert.Empty(Work("W-1").NextAcceptors()); // 加工している

        await f.Ledger.ReportProcessingFinishedAsync(Fr1, new WorkId("W-1"), Token);
        Assert.Equal([WorkAcceptor.Device(Dc1)], Work("W-1").NextAcceptors());

        var last = Work("W-1") with { Location = new OnDevice(Dc1, DeviceWorkPhase.Finished), Stage = ((WorkDesignated)Work("W-1").Stage) with { CompletedSteps = 2 } };
        Assert.Equal([WorkAcceptor.Loader(Ld1)], last.NextAcceptors());
        var shipped = last with { Location = new OnLoader(Ld1) };
        Assert.Empty(shipped.NextAcceptors()); // 出庫したあと（取り出されるのを待っている）
    }

    [Fact]
    public async Task 知らせを予約するとほかのワークは使えず予約を解くとまた使える()
    {
        var f = await SetupAsync();
        await f.Ledger.ReportDeviceAcceptingAsync(Fr1, Token);

        Assert.Equal(ReservationResult.Reserved, await f.Ledger.ReserveAsync(TestWorkNumbers.Of(new WorkId("W-2")), WorkAcceptor.Device(Fr1), Token));
        Assert.Equal([new WorkReservation(new WorkId("W-2"), WorkAcceptor.Device(Fr1))], f.Ledger.Reservations());
        Assert.Equal(ReservationResult.WorkNotWaiting, await f.Ledger.ReserveAsync(TestWorkNumbers.Of(new WorkId("W-2")), WorkAcceptor.Device(Fr1), Token)); // もう予約した

        await f.Ledger.ReleaseAsync(TestWorkNumbers.Of(new WorkId("W-2")), Token);
        Assert.Empty(f.Ledger.Reservations());
        Assert.Equal(ReservationResult.Reserved, await f.Ledger.ReserveAsync(TestWorkNumbers.Of(new WorkId("W-2")), WorkAcceptor.Device(Fr1), Token));
    }

    [Fact]
    public async Task 知らせのない相手と運ぶ先でない相手と運ぶのを待っていないワークは予約しない()
    {
        var f = await SetupAsync();
        await f.Ledger.ReportDeviceAcceptingAsync(Dc1, Token);

        Assert.Equal(ReservationResult.AcceptanceNotOpen, await f.Ledger.ReserveAsync(TestWorkNumbers.Of(new WorkId("W-2")), WorkAcceptor.Device(Fr1), Token));
        Assert.Equal(ReservationResult.NotNextDestination, await f.Ledger.ReserveAsync(TestWorkNumbers.Of(new WorkId("W-2")), WorkAcceptor.Device(Dc1), Token));
        Assert.Equal(ReservationResult.WorkNotWaiting, await f.Ledger.ReserveAsync(TestWorkNumbers.Of(new WorkId("W-1")), WorkAcceptor.Device(Dc1), Token)); // 加工している
        Assert.Equal(ReservationResult.WorkNotWaiting, await f.Ledger.ReserveAsync(TestWorkNumbers.Of(new WorkId("W-9")), WorkAcceptor.Device(Dc1), Token));
        Assert.Empty(f.Ledger.Reservations());
    }

    [Fact]
    public async Task 予約はDBに残さず再起動したら知らせはまだ使っていないに戻る()
    {
        var f = await SetupAsync();
        await f.Ledger.ReportDeviceAcceptingAsync(Fr1, Token);
        await f.Ledger.ReserveAsync(TestWorkNumbers.Of(new WorkId("W-2")), WorkAcceptor.Device(Fr1), Token);

        var restarted = new WorkLedger(f.Repository, f.Settings, new IgnoringPublisher(), f.Time);
        await restarted.LoadAsync(Token);

        Assert.Empty(restarted.Reservations());
        Assert.Equal(WorkAcceptor.Device(Fr1), Assert.Single(restarted.Acceptances()).Acceptor);
    }

    [Fact]
    public async Task 取り除いたワークの予約は解く()
    {
        var f = await SetupAsync();
        await f.Ledger.ReportDeviceAcceptingAsync(Fr1, Token);
        await f.Ledger.ReserveAsync(TestWorkNumbers.Of(new WorkId("W-2")), WorkAcceptor.Device(Fr1), Token);

        await f.Ledger.RemoveAsync(new WorkId("W-2"), Token);

        Assert.Empty(f.Ledger.Reservations());
    }

    [Fact]
    public async Task 運ぶのを待っているワークか知らせが変わったら知らせる()
    {
        var f = await SetupAsync();

        await f.Ledger.ReportDeviceAcceptingAsync(Dc1, Token);
        await f.Ledger.ReportDeviceAcceptingAsync(Dc1, Token); // 重なった知らせは、変わっていない
        await f.Ledger.ReportProcessingFinishedAsync(Fr1, new WorkId("W-1"), Token);
        await f.Ledger.ReserveAsync(TestWorkNumbers.Of(new WorkId("W-1")), WorkAcceptor.Device(Dc1), Token); // 予約は、頼む側がしたことなので知らせない
        await f.Ledger.ReleaseAsync(TestWorkNumbers.Of(new WorkId("W-1")), Token);

        Assert.Equal(3, f.Events.Published.OfType<WorkWaitingChanged>().Count());
    }
}
