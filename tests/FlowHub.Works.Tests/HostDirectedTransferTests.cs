using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.Map.Contracts;
using FlowHub.Traffic.Contracts;
using FlowHub.Works.Application;
using FlowHub.Works.Contracts;
using FlowHub.Works.Domain;
using Microsoft.Extensions.Time.Testing;

namespace FlowHub.Works.Tests;

/// <summary>
/// 上位の頼みで運ぶ搬送（docs/domain/host-link.md「上位システムとの連携のモード」のスタンダード）の、ワークの受け渡しのテスト。
/// 上位の頼みの搬送では、装置で降ろしたあとに加工のリクエストを出さず、装置の上のワークは、加工の段階を知らないので、加工中でも積ませる。
/// 所在が変わったら、変わったことを知らせる（上位への報告のもと）。
/// </summary>
public class HostDirectedTransferTests
{
    private const string Host = "hostlink-works";
    private static readonly LoaderSerialNumber Ld1 = WorkSite.Ld1;
    private static readonly DeviceSerialNumber Fr1 = WorkSite.Fr1;
    private static readonly DeviceSerialNumber Dc1 = WorkSite.Dc1;
    private static readonly WorkId W2 = new("W-2"); // ローダーの上（指定を待っている。上位の現場では、レシピを持たない）
    private static readonly WorkId W3 = new("W-3"); // FR0001 の上（加工の段階は知らないので、加工中のまま）
    private static readonly TransportId T1 = new(1);
    private static readonly TransportId T2 = new(2);
    private static readonly DateTimeOffset Start = new(2026, 12, 14, 9, 0, 0, TimeSpan.Zero);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private sealed class FakeGateway : ITransferDesk, IWorkProcessingGateway
    {
        public List<string> Grants { get; } = [];

        public List<string> ProcessingRequests { get; } = [];

        public Task<ProcessingAnswer> RequestProcessingAsync(DeviceSerialNumber device, WorkId work, DeviceDataName deviceData, CancellationToken cancellationToken)
        {
            ProcessingRequests.Add($"{device} {work}");
            return Task.FromResult(ProcessingAnswer.Accepted);
        }

        public Task GrantAsync(string requester, TransferPartner partner, TransportId transport, TransferSide side, TransferContents contents, CancellationToken cancellationToken)
        {
            // 許可を出すのは、どちらの搬送でもワークの管理（完了は、ワークの管理へ届く）
            Assert.Equal(WorkTransportRequests.Requester, requester);
            Grants.Add($"#{transport} {side} {((WorkTransferContents)contents).Work}");
            return Task.CompletedTask;
        }

        public Task<TransferReportResult> ReportTransferCompletedAsync(TransportId transport, TransferSide side, TransferredItems transferred, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class FakeDispatching : IDispatchingService
    {
        public List<TransportId> Completed { get; } = [];

        public bool IsRunning => true;

        public Task<TransferCompletionResult> ReportTransferCompletedAsync(TransportId id, CancellationToken cancellationToken)
        {
            Completed.Add(id);
            return Task.FromResult(TransferCompletionResult.Accepted);
        }

        public Task<TransportId> RequestTransportAsync(TransportOrder order, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<AgvTransportRequestResult> RequestTransportFromAgvAsync(AgvTransportOrder order, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<TransportCancelResult> CancelAsync(TransportId id, TransportCancelScope scope, CancellationToken cancellationToken) => throw new NotSupportedException();

        public TransferReadiness TransferReadinessOf(TransportId id) => throw new NotSupportedException();

        public Task<TravelDistance> EstimateDistanceAsync(DistanceStart from, PanelId destination, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed record Fixture(WorkTransferService Transfers, WorkLedger Ledger, FakeGateway Gateway, FakeDispatching Dispatching, RecordingPublisher Events);

    private static async Task<Fixture> SetupAsync(bool hostDirected = true, WorkForm deliveredForm = WorkForm.Bare)
    {
        var time = new FakeTimeProvider(Start);
        var site = await WorkSite.StandardAsync(Token);
        var events = new RecordingPublisher();
        var (ledger, _) = await site.OpenLedgerAsync(
            [
                new WorkRecord(TestWorkNumbers.Of(W2), W2, deliveredForm, new OnLoader(Ld1), WorkEntrySource.Loader(Ld1), Start, Start, new AwaitingDesignation()),
                new WorkRecord(TestWorkNumbers.Of(W3), W3, WorkForm.Bare, new OnDevice(Fr1, DeviceWorkPhase.Processing), WorkEntrySource.Loader(Ld1), Start, Start, new AwaitingDesignation()),
            ],
            events,
            time,
            Token);
        var gateway = new FakeGateway();
        var dispatching = new FakeDispatching();
        var transfers = hostDirected
            ? WorkTransfers.Create(ledger, gateway, gateway, dispatching, events, time, new HostDirectedTransports(Host))
            : WorkTransfers.Create(ledger, gateway, gateway, dispatching, events, time);
        return new Fixture(transfers, ledger, gateway, dispatching, events);
    }

    private static TransferPermissionRequested Permission(string requester, TransportId transport, WorkId work, string endpoint, TransferSide side) =>
        new(EventMetadata.CreateRoot($"transport:{transport}", new FakeTimeProvider(Start)), transport, requester, [TestWorkNumbers.Of(work).CargoRef], endpoint, side);

    private static WorkRecord Work(Fixture f, WorkId id) => f.Ledger.Works().Single(w => w.Id == id);

    [Fact]
    public async Task 上位の頼みの搬送は装置で降ろしても加工のリクエストを出さない()
    {
        var f = await SetupAsync();
        await f.Transfers.OnTransferPermissionRequestedAsync(Permission(Host, T1, W2, "loader:LD0001", TransferSide.Load), Token);
        await f.Transfers.ReportTransferCompletedAsync(T1, W2, Token);
        await f.Transfers.OnTransferPermissionRequestedAsync(Permission(Host, T1, W2, "device:FR0001", TransferSide.Unload), Token);

        var result = await f.Transfers.ReportTransferCompletedAsync(T1, W2, Token);

        Assert.Equal(WorkTransferReportResult.Recorded, result);
        Assert.Equal(["#1 Load W-2", "#1 Unload W-2"], f.Gateway.Grants);
        Assert.Equal(new OnDevice(Fr1, DeviceWorkPhase.Processing), Work(f, W2).Location);
        Assert.Empty(f.Gateway.ProcessingRequests); // 加工のリクエストは、上位が出す
        Assert.Empty(f.Events.Published.OfType<ProcessingRequestFailed>());
        Assert.Equal([T1, T1], f.Dispatching.Completed);
    }

    [Fact]
    public async Task 上位の頼みの搬送は加工中の装置からも積める()
    {
        var f = await SetupAsync();

        await f.Transfers.OnTransferPermissionRequestedAsync(Permission(Host, T2, W3, "device:FR0001", TransferSide.Load), Token);
        await f.Transfers.ReportTransferCompletedAsync(T2, W3, Token);

        Assert.Equal(["#2 Load W-3"], f.Gateway.Grants);
        Assert.Equal(new InAgv(T2), Work(f, W3).Location);
        Assert.Empty(f.Events.Published.OfType<WorkTransferNotGranted>());
    }

    [Fact]
    public async Task 上位の頼みの搬送で積んだら形を搬送元の設定に合わせ降ろしても変えない()
    {
        var f = await SetupAsync();

        await f.Transfers.OnTransferPermissionRequestedAsync(Permission(Host, T2, W3, "device:FR0001", TransferSide.Load), Token);
        Assert.Equal(WorkForm.Bare, Work(f, W3).Form); // 積むまでは変えない
        await f.Transfers.ReportTransferCompletedAsync(T2, W3, Token);
        Assert.Equal(WorkForm.Framed, Work(f, W3).Form); // FR0001 の出す形

        await f.Transfers.OnTransferPermissionRequestedAsync(Permission(Host, T2, W3, "device:DC0001", TransferSide.Unload), Token);
        await f.Transfers.ReportTransferCompletedAsync(T2, W3, Token);
        Assert.Equal(WorkForm.Framed, Work(f, W3).Form);
    }

    [Fact]
    public async Task 上位の頼みの搬送でローダーから積んだら入庫する形に合わせる()
    {
        var f = await SetupAsync(deliveredForm: WorkForm.Framed); // 出庫する形のまま、ローダーの上にいる

        await f.Transfers.OnTransferPermissionRequestedAsync(Permission(Host, T1, W2, "loader:LD0001", TransferSide.Load), Token);
        await f.Transfers.ReportTransferCompletedAsync(T1, W2, Token);

        Assert.Equal(WorkForm.Bare, Work(f, W2).Form);
    }

    [Fact]
    public async Task このシステムが頼んだ搬送で積んでも形は変えない()
    {
        var f = await SetupAsync(deliveredForm: WorkForm.Framed);

        await f.Transfers.OnTransferPermissionRequestedAsync(Permission(WorkTransportRequests.Requester, T1, W2, "loader:LD0001", TransferSide.Load), Token);
        await f.Transfers.ReportTransferCompletedAsync(T1, W2, Token);

        Assert.Equal(new InAgv(T1), Work(f, W2).Location);
        Assert.Equal(WorkForm.Framed, Work(f, W2).Form);
    }

    [Fact]
    public async Task このシステムが頼んだ搬送は加工中の装置からは積めないまま()
    {
        var f = await SetupAsync();

        await f.Transfers.OnTransferPermissionRequestedAsync(Permission(WorkTransportRequests.Requester, T2, W3, "device:FR0001", TransferSide.Load), Token);

        Assert.Empty(f.Gateway.Grants);
        Assert.Equal(WorkTransferRefusal.WorkNotThere, Assert.Single(f.Events.Published.OfType<WorkTransferNotGranted>()).Reason);
    }

    [Fact]
    public async Task 上位の頼みの搬送でも要確認のワークとほかの装置のワークは積めない()
    {
        var f = await SetupAsync();

        await f.Transfers.OnTransferPermissionRequestedAsync(Permission(Host, T2, W3, "device:DC0001", TransferSide.Load), Token);

        Assert.Empty(f.Gateway.Grants);
        Assert.Equal(WorkTransferRefusal.WorkNotThere, Assert.Single(f.Events.Published.OfType<WorkTransferNotGranted>()).Reason);
        Assert.False(AcceptorKind.Of(WorkAcceptor.Device(Fr1)).CanLoadWhenDirectedByHost(new OnDevice(Fr1, DeviceWorkPhase.NeedsCheck)));
        Assert.True(AcceptorKind.Of(WorkAcceptor.Device(Fr1)).CanLoadWhenDirectedByHost(new OnDevice(Fr1, DeviceWorkPhase.Finished)));
        Assert.True(AcceptorKind.Of(WorkAcceptor.Loader(Ld1)).CanLoadWhenDirectedByHost(new OnLoader(Ld1)));
        Assert.False(AcceptorKind.Of(WorkAcceptor.Loader(Ld1)).CanLoadWhenDirectedByHost(new InAgv(T1)));
    }

    [Fact]
    public async Task 上位の要求元を決めていなければその要求元の許可と取りやめは扱わない()
    {
        var f = await SetupAsync(hostDirected: false);

        await f.Transfers.OnTransferPermissionRequestedAsync(Permission(Host, T1, W2, "loader:LD0001", TransferSide.Load), Token);

        Assert.Empty(f.Gateway.Grants);
        Assert.Empty(f.Events.Published.OfType<WorkTransferNotGranted>());
    }

    [Fact]
    public async Task 上位の頼みの搬送を受け渡しの途中で取りやめたら所在不明にする()
    {
        var f = await SetupAsync();
        await f.Transfers.OnTransferPermissionRequestedAsync(Permission(Host, T1, W2, "loader:LD0001", TransferSide.Load), Token);

        await f.Transfers.OnTransportCanceledAsync(
            new TransportCanceled(EventMetadata.CreateRoot("transport:1", new FakeTimeProvider(Start)), T1, Host, new AgvSerialNumber("AG0001"), Loaded: false, CargoLost: true), Token);

        Assert.Equal(new WorkLocationUnknown(WorkLostReason.TransferInterrupted), Work(f, W2).Location);
    }

    [Fact]
    public async Task 所在が変わったら前と今の所在を知らせ変わらなければ知らせない()
    {
        var f = await SetupAsync();
        await f.Transfers.OnTransferPermissionRequestedAsync(Permission(Host, T1, W2, "loader:LD0001", TransferSide.Load), Token);
        Assert.Empty(f.Events.Published.OfType<WorkLocationChanged>());

        await f.Transfers.ReportTransferCompletedAsync(T1, W2, Token);
        await f.Ledger.ChangePriorityAsync(W2, WorkPriority.None, Token); // 所在は変わらない
        await f.Transfers.OnTransferPermissionRequestedAsync(Permission(Host, T1, W2, "device:FR0001", TransferSide.Unload), Token);
        await f.Transfers.ReportTransferCompletedAsync(T1, W2, Token);

        var changes = f.Events.Published.OfType<WorkLocationChanged>().ToArray();
        Assert.Equal(
            [
                (W2, TestWorkNumbers.Of(W2), new OnLoader(Ld1), new InAgv(T1)),
                (W2, TestWorkNumbers.Of(W2), new InAgv(T1), (WorkLocation)new OnDevice(Fr1, DeviceWorkPhase.Processing)),
            ],
            changes.Select(c => (c.Work, c.Number, c.Before, c.After)));
        Assert.All(changes, c => Assert.Equal("work:W-2", c.Metadata.CorrelationId));
    }

    [Fact]
    public void 所在の変わったワークは前と今の両方にあるワークを内部の番号の順に拾う()
    {
        WorkRecord Record(long number, string id, WorkLocation location) =>
            new(new WorkNumber(number), new WorkId(id), WorkForm.Bare, location, WorkEntrySource.Loader(Ld1), Start, Start, new AwaitingDesignation());
        var before = new WorkLedgerSnapshot(
            [Record(3, "C", new OnLoader(Ld1)), Record(1, "A", new OnLoader(Ld1)), Record(2, "B", new OnDevice(Dc1, DeviceWorkPhase.Processing)), Record(4, "D", new OnLoader(Ld1))], 0);
        var after = new WorkLedgerSnapshot(
            [
                Record(1, "A2", new InAgv(T1)), // ID を直しても、同じワーク
                Record(2, "B", new OnDevice(Dc1, DeviceWorkPhase.Processing)), // 変わらない
                Record(3, "C", new WorkLocationUnknown(WorkLostReason.IdMismatch)),
                Record(5, "E", new OnLoader(Ld1)), // 新しく入った（前がない）
            ],
            0); // D は外した（今がない）

        var changes = WorkLocationChanges.Between(before, after);

        Assert.Equal(
            [
                (new WorkId("A2"), new OnLoader(Ld1), new InAgv(T1)),
                (new WorkId("C"), new OnLoader(Ld1), (WorkLocation)new WorkLocationUnknown(WorkLostReason.IdMismatch)),
            ],
            changes.Select(c => (c.Work.Id, c.Before, c.Work.Location)));
    }
}
