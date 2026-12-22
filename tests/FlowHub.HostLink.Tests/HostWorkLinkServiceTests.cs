using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.HostLink.Contracts;
using FlowHub.HostLink.Domain;
using FlowHub.Map.Contracts;
using FlowHub.Traffic.Contracts;
using FlowHub.Works.Contracts;

namespace FlowHub.HostLink.Tests;

/// <summary>
/// 上位との連携の窓口（ワークのスタンダード）：上位からの搬送の頼みを受けて配車へ頼み、進み具合と所在の変化を上位へ報告する
/// （docs/domain/host-link.md「上位システムとの連携のモード（スタンダード、コネクテッド、インテグレーテッド）」）。ワークの管理は本物（DB に残さない）、配車と上位は代わり。
/// </summary>
public class HostWorkLinkServiceTests
{
    private static readonly LoaderSerialNumber Ld1 = HostLinkSite.Ld1;
    private static readonly DeviceSerialNumber Fr1 = HostLinkSite.Fr1;
    private static readonly DeviceSerialNumber Dc1 = HostLinkSite.Dc1;
    private static readonly WorkId W1 = new("W-1");
    private static readonly HostCommandId C1 = new("C-1");
    private static readonly HostCommandId C2 = new("C-2");
    private static readonly TransportId T1 = new(1);
    private static readonly AgvSerialNumber Agv1 = new("AG0001");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static WorkAcceptor Loader => WorkAcceptor.Loader(Ld1);

    /// <summary>W-1 を、ローダー LD0001 から装置 FR0001 へ（知らない ID なので、搬送元を添える）。</summary>
    private static HostWorkTransportRequest FromLoader(HostCommandId command) =>
        new(command, W1, WorkAcceptor.Device(Fr1)) { Source = HostRequestedSource.At(Loader) };

    private static HostTransportProgressReport Progress(HostCommandId command, HostTransportProgress progress, HostWaitingReason waiting = HostWaitingReason.NotWaiting) =>
        new(command, progress, waiting);

    private static HostWorkLocationReport Moved(HostWorkPlace before, HostWorkPlace after) => new(W1, before, after);

    private static readonly HostWorkPlace AtLoader = HostWorkPlace.Of(WorkAcceptor.Loader(Ld1));
    private static readonly HostWorkPlace AtFr1 = HostWorkPlace.Of(WorkAcceptor.Device(Fr1));

    /// <summary>W-1 を、ローダーから FR0001 へ運ぶ頼みを受けたところ（搬送 #1）。</summary>
    private static async Task<HostLinkSite> AcceptedAsync()
    {
        var site = await HostLinkSite.CreateAsync(Token);
        Assert.Equal(new HostRequestAccepted(HostWaitingReason.NotWaiting), await site.Link.RequestTransportAsync(FromLoader(C1), Token));
        await site.SettleAsync(Token);
        return site;
    }

    [Fact]
    public async Task 知らないIDは添えたローダーにある記録を作り上位の要求元で配車へ頼んで受けたと報告する()
    {
        using var site = await HostLinkSite.CreateAsync(Token);
        var needed = HostLinkSite.Start.AddMinutes(20);

        var answer = await site.Link.RequestTransportAsync(FromLoader(C1) with { Priority = WorkPriority.Rank(2), NeededBy = HostNeededBy.At(needed) }, Token);
        await site.SettleAsync(Token);

        Assert.Equal(new HostRequestAccepted(HostWaitingReason.NotWaiting), answer);
        var work = Assert.Single(site.Ledger.Works());
        Assert.Equal((W1, WorkForm.Bare, new OnLoader(Ld1)), (work.Id, work.Form, work.Location)); // 形は、ローダーの入庫する形
        var (transport, order) = Assert.Single(site.Dispatching.Orders);
        Assert.Equal(
            new TransportOrder(HostLinkTransports.WorkRequester, [work.Number.CargoRef], new PanelId("L1"), "loader:LD0001", new PanelId("P1"), "device:FR0001", new CarrierTypeId("bare-carrier"), TransportPriority.Rank(2), needed) with { CargoRefs = order.CargoRefs },
            order);
        Assert.Equal([work.Number.CargoRef], order.CargoRefs);
        Assert.Equal([Moved(HostWorkPlace.Outside, AtLoader), Progress(C1, HostTransportProgress.Accepted)], site.Delivered);
        Assert.Equal(
            [new HostTransportStatus(C1, W1, AtLoader, AtFr1, HostTransportProgress.Accepted, HostWaitingReason.NotWaiting)],
            site.Link.Transports());
        Assert.Equal(new Dictionary<TransportId, WorkNumber> { [transport] = work.Number }, site.Link.ActiveTrips());
    }

    [Fact]
    public async Task まだ終わっていない頼みの搬送先を運んでいる途中の搬送先として答え終わったら答えない()
    {
        using var site = await AcceptedAsync();

        Assert.Equal([WorkAcceptor.Device(Fr1)], site.Link.DestinationsOnTheWay());

        await site.PublishAsync(new TransportCompleted(site.Metadata(T1), T1, HostLinkTransports.WorkRequester), Token);

        Assert.Empty(site.Link.DestinationsOnTheWay());
    }

