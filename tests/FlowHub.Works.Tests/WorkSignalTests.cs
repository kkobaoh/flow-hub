using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Equipment;
using FlowHub.Equipment.Contracts;
using FlowHub.Map.Contracts;
using FlowHub.Works.Application;
using FlowHub.Works.Contracts;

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

    private sealed class IgnoringPublisher : IEventPublisher
    {
        public Task PublishAsync<TEvent>(TEvent integrationEvent, CancellationToken cancellationToken)
            where TEvent : IIntegrationEvent => Task.CompletedTask;
    }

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

    /// <summary>保存したものを覚えておく保存先（再起動で戻るかを確かめる）。</summary>
    private sealed class RememberingRepository(WorkLedgerSnapshot initial) : IWorkLedgerRepository
    {
        public WorkLedgerSnapshot Saved { get; private set; } = initial;

        public Task<WorkLedgerSnapshot> LoadAsync(CancellationToken cancellationToken) => Task.FromResult(Saved);

        public Task SaveWorkAsync(WorkRecord work, CancellationToken cancellationToken)
        {
            Saved = Saved with { Works = [.. Saved.Works.Where(w => w.Id != work.Id), work] };
            return Task.CompletedTask;
        }

        public Task SaveTemporaryNumberAsync(int number, CancellationToken cancellationToken)
        {
            Saved = Saved with { LastTemporaryNumber = number };
            return Task.CompletedTask;
        }

        public Task DeleteWorkAsync(WorkId work, CancellationToken cancellationToken)
        {
            Saved = Saved with { Works = [.. Saved.Works.Where(w => w.Id != work)] };
            return Task.CompletedTask;
        }

        public Task RenameWorkAsync(WorkId before, WorkRecord after, CancellationToken cancellationToken)
        {
            Saved = Saved with { Works = [.. Saved.Works.Where(w => w.Id != before), after] };
            return Task.CompletedTask;
        }

        public Task SaveAcceptanceAsync(AcceptanceSignal acceptance, CancellationToken cancellationToken)
        {
            Saved = Saved with { Acceptances = [.. Saved.Acceptances.Where(a => a.Acceptor != acceptance.Acceptor), acceptance] };
            return Task.CompletedTask;
        }

        public Task DeleteAcceptanceAsync(WorkAcceptor acceptor, CancellationToken cancellationToken)
        {
            Saved = Saved with { Acceptances = [.. Saved.Acceptances.Where(a => a.Acceptor != acceptor)] };
            return Task.CompletedTask;
        }
    }

    private sealed record Fixture(WorkLedger Ledger, RememberingRepository Repository, IWorkSettings Settings, ManualTimeProvider Time, RecordingPublisher Events);

    /// <summary>
    /// ローダー LD0001、装置 FR0001・DC0001（ワークを扱う）と NW0001（扱わない）、レシピ R1（FR0001 → DC0001）。
    /// ワーク W-1 は FR0001 で加工中（工程 0 まで終わった）、W-2 はローダーの上。
    /// </summary>
    private static async Task<Fixture> SetupAsync()
    {
        var time = new ManualTimeProvider(Start);
        var devices = InMemoryEquipment.Create();
        var panels = new HashSet<PanelId> { new("P1"), new("P2"), new("P3"), new("L1") };
        await devices.AddAsync(new DeviceRegistration(Fr1, new PanelId("P1"), new DeviceKind("FR")), panels, Token);
        await devices.AddAsync(new DeviceRegistration(Dc1, new PanelId("P2"), new DeviceKind("DC")), panels, Token);
        await devices.AddAsync(new DeviceRegistration(Nw1, new PanelId("P3"), new DeviceKind("NW")), panels, Token);
        var settings = InMemoryWorks.Create(devices);
        await settings.AddDeviceSettingAsync(new DeviceWorkSetting(Fr1, WorkForm.Bare, WorkForm.Framed, 1), Token);
        await settings.AddDeviceSettingAsync(new DeviceWorkSetting(Dc1, WorkForm.Framed, WorkForm.Framed, 1), Token);
        await settings.AddLoaderAsync(new LoaderRegistration(Ld1, new PanelId("L1")), new LoaderWorkSetting(WorkForm.Bare, WorkForm.Framed, 2), panels, Token);
        var recipe = new Recipe(new RecipeId("R1"), [Step(Fr1), Step(Dc1)]);
        var designated = new WorkDesignated(recipe, new WorkSizeId("12インチ"), WorkPriority.None, 0);
        var repository = new RememberingRepository(new WorkLedgerSnapshot(
            [
                new WorkRecord(new WorkId("W-1"), WorkForm.Bare, new OnDevice(Fr1, DeviceWorkPhase.Processing), Ld1, Start, Start, designated),
                new WorkRecord(new WorkId("W-2"), WorkForm.Bare, new OnLoader(Ld1), Ld1, Start, Start, designated),
            ],
            0));
        var events = new RecordingPublisher();
        var ledger = new WorkLedger(repository, settings, events, time);
        await ledger.LoadAsync(Token);
        return new Fixture(ledger, repository, settings, time, events);
    }

    private static RecipeStep Step(DeviceSerialNumber device) => new([new RecipeStepDevice(device, new DeviceDataName("d"))]);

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

        Assert.Equal(ReservationResult.Reserved, await f.Ledger.ReserveAsync(new WorkId("W-2"), WorkAcceptor.Device(Fr1), Token));
        Assert.Equal([new WorkReservation(new WorkId("W-2"), WorkAcceptor.Device(Fr1))], f.Ledger.Reservations());
        Assert.Equal(ReservationResult.WorkNotWaiting, await f.Ledger.ReserveAsync(new WorkId("W-2"), WorkAcceptor.Device(Fr1), Token)); // もう予約した

        await f.Ledger.ReleaseAsync(new WorkId("W-2"), Token);
        Assert.Empty(f.Ledger.Reservations());
        Assert.Equal(ReservationResult.Reserved, await f.Ledger.ReserveAsync(new WorkId("W-2"), WorkAcceptor.Device(Fr1), Token));
    }

    [Fact]
    public async Task 知らせのない相手と運ぶ先でない相手と運ぶのを待っていないワークは予約しない()
    {
        var f = await SetupAsync();
        await f.Ledger.ReportDeviceAcceptingAsync(Dc1, Token);

        Assert.Equal(ReservationResult.AcceptanceNotOpen, await f.Ledger.ReserveAsync(new WorkId("W-2"), WorkAcceptor.Device(Fr1), Token));
        Assert.Equal(ReservationResult.NotNextDestination, await f.Ledger.ReserveAsync(new WorkId("W-2"), WorkAcceptor.Device(Dc1), Token));
        Assert.Equal(ReservationResult.WorkNotWaiting, await f.Ledger.ReserveAsync(new WorkId("W-1"), WorkAcceptor.Device(Dc1), Token)); // 加工している
        Assert.Equal(ReservationResult.WorkNotWaiting, await f.Ledger.ReserveAsync(new WorkId("W-9"), WorkAcceptor.Device(Dc1), Token));
        Assert.Empty(f.Ledger.Reservations());
    }

    [Fact]
    public async Task 予約はDBに残さず再起動したら知らせはまだ使っていないに戻る()
    {
        var f = await SetupAsync();
        await f.Ledger.ReportDeviceAcceptingAsync(Fr1, Token);
        await f.Ledger.ReserveAsync(new WorkId("W-2"), WorkAcceptor.Device(Fr1), Token);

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
        await f.Ledger.ReserveAsync(new WorkId("W-2"), WorkAcceptor.Device(Fr1), Token);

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
        await f.Ledger.ReserveAsync(new WorkId("W-1"), WorkAcceptor.Device(Dc1), Token); // 予約は、頼む側がしたことなので知らせない
        await f.Ledger.ReleaseAsync(new WorkId("W-1"), Token);

        Assert.Equal(3, f.Events.Published.OfType<WorkWaitingChanged>().Count());
    }
}
