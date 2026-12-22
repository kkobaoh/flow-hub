using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.HostLink.Application;
using FlowHub.HostLink.Contracts;
using FlowHub.HostLink.Domain;
using FlowHub.HostLink.Infrastructure;
using FlowHub.Works.Contracts;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace FlowHub.HostLink.Tests;

/// <summary>受けた頼みと、上位へ送る前の報告を DB に残すテスト。メモリ上の SQLite を使う（同じ接続を開いている間だけ中身が残る）。</summary>
public sealed class HostLinkDatabaseTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 14, 18, 0, 0, TimeSpan.FromHours(9));
    private static readonly LoaderSerialNumber Ld1 = new("LD0001");
    private static readonly DeviceSerialNumber Fr1 = new("FR0001");
    private static readonly HostCommandId C1 = new("C-1");
    private static readonly HostCommandId C2 = new("C-2");
    private static readonly WorkId W1 = new("W-1");

    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly DbContextOptions<HostLinkDbContext> _options;

    public HostLinkDatabaseTests()
    {
        _connection.Open();
        _options = new DbContextOptionsBuilder<HostLinkDbContext>().UseSqlite(_connection).Options;
        using var context = new HostLinkDbContext(_options);
        context.Database.EnsureCreated();
    }

    public void Dispose() => _connection.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private DbHostCommandRepository Commands() => new(() => new HostLinkDbContext(_options));

    private DbHostReportRepository Reports() => new(() => new HostLinkDbContext(_options));

    private DbHostProcessRepository Processes() => new(() => new HostLinkDbContext(_options));

    private DbHostDesignationRepository Designations() => new(() => new HostLinkDbContext(_options));

    [Fact]
    public async Task 上位から受けた指定は入庫を待っているものも使い終えたものも残り書き換えられる()
    {
        var pending = new HostDesignation(
            new HostDesignationRequest(C1, W1, new RecipeId("R1"), new WorkSizeId("12インチ"), WorkPriority.Rank(2)), HostDesignationState.AwaitingEntry, HostDesignationStatus.AwaitingEntry, Now);
        var applied = new HostDesignation(
            new HostDesignationRequest(C2, new WorkId("W-2"), new RecipeId("R2"), new WorkSizeId("8インチ"), WorkPriority.None), HostDesignationState.Designated, HostDesignationStatus.Applied, Now.AddMinutes(1));
        await Designations().SaveAsync(pending, Token);
        await Designations().SaveAsync(applied, Token);

        Assert.Equal([pending, applied], (await Designations().LoadAsync(Token)).OrderBy(d => d.Request.Command.Value, StringComparer.Ordinal));

        // 入庫して当てた：同じコマンド ID の覚えを書き換える（返した答えは、そのまま）
        await Designations().SaveAsync(pending.Close(HostDesignationStatus.Applied, Now.AddMinutes(5)), Token);

        var reloaded = (await Designations().LoadAsync(Token)).Single(d => d.Request.Command == C1);
        Assert.Equal((HostDesignationState.AwaitingEntry, HostDesignationStatus.Applied, false), (reloaded.Answered, reloaded.Status, reloaded.Pending));
        Assert.Equal(pending.Request, reloaded.Request);
        Assert.Equal(Now.AddMinutes(5), reloaded.StatusAt); // 使い終えた時刻（覚えを消す期間を、ここから数える）

        await Designations().DeleteAsync([C1], Token);
        Assert.Equal([C2], (await Designations().LoadAsync(Token)).Select(d => d.Request.Command));
    }

    [Fact]
    public async Task セルとしての報告も帳面に残って読み直せる()
    {
        HostReportContent[] contents =
        [
            new HostWorkEnteredReport(W1, Ld1, HostEntryDesignation.AwaitingDesignation),
            new HostWorkEnteredReport(W1, Ld1, HostEntryDesignation.Designated),
            new HostWorkDesignatedReport(W1, new RecipeId("R1"), HostDesignator.Screen),
            new HostDesignationRefusedReport(C1, W1, HostDesignationRefusal.OutputFormMismatch),
            new HostProcessStepReport(W1, 2, Fr1, HostStepState.Finished),
            new HostWorkReadyToExitReport(W1, Ld1),
            new HostWorkTakenOutReport(W1),
            new HostWorkRenamedReport(new WorkId("TMP-000001"), W1),
            new HostCellTransportReport(12, W1, HostTransportProgress.Interrupted),
            new HostAlarmReport(HostAlarm.WorkNeedsCheck, "要確認"),
            new HostAlarmReport(HostAlarm.WorkLost, "所在不明"),
        ];
        HostReport[] reports = [.. contents.Select((content, index) => new HostReport(index + 1, Now.ToUniversalTime().AddSeconds(index), content))];

        await Reports().SaveAsync(reports.Length, reports, [], Token);

        var loaded = await Reports().LoadAsync(Token);
        Assert.Equal(reports, loaded.Pending);
        Assert.Equal(reports.Length, loaded.LastSequence);
    }

    [Fact]
    public async Task 加工の時間の実績は装置ごとに丸ごと入れ替えて残る()
    {
        var dc1 = new DeviceSerialNumber("DC0001");
        HostProcessRun[] first = [new(Fr1, Now, Now.AddMinutes(10)), new(Fr1, Now.AddMinutes(20), Now.AddMinutes(32))];
        await Processes().SaveRunsAsync(Fr1, first, Token);
        await Processes().SaveRunsAsync(dc1, [new(dc1, Now, Now.AddMinutes(1))], Token);

        Assert.Equal([new(dc1, Now, Now.AddMinutes(1)), .. first], (await Processes().LoadAsync(Now, Token)).Runs);

        HostProcessRun[] replaced = [first[1], new(Fr1, Now.AddMinutes(40), Now.AddMinutes(51))];
        await Processes().SaveRunsAsync(Fr1, replaced, Token);

        Assert.Equal(replaced, (await Processes().LoadAsync(Now, Token)).Runs.Where(r => r.Device == Fr1));
    }

    [Fact]
    public async Task 待った時間の実績は足すときに古い記録を消し読むのは決めた時刻からあとと装置ごとの直近の1件()
    {
        var dc1 = new DeviceSerialNumber("DC0001");
        var old = new HostPickupWait(Fr1, Now.AddDays(-40), Now.AddDays(-40).AddMinutes(1));
        var lastMonth = new HostPickupWait(dc1, Now.AddDays(-20), Now.AddDays(-20).AddMinutes(2));
        var yesterday = new HostPickupWait(Fr1, Now.AddDays(-1), Now.AddDays(-1).AddMinutes(3));
        var today = new HostPickupWait(Fr1, Now, Now.AddMinutes(4));
        await Processes().AddWaitAsync(old, Now.AddDays(-400), Token);
        await Processes().AddWaitAsync(lastMonth, Now.AddDays(-400), Token);
        await Processes().AddWaitAsync(yesterday, Now.AddDays(-400), Token);

        // 決めた時刻（今日の始まりなど）より前のものは、装置ごとの直近の1件だけを読む
        Assert.Equal([lastMonth, yesterday], (await Processes().LoadAsync(Now.AddHours(-1), Token)).Waits);

        // 足すときに、残す日数より古い記録を消す
        await Processes().AddWaitAsync(today, Now.AddDays(-30), Token);

        Assert.Equal([lastMonth, yesterday, today], (await Processes().LoadAsync(Now.AddDays(-400), Token)).Waits);
        Assert.Equal(HostProcessRecords.Empty.Runs, (await Processes().LoadAsync(Now, Token)).Runs);
    }

    [Fact]
    public async Task 受けた頼みは中身と答えと進み具合ごと残り書き換えられる()
    {
        var full = new HostCommand(
            new HostWorkTransportRequest(C1, W1, WorkAcceptor.Device(Fr1))
            {
                Source = HostRequestedSource.At(WorkAcceptor.Loader(Ld1)),
                Priority = WorkPriority.Rank(3),
                NeededBy = HostNeededBy.At(Now.AddMinutes(10)),
            },
            new WorkNumber(12),
            WorkAcceptor.Loader(Ld1),
            new HostDispatch.Requested(new TransportId(7)),
            new HostRequestAccepted(HostWaitingReason.OperationStopped),
            Now)
        {
            Progress = HostTransportProgress.Waiting,
            Waiting = HostWaitingReason.OperationStopped,
        };
        var plain = new HostCommand(
            new HostWorkTransportRequest(C2, new WorkId("W-2"), WorkAcceptor.Loader(Ld1)),
            new WorkNumber(13),
            WorkAcceptor.Device(Fr1),
            new HostDispatch.Requested(new TransportId(8)),
            new HostRequestAccepted(HostWaitingReason.NotWaiting),
            Now.AddSeconds(1));
        await Commands().SaveAsync(full, Token);
        await Commands().SaveAsync(plain, Token);

        Assert.Equal([full, plain], (await Commands().LoadAsync(Token)).OrderBy(c => c.AcceptedAt));

        var ended = full.Advance(HostTransportProgress.Completed, HostWaitingReason.NotWaiting, Now.AddMinutes(5));
        await Commands().SaveAsync(ended, Token);

        var reloaded = (await Commands().LoadAsync(Token)).OrderBy(c => c.AcceptedAt).ToArray();
        Assert.Equal([ended, plain], reloaded);
        Assert.True(reloaded[0].Ended);
        Assert.Equal(full.Request, reloaded[0].Request); // 同じコマンド ID の頼みと、中身を比べられる
    }

    [Fact]
    public async Task 受けた頼みの覚えをコマンドIDで消せる()
    {
        HostCommand Plain(HostCommandId id) => new(
            new HostWorkTransportRequest(id, W1, WorkAcceptor.Device(Fr1)),
            new WorkNumber(12),
            WorkAcceptor.Loader(Ld1),
            new HostDispatch.Requested(new TransportId(7)),
            new HostRequestAccepted(HostWaitingReason.NotWaiting),
            Now);
        await Commands().SaveAsync(Plain(C1), Token);
        await Commands().SaveAsync(Plain(C2), Token);

        await Commands().DeleteAsync([C1], Token);

        Assert.Equal([C2], (await Commands().LoadAsync(Token)).Select(c => c.Request.Command));
    }

    [Fact]
    public async Task 待たせている頼みは配車の搬送がないまま残り読み直すと頼んでいない頼みになる()
    {
        var plan = new HostTransportPlan(
            false,
            WorkAcceptor.Loader(Ld1),
            new HostTransferPlace(new FlowHub.Map.Contracts.PanelId("L1"), "loader:LD0001"),
            new HostTransferPlace(new FlowHub.Map.Contracts.PanelId("P1"), "device:FR0001"),
            WorkForm.Bare,
            new CarrierTypeId("bare-carrier"),
            TransportPriority.Unranked,
            Now,
            HostWaitingReason.NotWaiting);
        var held = new HostCommand(
            new HostWorkTransportRequest(C1, W1, WorkAcceptor.Device(Fr1)), new WorkNumber(12), WorkAcceptor.Loader(Ld1), new HostDispatch.Held(plan), new HostRequestAccepted(HostWaitingReason.DestinationNotAccepting), Now)
        {
            Progress = HostTransportProgress.Waiting,
            Waiting = HostWaitingReason.DestinationNotAccepting,
        };
        await Commands().SaveAsync(held, Token);

        // 運び方（搬送の計画）は残さない：再起動したら、待たせていた頼みは「中断した」と報告して終わりにする
        Assert.Equal([held with { Dispatch = HostDispatch.NotRequested }], await Commands().LoadAsync(Token));

        // 配車へ頼んだら、搬送が残る
        var requested = held.Requested(new TransportId(3), holdsAcceptance: true);
        await Commands().SaveAsync(requested, Token);
        Assert.Equal([requested.WithoutAcceptance()], await Commands().LoadAsync(Token)); // 押さえた知らせは残さない（再起動したら、まだ使っていないに戻る）
    }

    [Fact]
    public async Task 装置とローダーの知らせの覚えは相手ごとに残り書き換えられる()
    {
        HostEquipmentRepositoryView View(IReadOnlyList<HostHeardEquipment> loaded) =>
            new([.. loaded.OrderBy(h => h.Place.ToString(), StringComparer.Ordinal).Select(h => (h.Place, h.Signals, h.Acceptance, string.Join(",", h.Works.Select(w => w.Value))))]);
        var repository = new DbHostEquipmentRepository(() => new HostLinkDbContext(_options));
        var device = WorkAcceptor.Device(Fr1);
        var loader = WorkAcceptor.Loader(Ld1);
        Assert.Empty(await repository.LoadAsync(Token));

        await repository.SaveAsync(new HostHeardEquipment(device, HostHeardSignals.Both, HostAcceptance.OpenSince(Now), [new WorkId("W-2"), W1]), Token);
        await repository.SaveAsync(new HostHeardEquipment(loader, HostHeardSignals.AcceptanceOnly, HostAcceptance.NotOpen, []), Token);

        Assert.Equal(
            [(device, HostHeardSignals.Both, HostAcceptance.OpenSince(Now), "W-2,W-1"), (loader, HostHeardSignals.AcceptanceOnly, HostAcceptance.NotOpen, string.Empty)],
            View(await repository.LoadAsync(Token)).Rows); // ワークは、知らせの順

        await repository.SaveAsync(new HostHeardEquipment(device, HostHeardSignals.Both, HostAcceptance.NotOpen, [W1]), Token);

        Assert.Equal(
            [(device, HostHeardSignals.Both, HostAcceptance.NotOpen, "W-1"), (loader, HostHeardSignals.AcceptanceOnly, HostAcceptance.NotOpen, string.Empty)],
            View(await repository.LoadAsync(Token)).Rows);
    }

    [Theory]
    [InlineData(HostHeardSignals.AcceptanceOnly)]
    [InlineData(HostHeardSignals.WorkOnly)]
    [InlineData(HostHeardSignals.Both)]
    public async Task 受けたことのある知らせの種類は相手ごとに残り増えたら書き換わる(HostHeardSignals signals)
    {
        var repository = new DbHostEquipmentRepository(() => new HostLinkDbContext(_options));
        var device = WorkAcceptor.Device(Fr1);

        await repository.SaveAsync(new HostHeardEquipment(device, signals, HostAcceptance.NotOpen, []), Token);
        Assert.Equal(signals, Assert.Single(await repository.LoadAsync(Token)).Signals);

        await repository.SaveAsync(new HostHeardEquipment(device, HostHeardSignals.Both, HostAcceptance.NotOpen, []), Token);
        Assert.Equal(HostHeardSignals.Both, Assert.Single(await repository.LoadAsync(Token)).Signals);
    }

    private sealed record HostEquipmentRepositoryView(IReadOnlyList<(WorkAcceptor Place, HostHeardSignals Signals, HostAcceptance Acceptance, string Works)> Rows);

    public static TheoryData<string> Contents => new("progress", "waiting", "location", "mismatch", "alarm", "operation");

    private static HostReportContent Content(string kind) => kind switch
    {
        "progress" => new HostTransportProgressReport(C1, HostTransportProgress.Loaded),
        "waiting" => new HostTransportProgressReport(C1, HostTransportProgress.Waiting, HostWaitingReason.NoRoute),
        "location" => new HostWorkLocationReport(W1, HostWorkPlace.Of(new OnLoader(Ld1)), HostWorkPlace.Agv),
        "mismatch" => new HostIdMismatchReport(C1, W1, new WorkId("W-X")),
        "alarm" => new HostAlarmReport(HostAlarm.TransferOverdue, "受け渡しが終わりません。"),
        _ => new HostOperationReport(HostOperationState.Started),
    };

    [Theory]
    [MemberData(nameof(Contents))]
    public async Task 報告はどの中身も連番と時刻ごと残る(string kind)
    {
        var report = new HostReport(5, Now, Content(kind));

        await Reports().SaveAsync(5, [report], [], Token);

        var loaded = await Reports().LoadAsync(Token);
        Assert.Equal(report, Assert.Single(loaded.Pending));
        Assert.Equal(5, loaded.LastSequence);
    }

    [Fact]
    public async Task 報告は連番の順に読み捨てたものと届いたものは消え連番は残る()
    {
        HostReport Report(long sequence) => new(sequence, Now, new HostOperationReport(HostOperationState.Started));
        await Reports().SaveAsync(3, [Report(3), Report(1), Report(2)], [], Token);
        await Reports().SaveAsync(4, [Report(4)], [1], Token); // 上限を超えて、一番古いものを捨てた
        await Reports().DeleteAsync(2, Token); // 届いた

        var loaded = await Reports().LoadAsync(Token);

        Assert.Equal([3L, 4L], loaded.Pending.Select(r => r.Sequence));
        Assert.Equal(4, loaded.LastSequence);

        await Reports().DeleteAsync(3, Token);
        await Reports().DeleteAsync(4, Token);
        await Reports().DeleteAsync(4, Token); // もう消した報告を消しても、失敗しない
        var emptied = await Reports().LoadAsync(Token);
        Assert.Empty(emptied.Pending);
        Assert.Equal(4, emptied.LastSequence); // すべて届いて消えても、続きから付ける
    }

    [Fact]
    public async Task まだ何も残していなければ空の帳面()
    {
        var loaded = await Reports().LoadAsync(Token);

        Assert.Equal(0, loaded.LastSequence);
        Assert.Empty(loaded.Pending);
        Assert.Empty(await Commands().LoadAsync(Token));
    }
}