    [Fact]
    public async Task 上位の頼みでローダーに記録を作るときは置ける数を見ず超えても知らせない()
    {
        using var site = await HostLinkSite.CreateAsync(Token);

        // LD0001 の置ける数は 2。3個めの記録を、上位の頼みで作る
        foreach (var (command, work) in new[] { ("C-1", "W-1"), ("C-2", "W-2"), ("C-3", "W-3") })
        {
            var request = new HostWorkTransportRequest(new HostCommandId(command), new WorkId(work), WorkAcceptor.Device(Fr1)) { Source = HostRequestedSource.At(Loader) };
            Assert.Equal(new HostRequestAccepted(HostWaitingReason.NotWaiting), await site.Link.RequestTransportAsync(request, Token));
        }

        await site.SettleAsync(Token);

        Assert.Equal(3, site.Ledger.Works().Count(w => w.Location == new OnLoader(Ld1)));
        Assert.All(site.Ledger.Works(), w => Assert.Equal(WorkEntrySource.Loader(Ld1), w.EntrySource));
        lock (site.Bus.Published)
        {
            Assert.Empty(site.Bus.Published.OfType<LoaderOverfilled>());
        }
    }

    [Fact]
    public async Task 知らないIDは添えた装置にある記録も作り装置の出す形で装置から積んで運ぶ()
    {
        using var site = await HostLinkSite.CreateAsync(Token);
        var request = new HostWorkTransportRequest(C1, W1, WorkAcceptor.Device(Dc1)) { Source = HostRequestedSource.At(WorkAcceptor.Device(Fr1)) };

        var answer = await site.Link.RequestTransportAsync(request, Token);
        await site.SettleAsync(Token);

        Assert.Equal(new HostRequestAccepted(HostWaitingReason.NotWaiting), answer);
        var work = Assert.Single(site.Ledger.Works());
        Assert.Equal(
            (W1, WorkForm.Framed, new OnDevice(Fr1, DeviceWorkPhase.Processing), WorkEntrySource.Device(Fr1)),
            (work.Id, work.Form, work.Location, work.EntrySource)); // 形は、装置の出す形。入庫のもとは、その装置
        var (transport, order) = Assert.Single(site.Dispatching.Orders);
        Assert.Equal(("device:FR0001", "device:DC0001", new CarrierTypeId("frame-carrier")), (order.SourceEndpoint, order.DestinationEndpoint, order.Carrier));
        Assert.Equal([Moved(HostWorkPlace.Outside, AtFr1), Progress(C1, HostTransportProgress.Accepted)], site.Delivered);

        // 加工の段階を知らないので、加工中のままでも積める
        await site.TransferAsync(transport, W1, "device:FR0001", TransferSide.Load, Token);
        Assert.Equal(new InAgv(transport), Assert.Single(site.Ledger.Works()).Location);
    }

    [Fact]
    public async Task 記録にあるワークは所在から搬送元を決めて運ぶ()
    {
        using var site = await HostLinkSite.CreateAsync(Token);
        Assert.IsType<WorkEntered>(await site.Ledger.ReportEnteredAsync(Ld1, ReadWorkId.Of(W1), Token));

        var answer = await site.Link.RequestTransportAsync(new HostWorkTransportRequest(C1, W1, WorkAcceptor.Device(Fr1)), Token);
        await site.SettleAsync(Token);

        Assert.IsType<HostRequestAccepted>(answer);
        Assert.Equal("loader:LD0001", Assert.Single(site.Dispatching.Orders).Order.SourceEndpoint);
        Assert.Equal([Progress(C1, HostTransportProgress.Accepted)], site.Delivered); // 記録は作っていないので、所在の変化はない
    }

    [Fact]
    public async Task 断った頼みは配車へ頼まず報告もせず覚えもしない()
    {
        using var site = await HostLinkSite.CreateAsync(Token);

        var refused = await site.Link.RequestTransportAsync(new HostWorkTransportRequest(C1, W1, WorkAcceptor.Device(Fr1)), Token);
        var mismatch = await site.Link.RequestTransportAsync(new HostWorkTransportRequest(C1, W1, WorkAcceptor.Device(Dc1)) { Source = HostRequestedSource.At(Loader) }, Token);
        await site.SettleAsync(Token);

        Assert.Equal(new HostRequestRefused(HostRequestRefusal.UnknownWorkWithoutSource), refused);
        Assert.Equal(new HostRequestRefused(HostRequestRefusal.DestinationCannotAccept), mismatch); // そのままのワークを、フレームで受け取る装置へ
        Assert.Empty(site.Dispatching.Orders);
        Assert.Empty(site.Ledger.Works()); // 断った頼みでは、記録を作らない
        Assert.Empty(site.Delivered);
        Assert.Empty(site.Commands.Saved);

        // 断った頼みと同じコマンド ID でも、直した頼みは受ける
        Assert.IsType<HostRequestAccepted>(await site.Link.RequestTransportAsync(FromLoader(C1), Token));
    }

