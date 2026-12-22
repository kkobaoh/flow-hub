using FlowHub.Api.Database;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.HostLink.Contracts;
using FlowHub.HostLink.Domain;
using FlowHub.HostLink.Infrastructure;
using FlowHub.Works.Contracts;
using Microsoft.EntityFrameworkCore;

namespace FlowHub.IntegrationTests;

/// <summary>
/// 上位との連携の DB（受けた頼み、上位へ届く前の報告）を、ローカルの PostgreSQL で確かめる（マイグレーションを当て、残して読み直す）。
/// </summary>
public class HostLinkDatabaseTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>決まった時刻（PostgreSQL の日時の列は UTC しか受け付けないので、UTC 以外の時刻で確かめる）。</summary>
    private static readonly DateTimeOffset Now = new(2026, 12, 14, 18, 0, 0, TimeSpan.FromHours(9));

    private static readonly LoaderSerialNumber Loader = new("LD0001");
    private static readonly DeviceSerialNumber Device = new("FR0001");
    private static readonly HostCommandId Command = new("C-1");
    private static readonly WorkId Work = new("W-1");

    /// <summary>スキーマを消してからマイグレーションを当て、DB を開く関数を返す。</summary>
    private static async Task<Func<HostLinkDbContext>> MigrateAsync()
    {
        var options = LocalPostgres.Options();
        await LocalPostgres.DropSchemaAsync(options, HostLinkDatabase.Schema, Token);
        var builder = new DbContextOptionsBuilder<HostLinkDbContext>();
        Databases.Configure(builder, options, HostLinkDatabase.Schema);
        await using (var context = new HostLinkDbContext(builder.Options))
        {
            await Databases.InitializeAsync(context, options, Token);
        }

        return () => new HostLinkDbContext(builder.Options);
    }

    [Fact]
    public async Task マイグレーションを当ててモードの印を残しモードを変えたら知らせの覚えとまだ当てていない指定を捨てる()
    {
        var open = await MigrateAsync();
        var options = LocalPostgres.Options();
        Task<WorkModeChange> SettleAsync(HostLinkMode mode) => HostLinkDatabase.SettleWorkModeAsync(
            b => Databases.Configure(b, options, HostLinkDatabase.Schema),
            (context, token) => Databases.InitializeAsync(context, options, token),
            WorkModeMark.Of(mode, integratedLinked: false),
            _ => Task.FromResult(0),
            Token);

        Assert.Equal(new WorkModeChange.Unrecorded(0, 0), await SettleAsync(HostLinkMode.Connected));
        await new DbHostEquipmentRepository(open).SaveAsync(new HostHeardEquipment(WorkAcceptor.Device(Device), HostHeardSignals.Both, HostAcceptance.OpenSince(Now), [Work]), Token);
        await new DbHostDesignationRepository(open).SaveAsync(
            new HostDesignation(new HostDesignationRequest(Command, Work, new RecipeId("R1"), new WorkSizeId("12インチ"), WorkPriority.None), HostDesignationState.AwaitingEntry, HostDesignationStatus.AwaitingEntry, Now),
            Token);
        Assert.Equal(new WorkModeChange.Same(), await SettleAsync(HostLinkMode.Connected));

        var change = await SettleAsync(HostLinkMode.Standard);

        Assert.Equal(new WorkModeChange.Changed(WorkModeMark.Of(HostLinkMode.Connected, integratedLinked: false), ForgottenSignals: 2, ForgottenDesignations: 1), change);
        Assert.Empty(await new DbHostEquipmentRepository(open).LoadAsync(Token));
        Assert.Empty(await new DbHostDesignationRepository(open).LoadAsync(Token));
    }

    [Fact]
    public async Task マイグレーションを当てて加工の時間と待った時間の実績を残して読み直せる()
    {
        var open = await MigrateAsync();
        var repository = new DbHostProcessRepository(open);
        HostProcessRun[] runs = [new(Device, Now, Now.AddMinutes(10)), new(Device, Now.AddMinutes(20), Now.AddMinutes(31))];
        var old = new HostPickupWait(Device, Now.AddDays(-40), Now.AddDays(-40).AddMinutes(1));
        var recent = new HostPickupWait(Device, Now, Now.AddMinutes(2));

        await repository.SaveRunsAsync(Device, [runs[0]], Token);
        await repository.SaveRunsAsync(Device, runs, Token);
        await repository.AddWaitAsync(old, Now.AddDays(-400), Token);
        await repository.AddWaitAsync(recent, Now.AddDays(-30), Token); // 残す日数より古い記録は消える

        var loaded = await repository.LoadAsync(Now.AddDays(-1), Token);
        Assert.Equal(runs, loaded.Runs);
        Assert.Equal([recent], loaded.Waits);
    }

    [Fact]
    public async Task マイグレーションを当てて受けた頼みを残し書き換えて読み直せる()
    {
        var open = await MigrateAsync();
        var command = new HostCommand(
            new HostWorkTransportRequest(Command, Work, WorkAcceptor.Device(Device))
            {
                Source = HostRequestedSource.At(WorkAcceptor.Loader(Loader)),
                Priority = WorkPriority.Rank(2),
                NeededBy = HostNeededBy.At(Now.AddMinutes(30)),
            },
            new WorkNumber(5),
            WorkAcceptor.Loader(Loader),
            new HostDispatch.Requested(new TransportId(9)),
            new HostRequestAccepted(HostWaitingReason.OperationStopped),
            Now)
        {
            Progress = HostTransportProgress.Waiting,
            Waiting = HostWaitingReason.OperationStopped,
        };
        var plain = new HostCommand(
            new HostWorkTransportRequest(new HostCommandId("C-2"), new WorkId("W-2"), WorkAcceptor.Loader(Loader)),
            new WorkNumber(6),
            WorkAcceptor.Device(Device),
            new HostDispatch.Requested(new TransportId(10)),
            new HostRequestAccepted(HostWaitingReason.NotWaiting),
            Now.AddSeconds(1));

        await new DbHostCommandRepository(open).SaveAsync(command, Token);
        await new DbHostCommandRepository(open).SaveAsync(plain, Token);
        var completed = command.Advance(HostTransportProgress.Completed, HostWaitingReason.NotWaiting, Now.AddMinutes(5));
        await new DbHostCommandRepository(open).SaveAsync(completed, Token);

        var loaded = (await new DbHostCommandRepository(open).LoadAsync(Token)).OrderBy(c => c.AcceptedAt).ToArray();
        Assert.Equal([completed, plain], loaded); // 終わった時刻（ProgressAt）も読み直せる

        // 終わってから決めた期間がたった覚えを、コマンド ID で消す（2026-12-21）
        await new DbHostCommandRepository(open).DeleteAsync([completed.Request.Command], Token);
        Assert.Equal([plain], await new DbHostCommandRepository(open).LoadAsync(Token));
    }

    [Fact]
    public async Task マイグレーションを当てて報告を残し捨てたものと届いたものを消して連番の順に読み直せる()
    {
        var open = await MigrateAsync();
        HostReport[] reports =
        [
            new(1, Now, new HostWorkLocationReport(Work, HostWorkPlace.Outside, HostWorkPlace.Of(new OnLoader(Loader)))),
            new(2, Now, new HostTransportProgressReport(Command, HostTransportProgress.Accepted)),
            new(3, Now, new HostTransportProgressReport(Command, HostTransportProgress.Waiting, HostWaitingReason.NoRoute)),
            new(4, Now, new HostIdMismatchReport(Command, Work, new WorkId("W-X"))),
            new(5, Now, new HostAlarmReport(HostAlarm.TransferOverdue, "受け渡しが終わりません。")),
            new(6, Now, new HostOperationReport(HostOperationState.Started)),
        ];

        await new DbHostReportRepository(open).SaveAsync(5, reports[..5], [], Token);
        await new DbHostReportRepository(open).SaveAsync(6, reports[5..], [1], Token); // 上限を超えて、一番古いものを捨てた
        await new DbHostReportRepository(open).DeleteAsync(2, Token); // 届いた

        var loaded = await new DbHostReportRepository(open).LoadAsync(Token);
        Assert.Equal(reports[2..], loaded.Pending);
        Assert.Equal(6, loaded.LastSequence);
        Assert.Equal(new DateTimeOffset(2026, 12, 14, 9, 0, 0, TimeSpan.Zero), loaded.Pending[0].At);
    }

    [Fact]
    public async Task マイグレーションを当てて配車へ頼んでいない頼みと装置とローダーの知らせの覚えを残して読み直せる()
    {
        var open = await MigrateAsync();

        // 待たせたまま取りやめた頼み：配車の搬送がない
        var neverRequested = new HostCommand(
            new HostWorkTransportRequest(Command, Work, WorkAcceptor.Device(Device)),
            new WorkNumber(5),
            WorkAcceptor.Loader(Loader),
            HostDispatch.NotRequested,
            new HostRequestAccepted(HostWaitingReason.DestinationNotAccepting),
            Now)
        {
            Progress = HostTransportProgress.Canceled,
            Ended = true,
        };
        await new DbHostCommandRepository(open).SaveAsync(neverRequested, Token);
        Assert.Equal([neverRequested], await new DbHostCommandRepository(open).LoadAsync(Token));

        var repository = new DbHostEquipmentRepository(open);
        await repository.SaveAsync(new HostHeardEquipment(WorkAcceptor.Device(Device), HostHeardSignals.Both, HostAcceptance.OpenSince(Now), [new WorkId("W-2"), Work]), Token);
        await repository.SaveAsync(new HostHeardEquipment(WorkAcceptor.Loader(Loader), HostHeardSignals.AcceptanceOnly, HostAcceptance.NotOpen, []), Token);
        await repository.SaveAsync(new HostHeardEquipment(WorkAcceptor.Device(Device), HostHeardSignals.Both, HostAcceptance.OpenSince(Now), [Work]), Token); // 書き換える

        var loaded = (await repository.LoadAsync(Token)).OrderBy(h => h.Place is DeviceAcceptor ? 0 : 1).ToArray();
        Assert.Equal(
            [
                (WorkAcceptor.Device(Device), HostHeardSignals.Both, HostAcceptance.OpenSince(Now), "W-1"),
                (WorkAcceptor.Loader(Loader), HostHeardSignals.AcceptanceOnly, HostAcceptance.NotOpen, string.Empty),
            ],
            loaded.Select(h => (h.Place, h.Signals, h.Acceptance, string.Join(",", h.Works.Select(w => w.Value)))));
    }
}