    [Fact]
    public async Task 同じコマンドIDの頼みは中身が同じなら二度運ばずに前の答えを返し違えば断る()
    {
        using var site = await AcceptedAsync();

        var again = await site.Link.RequestTransportAsync(FromLoader(C1), Token);
        var different = await site.Link.RequestTransportAsync(FromLoader(C1) with { Priority = WorkPriority.Rank(1) }, Token);
        var other = await site.Link.RequestTransportAsync(FromLoader(C2), Token);
        await site.SettleAsync(Token);

        Assert.Equal(new HostRequestAccepted(HostWaitingReason.NotWaiting), again);
        Assert.Equal(new HostRequestRefused(HostRequestRefusal.CommandIdReused), different);
        Assert.Equal(new HostRequestRefused(HostRequestRefusal.AlreadyInTransport), other); // 別のコマンド ID で、同じものを運ぶ頼み
        Assert.Single(site.Dispatching.Orders);
        Assert.Single(site.Delivered.OfType<HostTransportProgressReport>());
    }

    [Fact]
    public async Task 運転が停止のあいだも受けて待たせ答えと報告で知らせスタートも報告する()
    {
        using var site = await HostLinkSite.CreateAsync(Token);
        site.Dispatching.IsRunning = false;
        Assert.Equal(new HostSystemStatus(HostOperationState.Stopped), site.Link.SystemStatus());

        var answer = await site.Link.RequestTransportAsync(FromLoader(C1), Token);
        await site.SettleAsync(Token);

        Assert.Equal(new HostRequestAccepted(HostWaitingReason.OperationStopped), answer);
        Assert.Single(site.Dispatching.Orders); // 配車へは頼んである（スタートにしたら割り当てる）
        Assert.Equal(
            [Moved(HostWorkPlace.Outside, AtLoader), Progress(C1, HostTransportProgress.Accepted), Progress(C1, HostTransportProgress.Waiting, HostWaitingReason.OperationStopped)],
            site.Delivered);
        Assert.Equal((HostTransportProgress.Waiting, HostWaitingReason.OperationStopped), (site.Link.Transports()[0].Progress, site.Link.Transports()[0].Waiting));

        site.Dispatching.IsRunning = true;
        await site.PublishAsync(new OperationStarted(EventMetadata.CreateRoot("operation", site.Time)), Token);

        Assert.Equal(new HostOperationReport(HostOperationState.Started), site.Delivered[^1]);
        Assert.Equal(new HostSystemStatus(HostOperationState.Started), site.Link.SystemStatus());
    }

    [Fact]
    public async Task 運転を停止にしたと伝えられたら全体の状態として報告する()
    {
        using var site = await HostLinkSite.CreateAsync(Token);

        // 起動のときの停止
        await site.Link.NoticeStoppedOnLaunchAsync(Token);
        await site.SettleAsync(Token);
        Assert.Equal([new HostOperationReport(HostOperationState.Stopped)], site.Delivered);

        // 画面でスタートして（配車の知らせが届いてから）、画面で停止した
        await site.PublishAsync(new OperationStarted(EventMetadata.CreateRoot("operation", site.Time)), Token);
        await site.Link.NoticeStoppedOnScreenAsync(wasRunning: true, Token);
        await site.SettleAsync(Token);
        Assert.Equal(
            [new HostOperationReport(HostOperationState.Stopped), new HostOperationReport(HostOperationState.Started), new HostOperationReport(HostOperationState.Stopped)],
            site.Delivered);

        // もう停止だったところで、画面で停止を押した：何も変わらないので、報告しない
        await site.Link.NoticeStoppedOnScreenAsync(wasRunning: false, Token);
        await site.SettleAsync(Token);
        Assert.Equal(3, site.Delivered.Count);
    }

    [Fact]
    public async Task スタートの知らせが届く前に画面で停止してもスタートと停止を起きた順に1回ずつ報告する()
    {
        using var site = await HostLinkSite.CreateAsync(Token);

        // 画面でスタートした（配車の知らせは、まだ届いていない）すぐあとに、画面で停止した
        await site.Link.NoticeStoppedOnScreenAsync(wasRunning: true, Token);
        await site.PublishAsync(new OperationStarted(EventMetadata.CreateRoot("operation", site.Time)), Token); // 遅れて届いた、スタートの知らせ
        await site.SettleAsync(Token);
        Assert.Equal([new HostOperationReport(HostOperationState.Started), new HostOperationReport(HostOperationState.Stopped)], site.Delivered);

        // 次のスタートは、知らせが届いたときに報告する
        await site.PublishAsync(new OperationStarted(EventMetadata.CreateRoot("operation", site.Time)), Token);
        await site.SettleAsync(Token);
        Assert.Equal(
            [new HostOperationReport(HostOperationState.Started), new HostOperationReport(HostOperationState.Stopped), new HostOperationReport(HostOperationState.Started)],
            site.Delivered);
    }

    [Fact]
    public async Task 運び終えるまでの進み具合と所在の変化を順に報告し加工のリクエストは出さない()
    {
        using var site = await AcceptedAsync();

        await site.TransferAsync(T1, W1, "loader:LD0001", TransferSide.Load, Token);
        await site.TransferAsync(T1, W1, "device:FR0001", TransferSide.Unload, Token);
        await site.PublishAsync(new TransportCompleted(site.Metadata(T1), T1, HostLinkTransports.WorkRequester), Token);

        Assert.Equal(
            [
                Moved(HostWorkPlace.Outside, AtLoader),
                Progress(C1, HostTransportProgress.Accepted),
                Progress(C1, HostTransportProgress.Loaded),
                Moved(AtLoader, HostWorkPlace.Agv),
                Progress(C1, HostTransportProgress.Unloaded),
                Moved(HostWorkPlace.Agv, AtFr1),
                Progress(C1, HostTransportProgress.Completed),
            ],
            site.Delivered);
        Assert.Equal(Enumerable.Range(1, 7).Select(i => (long)i), site.Sink.Received.Select(r => r.Sequence));
        Assert.Empty(site.Partners.ProcessingRequests); // 加工のリクエストは、上位が出す
        Assert.Empty(site.Link.Transports()); // 終わった頼みは、今ある搬送に数えない
        Assert.Equal([new HostWorkLocation(W1, AtFr1)], site.Link.WorkLocations());

        // 装置の上のワークは、加工の段階を知らないまま、次の頼みで運べる（形は FR0001 の出す形＝フレーム）
        Assert.IsType<HostRequestAccepted>(await site.Link.RequestTransportAsync(new HostWorkTransportRequest(C2, W1, WorkAcceptor.Device(Dc1)), Token));
        var next = site.Dispatching.Orders[^1].Order;
        Assert.Equal(("device:FR0001", "device:DC0001", new CarrierTypeId("frame-carrier")), (next.SourceEndpoint, next.DestinationEndpoint, next.Carrier));
        await site.TransferAsync(new TransportId(2), W1, "device:FR0001", TransferSide.Load, Token);
        Assert.Equal(new InAgv(new TransportId(2)), site.Ledger.Works().Single().Location);
    }

    [Fact]
    public async Task AGVを割り当てたと知らされたら報告し付け替えのあとに割り当て直されても同じ報告は重ねない()
    {
        using var site = await AcceptedAsync();
        TransportAssigned Assigned(string agv, string requester) => new(site.Metadata(T1), T1, requester, new AgvSerialNumber(agv), site.Time.GetUtcNow());

        await site.PublishAsync(Assigned("AG0001", WorkTransportRequests.Requester), Token); // ほかの要求元の搬送
        Assert.Equal(2, site.Delivered.Count);

        var assigned = Assigned("AG0001", HostLinkTransports.WorkRequester);
        await site.PublishAsync(assigned, Token);
        await site.PublishAsync(assigned, Token); // 同じイベントが、もう一度届いた

        Assert.Equal([Progress(C1, HostTransportProgress.AgvAssigned)], site.Delivered.Skip(2));
        Assert.Equal(HostTransportProgress.AgvAssigned, Assert.Single(site.Link.Transports()).Progress);

        // 付け替えで外されて、別の AGV に割り当て直された：進み具合は「AGV を割り当てた」のままなので、報告を重ねない
        await site.PublishAsync(Assigned("AG0002", HostLinkTransports.WorkRequester), Token);
        Assert.Equal(3, site.Delivered.Count);

        // 積んだあとに、遅れて届いた割り当ての知らせでは、進み具合を戻さない
        await site.TransferAsync(T1, W1, "loader:LD0001", TransferSide.Load, Token);
        await site.PublishAsync(Assigned("AG0002", HostLinkTransports.WorkRequester), Token);
        Assert.Equal(HostTransportProgress.Loaded, Assert.Single(site.Link.Transports()).Progress);
        Assert.DoesNotContain(Progress(C1, HostTransportProgress.AgvAssigned), site.Delivered.Skip(3));
    }

    [Fact]
    public async Task 取りやめの頼みは画面の取りやめと同じ決まりで受け取りやめたら報告する()
    {
        using var site = await AcceptedAsync();

        Assert.Equal(HostCancelResult.UnknownCommand, await site.Link.CancelAsync(C2, Token));
        site.Dispatching.CancelResult = TransportCancelResult.Canceling;
        Assert.Equal(HostCancelResult.StoppingAfterTransfer, await site.Link.CancelAsync(C1, Token));
        site.Dispatching.CancelResult = TransportCancelResult.Completing;
        Assert.Equal(HostCancelResult.CompletingTransport, await site.Link.CancelAsync(C1, Token));
        site.Dispatching.CancelResult = TransportCancelResult.NotCancelable;
        Assert.Equal(HostCancelResult.NotCancelable, await site.Link.CancelAsync(C1, Token));
        await site.SettleAsync(Token);
        Assert.Single(site.Link.Transports()); // まだ取りやめていない
        Assert.DoesNotContain(Progress(C1, HostTransportProgress.Canceled), site.Delivered);

        site.Dispatching.CancelResult = TransportCancelResult.Canceled;
        Assert.Equal(HostCancelResult.Canceled, await site.Link.CancelAsync(C1, Token));
        await site.SettleAsync(Token);

        Assert.Equal([T1, T1, T1, T1], site.Dispatching.Canceled);
        Assert.Equal(Progress(C1, HostTransportProgress.Canceled), site.Delivered[^1]);
        Assert.Empty(site.Link.Transports());
        Assert.Equal(HostCancelResult.NotCancelable, await site.Link.CancelAsync(C1, Token)); // もう取りやめた頼み
        Assert.Equal(4, site.Dispatching.Canceled.Count); // 配車へは頼まない

        // 取りやめたあとは、同じワークを別の頼みで運べる
        Assert.IsType<HostRequestAccepted>(await site.Link.RequestTransportAsync(new HostWorkTransportRequest(C2, W1, WorkAcceptor.Device(Fr1)), Token));
    }

    [Fact]
    public async Task 配車が取りやめを知らせたら取りやめたと報告し重なった知らせでは報告を重ねない()
    {
        using var site = await AcceptedAsync();
        Assert.Equal(HostCancelResult.Canceled, await site.Link.CancelAsync(C1, Token)); // 割り当てたあとの取りやめは、配車も知らせてくる
        var canceled = new TransportCanceled(site.Metadata(T1), T1, HostLinkTransports.WorkRequester, Agv1, Loaded: false);

        await site.PublishAsync(canceled, Token);
        await site.PublishAsync(canceled, Token);

        Assert.Single(site.Delivered, Progress(C1, HostTransportProgress.Canceled));
    }

    [Theory]
    [InlineData(HostLinkMode.Standard)]
    [InlineData(HostLinkMode.Connected)]
    public async Task 人が仮のIDを直したら直す前と直したあとのIDを報告し同じ知らせが重なっても報告を重ねない(HostLinkMode mode)
    {
        using var site = await HostLinkSite.CreateAsync(Token, mode: mode);
        await site.Ledger.ReportEnteredAsync(Ld1, ReadWorkId.Unreadable, Token);
        var temporary = Assert.Single(site.Ledger.Works()).Id;
        await site.SettleAsync(Token);

        await site.Ledger.ReplaceTemporaryIdAsync(temporary, W1, Token);
        await site.SettleAsync(Token);
        var replaced = site.Bus.Published.OfType<WorkTemporaryIdReplaced>().Single();
        await site.PublishAsync(replaced, Token); // 届け直し（同じ EventId）

        Assert.Single(site.Delivered, new HostWorkRenamedReport(temporary, W1));
    }

    [Fact]
    public async Task 同じイベントがもう一度届いても報告を重ねない()
    {
        using var site = await AcceptedAsync();
        var number = site.Ledger.Works().Single().Number;
        var moved = new WorkLocationChanged(EventMetadata.CreateRoot("work:W-1", site.Time), W1, number, new OnLoader(Ld1), new WorkLocationUnknown(WorkLostReason.TransferInterrupted));
        var started = new OperationStarted(EventMetadata.CreateRoot("operation", site.Time));

        await site.PublishAsync(moved, Token);
        await site.PublishAsync(moved, Token); // 届け直し（同じ EventId）
        await site.PublishAsync(started, Token);
        await site.PublishAsync(started, Token);

        Assert.Equal([Moved(AtLoader, HostWorkPlace.Unknown), new HostOperationReport(HostOperationState.Started)], site.Delivered.Skip(2));
    }

    [Fact]
    public async Task 画面で搬送を取りやめたら取りやめたと報告する()
    {
        using var site = await AcceptedAsync();

        await site.PublishAsync(new TransportCanceled(site.Metadata(T1), T1, HostLinkTransports.WorkRequester, Agv1, Loaded: false), Token);
        Assert.Equal(Progress(C1, HostTransportProgress.Canceled), site.Delivered[^1]);

        // 割り当て前の取りやめも、配車が知らせる
        Assert.IsType<HostRequestAccepted>(await site.Link.RequestTransportAsync(new HostWorkTransportRequest(C2, W1, WorkAcceptor.Device(Fr1)), Token));
        var t2 = new TransportId(2);
        await site.PublishAsync(new TransportCanceledBeforeAssignment(site.Metadata(new TransportId(99)), new TransportId(99), HostLinkTransports.WorkRequester), Token); // 覚えのない搬送
        await site.PublishAsync(new TransportCanceledBeforeAssignment(site.Metadata(t2), t2, WorkTransportRequests.Requester), Token); // ほかの要求元の搬送
        Assert.Single(site.Link.Transports());

        await site.PublishAsync(new TransportCanceledBeforeAssignment(site.Metadata(t2), t2, HostLinkTransports.WorkRequester), Token);
        await site.PublishAsync(new TransportCanceledBeforeAssignment(site.Metadata(t2), t2, HostLinkTransports.WorkRequester), Token); // 重なった知らせ

        Assert.Equal(Progress(C2, HostTransportProgress.Canceled), site.Delivered[^1]);
        Assert.Single(site.Delivered, r => r == Progress(C2, HostTransportProgress.Canceled));
        Assert.Empty(site.Link.Transports());
    }

    [Fact]
    public async Task 中断と運べるAGVがいないことを報告し同じ知らせでは報告を重ねない()
    {
        using var site = await AcceptedAsync();
        TransportUnassignable Unassignable(UnassignableReason reason) =>
            new(site.Metadata(T1), T1, HostLinkTransports.WorkRequester, reason, new CarrierTypeId("bare-carrier"), new PanelId("L1"));

        await site.PublishAsync(Unassignable(UnassignableReason.NoRoute), Token);
        await site.PublishAsync(Unassignable(UnassignableReason.NoRoute), Token); // 別のイベントでも、同じわけ
        await site.PublishAsync(Unassignable(UnassignableReason.NoAgvForCarrier), Token);
        await site.PublishAsync(new TransportInterrupted(site.Metadata(T1), T1, HostLinkTransports.WorkRequester), Token);

        Assert.Equal(
            [
                Progress(C1, HostTransportProgress.Waiting, HostWaitingReason.NoRoute),
                Progress(C1, HostTransportProgress.Waiting, HostWaitingReason.NoAgvForCarrier),
                Progress(C1, HostTransportProgress.Interrupted),
            ],
            site.Delivered.Skip(2));
        Assert.Equal(HostTransportProgress.Interrupted, Assert.Single(site.Link.Transports()).Progress); // 中断した搬送は、まだ今ある搬送（やり直すか、取りやめる）
    }

    [Fact]
    public async Task ほかの要求元の搬送のイベントは扱わない()
    {
        using var site = await AcceptedAsync();
        var before = site.Delivered.Count;

        await site.PublishAsync(new TransportCompleted(site.Metadata(T1), T1, WorkTransportRequests.Requester), Token);
        await site.PublishAsync(new TransportInterrupted(site.Metadata(T1), T1, "consumables"), Token);
        await site.PublishAsync(new TransferOverdue(site.Metadata(T1), T1, "consumables", Agv1, "device:FR0001", TransferSide.Load, TimeSpan.FromMinutes(5)), Token);

        Assert.Equal(before, site.Delivered.Count);
        Assert.Single(site.Link.Transports());
    }

    [Fact]
    public async Task 物が外へ出たと知らされたら記録から外して報告し積む前の搬送を取りやめる()
    {
        using var site = await AcceptedAsync();

        Assert.Equal(HostTakenOutResult.UnknownWork, await site.Link.ReportTakenOutAsync(new WorkId("W-9"), Token));
        Assert.Equal(HostTakenOutResult.Removed, await site.Link.ReportTakenOutAsync(W1, Token));
        await site.SettleAsync(Token);

        Assert.Empty(site.Ledger.Works());
        Assert.Equal([T1], site.Dispatching.Canceled);
        Assert.Equal([Moved(AtLoader, HostWorkPlace.Outside), Progress(C1, HostTransportProgress.Canceled)], site.Delivered.Skip(2));
        Assert.Empty(site.Link.Transports());
        Assert.Empty(site.Link.WorkLocations());
    }

    [Fact]
    public async Task 積んだあとに外へ出たと知らされても搬送は取りやめない()
    {
        using var site = await AcceptedAsync();
        await site.TransferAsync(T1, W1, "loader:LD0001", TransferSide.Load, Token);

        Assert.Equal(HostTakenOutResult.Removed, await site.Link.ReportTakenOutAsync(W1, Token));
        await site.SettleAsync(Token);

        Assert.Empty(site.Dispatching.Canceled); // 画面の「取り除いた」と同じ：積んだあとの搬送は取りやめない
        Assert.Equal(Moved(HostWorkPlace.Agv, HostWorkPlace.Outside), site.Delivered[^1]);
        Assert.Single(site.Link.Transports());
    }

    [Fact]
    public async Task 受け渡しで約束と違うIDが届いたら照合の結果と所在不明を報告する()
    {
        using var site = await AcceptedAsync();
        var number = site.Ledger.Works().Single().Number;
        await site.PublishAsync(new TransferPermissionRequested(site.Metadata(T1), T1, HostLinkTransports.WorkRequester, [number.CargoRef], "loader:LD0001", TransferSide.Load), Token);

        Assert.Equal(WorkTransferReportResult.IdMismatched, await site.Transfers.ReportTransferCompletedAsync(T1, new WorkId("W-X"), Token));
        await site.SettleAsync(Token);

        Assert.Contains(new HostIdMismatchReport(C1, W1, new WorkId("W-X")), site.Delivered);
        Assert.Contains(Moved(AtLoader, HostWorkPlace.Unknown), site.Delivered);
        Assert.Equal([new HostWorkLocation(W1, HostWorkPlace.Unknown)], site.Link.WorkLocations());
    }

    [Fact]
    public async Task 受け渡しが終わらないことと許可を出さなかったことを警報として報告する()
    {
        using var site = await AcceptedAsync();

        await site.PublishAsync(new TransferOverdue(site.Metadata(T1), T1, HostLinkTransports.WorkRequester, Agv1, "loader:LD0001", TransferSide.Load, TimeSpan.FromMinutes(5)), Token);
        // 降ろす許可を頼まれたが、ワークは AGV の中にない（記録と合わない）
        var number = site.Ledger.Works().Single().Number;
        await site.PublishAsync(new TransferPermissionRequested(site.Metadata(T1), T1, HostLinkTransports.WorkRequester, [number.CargoRef], "device:FR0001", TransferSide.Unload), Token);

        var alarms = site.Delivered.OfType<HostAlarmReport>().ToArray();
        Assert.Equal([HostAlarm.TransferOverdue, HostAlarm.TransferNotGranted], alarms.Select(a => a.Alarm));
        Assert.Contains("C-1", alarms[0].Detail, StringComparison.Ordinal);
        Assert.Contains("LD0001", alarms[0].Detail, StringComparison.Ordinal);
        Assert.Contains("300", alarms[0].Detail, StringComparison.Ordinal);
        Assert.Contains("W-1", alarms[1].Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AGVの異常と緊急停止と通信が切れているおそれを警報として報告し消えたことは報告しない()
    {
        using var site = await HostLinkSite.CreateAsync(Token); // 上位の頼みの搬送がなくても、AGV の警報は報告する
        EventMetadata Meta() => EventMetadata.CreateRoot("agv:AG0001", site.Time);
        var lastContact = new DateTimeOffset(2026, 12, 14, 8, 57, 0, TimeSpan.Zero);

        var faulted = new AgvFaulted(Meta(), Agv1);
        await site.PublishAsync(faulted, Token);
        await site.PublishAsync(faulted, Token); // 同じイベントが、もう一度届いた
        await site.PublishAsync(new AgvStopped(Meta(), Agv1), Token);
        await site.PublishAsync(new AgvContactLost(Meta(), Agv1, lastContact), Token);

        // 消えたこと（位置リセットが済んだ、アラームクリアが済んだ、また通信が来た）は、報告しない（今の様子は、AGV の一覧の問い合わせで答える）
        await site.PublishAsync(new AgvPositionResetCompleted(Meta(), Agv1), Token);
        await site.PublishAsync(new AgvResumed(Meta(), Agv1), Token);
        await site.PublishAsync(new AgvContactRestored(Meta(), Agv1), Token);

        var alarms = Assert.IsType<HostAlarmReport[]>(site.Delivered.Select(r => (HostAlarmReport)r).ToArray());
        Assert.Equal([HostAlarm.AgvError, HostAlarm.AgvEmergencyStopped, HostAlarm.AgvContactLost], alarms.Select(a => a.Alarm));
        Assert.All(alarms, a => Assert.Contains("AG0001", a.Detail, StringComparison.Ordinal));
        Assert.Contains("2026-12-14 08:57:00", alarms[2].Detail, StringComparison.Ordinal); // 最後に通信が来た時刻（UTC）
    }

    [Fact]
    public async Task AGVの一覧の問い合わせには交通整理が持つAGVの位置と様子をIDの順のまま答える()
    {
        using var site = await HostLinkSite.CreateAsync(Token);
        var agv2 = new AgvSerialNumber("AG0002");
        site.Agvs.Views.Add(new AgvView(Agv1, AgvPosition.At(new PanelId("P1"), new Heading(90)), AgvState.Moving, CarrierRaised: true, CumulativeDistanceMm: 1200)
        {
            Battery = BatteryLevel.Of(80),
            Charging = AgvChargingStatus.NotCharging,
        });
        site.Agvs.Views.Add(new AgvView(agv2, AgvPosition.Unknown, AgvState.Error, CarrierRaised: true, CumulativeDistanceMm: 0, ControlStatus.Locked) { ContactMaybeLost = true });

        Assert.Equal(
            [
                new HostAgvStatus(Agv1, AgvPosition.At(new PanelId("P1"), new Heading(90)), AgvState.Moving, ControlStatus.Auto, BatteryLevel.Of(80), AgvChargingStatus.NotCharging, ContactMaybeLost: false),
                new HostAgvStatus(agv2, AgvPosition.Unknown, AgvState.Error, ControlStatus.Locked, BatteryLevel.NotReported, AgvChargingStatus.Unknown, ContactMaybeLost: true),
            ],
            site.Link.Agvs());
    }

    [Fact]
    public async Task 配車に頼めなければ失敗を伝え覚えず作った記録は残して報告する()
    {
        using var site = await HostLinkSite.CreateAsync(Token);
        site.Dispatching.FailRequests = true;

        await Assert.ThrowsAsync<IOException>(() => site.Link.RequestTransportAsync(FromLoader(C1), Token));
        await site.SettleAsync(Token);

        Assert.Empty(site.Commands.Saved);
        Assert.Empty(site.Link.Transports());
        Assert.Equal([Moved(HostWorkPlace.Outside, AtLoader)], site.Delivered); // ワークは、上位が言うとおりローダーにあるものとして記録した

        // 上位が同じコマンド ID で送り直したら、あらためて受ける
        site.Dispatching.FailRequests = false;
        Assert.IsType<HostRequestAccepted>(await site.Link.RequestTransportAsync(FromLoader(C1), Token));
    }

    [Fact]
    public async Task 受けた頼みを残せなければ頼んだ搬送を取りやめて失敗を伝える()
    {
        using var site = await HostLinkSite.CreateAsync(Token);
        site.Commands.FailSaves = true;

        await Assert.ThrowsAsync<IOException>(() => site.Link.RequestTransportAsync(FromLoader(C1), Token));
        await site.SettleAsync(Token);

        Assert.Equal([T1], site.Dispatching.Canceled);
        Assert.Empty(site.Link.Transports());
        Assert.DoesNotContain(site.Delivered, r => r is HostTransportProgressReport);
    }

    [Fact]
    public async Task 再起動したら残っていた頼みは中断したと報告して終わりにし同じコマンドIDには前の答えを返す()
    {
        var first = await AcceptedAsync();
        first.Dispose();

        using var site = await HostLinkSite.RestartAsync(first, Token);
        await site.SettleAsync(Token);

        Assert.Equal(Progress(C1, HostTransportProgress.Interrupted), site.Delivered[^1]);
        Assert.Equal(3, site.Sink.Received[^1].Sequence); // 連番は続きから
        Assert.Empty(site.Link.Transports()); // 配車の搬送は、再起動で残らない
        Assert.Equal(new HostRequestAccepted(HostWaitingReason.NotWaiting), await site.Link.RequestTransportAsync(FromLoader(C1), Token));
        Assert.Empty(site.Dispatching.Orders); // 2度運ばない
        Assert.IsType<HostRequestAccepted>(await site.Link.RequestTransportAsync(FromLoader(C2), Token)); // 別の頼みなら、運ぶ

        // もう一度再起動しても、終わりにした頼みは報告し直さない
        site.Dispose();
        using var again = await HostLinkSite.RestartAsync(site, Token);
        await again.SettleAsync(Token);
        Assert.Single(again.Delivered, Progress(C1, HostTransportProgress.Interrupted));
    }

    [Fact]
    public async Task 終わった頼みの覚えは終わってから30日で消し同じコマンドIDは新しい頼みとして受ける()
    {
        var first = await AcceptedAsync();
        first.Dispose();
        using var site = await HostLinkSite.RestartAsync(first, Token); // C-1 は中断で終わる（終わった時刻は、再起動した時刻）
        await site.SettleAsync(Token);

        site.Time.Advance(HostProgressRules.EndedRetention - TimeSpan.FromSeconds(1));
        Assert.Equal(new HostRequestAccepted(HostWaitingReason.NotWaiting), await site.Link.RequestTransportAsync(FromLoader(C1), Token));
        Assert.Empty(site.Dispatching.Orders); // まだ覚えている：前の答えを返し、運ばない

        site.Time.Advance(TimeSpan.FromSeconds(1)); // ちょうど 30日
        Assert.IsType<HostRequestAccepted>(await site.Link.RequestTransportAsync(FromLoader(C1), Token));
        Assert.Single(site.Dispatching.Orders); // 消したので、新しい頼みとして運ぶ
        Assert.Equal(site.Time.GetUtcNow(), site.Commands.Saved[C1].AcceptedAt);
    }

    [Fact]
    public async Task 終わってから30日たった頼みの覚えはほかの頼みを受けるときにも起動のときにも消し終わっていない頼みは消さない()
    {
        var first = await AcceptedAsync();
        first.Dispose();
        using var site = await HostLinkSite.RestartAsync(first, Token); // C-1 は終わり
        await site.SettleAsync(Token);
        Assert.IsType<HostRequestAccepted>(await site.Link.RequestTransportAsync(FromLoader(C2), Token)); // C-2 は終わっていない

        site.Time.Advance(HostProgressRules.EndedRetention);
        await site.Link.RequestTransportAsync(FromLoader(new HostCommandId("C-3")), Token); // 同じワークを運んでいるので断られるが、覚えは片付ける

        Assert.Equal([C2], site.Commands.Saved.Keys);
    }

    [Fact]
    public async Task 起動のときに終わってから30日たった頼みの覚えを消す()
    {
        var first = await AcceptedAsync();
        first.Dispose();
        var second = await HostLinkSite.RestartAsync(first, Token); // C-1 は終わり
        await second.SettleAsync(Token);
        second.Time.Advance(HostProgressRules.EndedRetention);
        second.Dispose();

        using var site = await HostLinkSite.RestartAsync(second, Token);

        Assert.Empty(site.Commands.Saved);
    }

    [Fact]
    public async Task キャリアの種類を決めていなければ断る()
    {
        using var site = await HostLinkSite.CreateAsync(Token, carriers: false);

        Assert.Equal(new HostRequestRefused(HostRequestRefusal.CarrierNotDecided), await site.Link.RequestTransportAsync(FromLoader(C1), Token));
        Assert.Empty(site.Ledger.Works());
    }
}
