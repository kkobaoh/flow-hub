using FlowHub.BuildingBlocks;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment;
using FlowHub.Equipment.Contracts;
using FlowHub.Map.Contracts;
using FlowHub.Traffic.Contracts;
using FlowHub.Works.Application;
using FlowHub.Works.Contracts;
using FlowHub.Works.Domain;
using Microsoft.Extensions.Time.Testing;

namespace FlowHub.Works.Tests;

/// <summary>
/// ワークの受け渡しのテスト。許可にはワークの ID と向きを付け、完了で所在を変える（積んだら AGV の中、装置で降ろしたら加工中、ローダーで降ろしたら出庫した）。
/// 降ろしたら、予約した「受け入れできる」の知らせを使い切る。記録と合わないときは、推測で直さず所在不明にする。
/// </summary>
public class WorkTransferTests
{
    private static readonly LoaderSerialNumber Ld1 = new("LD0001");
    private static readonly DeviceSerialNumber Fr1 = new("FR0001"); // そのまま → フレーム
    private static readonly DeviceSerialNumber Dc1 = new("DC0001"); // フレーム → フレーム
    private static readonly WorkId W2 = new("W-2"); // ローダーの上（最初の工程 FR0001 へ運ぶ）
    private static readonly WorkId W3 = new("W-3"); // DC0001 で最後の工程が終わった（ローダーへ出庫する）
    private static readonly TransportId T1 = new(1);
    private static readonly TransportId T7 = new(7);
    private static readonly DateTimeOffset Start = new(2026, 12, 9, 9, 0, 0, TimeSpan.Zero);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>
    /// 出した許可と加工のリクエストを覚える。<see cref="Fail"/> なら許可を送れない。加工のリクエストには <see cref="Answer"/> を返す（null なら返事がない）。
    /// <see cref="Silent"/> なら、相手が返事をしない（呼んだ側が時間切れで取りやめるまで、終わらない）。
    /// </summary>
    private sealed class FakeGateway : ITransferDesk, IWorkProcessingGateway
    {
        public bool Fail { get; set; }

        public bool Silent { get; set; }

        public List<string> Grants { get; } = [];

        public List<string> ProcessingRequests { get; } = [];

        public ProcessingAnswer? Answer { get; set; } = ProcessingAnswer.Accepted;

        public async Task<ProcessingAnswer> RequestProcessingAsync(DeviceSerialNumber device, WorkId work, DeviceDataName deviceData, CancellationToken cancellationToken)
        {
            ProcessingRequests.Add($"{device} {work} {deviceData.Value}");
            if (Silent)
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }

            return Answer ?? throw new TimeoutException("返事がありません。");
        }

        public Task GrantAsync(string requester, TransferPartner partner, TransportId transport, TransferSide side, TransferContents contents, CancellationToken cancellationToken)
        {
            Assert.Equal(WorkTransportRequests.Requester, requester);
            var to = partner switch
            {
                DeviceTransferPartner { SerialNumber: var device } => device.Value,
                LoaderTransferPartner { SerialNumber: var loader } => loader.Value,
                _ => throw new ArgumentOutOfRangeException(nameof(partner)),
            };
            return Silent
                ? Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken)
                : Record($"{to} #{transport} {side} {((WorkTransferContents)contents).Work}");
        }

        public Task<TransferReportResult> ReportTransferCompletedAsync(TransportId transport, TransferSide side, TransferredItems transferred, CancellationToken cancellationToken) =>
            throw new NotSupportedException("テストは、完了をワークの受け渡しに直接渡します。");

        private Task Record(string grant)
        {
            if (Fail)
            {
                throw new IOException("送れません。");
            }

            Grants.Add(grant);
            return Task.CompletedTask;
        }
    }

    /// <summary>受け渡しの完了を受けた搬送を覚える配車。</summary>
    private sealed class FakeDispatching : IDispatchingService
    {
        public List<TransportId> Completed { get; } = [];

        /// <summary>完了を受けたときに、あわせて行うこと（ワークの所在を書いたあと、加工をリクエストする前に起きることを作る）。</summary>
        public Func<Task>? OnCompleted { get; set; }

        public bool IsRunning => true;

        public async Task<TransferCompletionResult> ReportTransferCompletedAsync(TransportId id, CancellationToken cancellationToken)
        {
            Completed.Add(id);
            if (OnCompleted is { } onCompleted)
            {
                await onCompleted();
            }

            return TransferCompletionResult.Accepted;
        }

        public Task<TransportId> RequestTransportAsync(TransportOrder order, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<AgvTransportRequestResult> RequestTransportFromAgvAsync(AgvTransportOrder order, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<bool> CancelTransportAsync(TransportId id, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<TransportCancelResult> CancelAsync(TransportId id, CancellationToken cancellationToken) => throw new NotSupportedException();

        public TransferReadiness TransferReadinessOf(TransportId id) => throw new NotSupportedException();

        public Task<TravelDistance> EstimateDistanceAsync(DistanceStart from, PanelId destination, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed record Fixture(WorkTransferService Transfers, WorkLedger Ledger, RememberingRepository Repository, FakeGateway Gateway, FakeDispatching Dispatching, RecordingPublisher Events, IWorkSettings Settings, FakeTimeProvider Time);

    /// <summary>
    /// W-2（ローダー LD0001 の上）は FR0001 の知らせを、W-3（DC0001 で最後の工程が終わった）は LD0001 の「出庫を受け入れできる」を予約してある。
    /// </summary>
    private static async Task<Fixture> SetupAsync()
    {
        var time = new FakeTimeProvider(Start);
        var site = await WorkSite.StandardAsync(Token);
        var events = new RecordingPublisher();
        var (ledger, repository) = await site.OpenLedgerAsync(
            [
                new WorkRecord(TestWorkNumbers.Of(W2), W2, WorkForm.Bare, new OnLoader(Ld1), WorkEntrySource.Loader(Ld1), Start, Start, WorkSite.Stage(0)),
                new WorkRecord(TestWorkNumbers.Of(W3), W3, WorkForm.Framed, new OnDevice(Dc1, DeviceWorkPhase.Finished), WorkEntrySource.Loader(Ld1), Start, Start, WorkSite.Stage(2)),
            ],
            events,
            time,
            Token);
        await ledger.ReportDeviceAcceptingAsync(Fr1, Token);
        await ledger.ReportLoaderAcceptingAsync(Ld1, Token);
        Assert.Equal(ReservationResult.Reserved, await ledger.ReserveAsync(TestWorkNumbers.Of(W2), WorkAcceptor.Device(Fr1), Token));
        Assert.Equal(ReservationResult.Reserved, await ledger.ReserveAsync(TestWorkNumbers.Of(W3), WorkAcceptor.Loader(Ld1), Token));
        var gateway = new FakeGateway();
        var dispatching = new FakeDispatching();
        var transfers = InMemoryWorks.CreateTransfers(ledger, gateway, gateway, dispatching, events, time);
        return new Fixture(transfers, ledger, repository, gateway, dispatching, events, site.Settings, time);
    }

    /// <summary>配車の「許可がほしい」。運ぶものは、ワークの ID で渡し、運ぶものの参照（ワークの変わらない内部の番号）にして頼む。</summary>
    private static TransferPermissionRequested Permission(TransportId transport, string endpoint, TransferSide side, params string[] cargo) =>
        new(
            EventMetadata.Start($"transport:{transport}", new FakeTimeProvider(Start)),
            transport,
            WorkTransportRequests.Requester,
            [.. (cargo.Length == 0 ? ["W-2"] : cargo).Select(id => TestWorkNumbers.Of(new WorkId(id)).CargoRef)],
            endpoint,
            side);

    private static TransportCanceled Canceled(TransportId transport, bool loaded, bool cargoLost) =>
        new(EventMetadata.Start($"transport:{transport}", new FakeTimeProvider(Start)), transport, WorkTransportRequests.Requester, new AgvSerialNumber("AG0001"), loaded, cargoLost);

    private static WorkRecord Work(Fixture f, WorkId id) => f.Ledger.Works().Single(w => w.Id == id);

    [Fact]
    public async Task 積む許可をワークのIDつきでローダーに出し完了でAGVの中にして配車に伝える()
    {
        var f = await SetupAsync();

        await f.Transfers.OnTransferPermissionRequestedAsync(Permission(T1, "loader:LD0001", TransferSide.Load), Token);
        var result = await f.Transfers.ReportTransferCompletedAsync(T1, W2, Token);

        Assert.Equal(["LD0001 #1 Load W-2"], f.Gateway.Grants);
        Assert.Equal(WorkTransferReportResult.Recorded, result);
        Assert.Equal(new InAgv(T1), Work(f, W2).Location);
        Assert.Equal([T1], f.Dispatching.Completed);
        Assert.Contains(new WorkReservation(W2, WorkAcceptor.Device(Fr1)), f.Ledger.Reservations()); // 届けるまで、予約は残す
    }

    [Fact]
    public async Task 受け渡しの窓口から届いた完了のうちワークの管理が許可を出したものだけを扱う()
    {
        var f = await SetupAsync();
        var subscriptions = new EventSubscriptions();
        WorksSubscriptions.Register(subscriptions, f.Transfers);
        var bus = new InProcessEventBus(subscriptions);
        await f.Transfers.OnTransferPermissionRequestedAsync(Permission(T1, "loader:LD0001", TransferSide.Load), Token);
        TransferReported Reported(string requester) =>
            new(EventMetadata.Start("transport:1", f.Time), T1, requester, TransferPartner.Loader(Ld1), TransferSide.Load, new WorkTransferred(W2));

        await bus.PublishAsync(Reported("consumables"), Token);
        await bus.FlushAsync(Token);
        Assert.Equal(new OnLoader(Ld1), Work(f, W2).Location);

        await bus.PublishAsync(Reported(WorkTransportRequests.Requester), Token);
        await bus.FlushAsync(Token);
        Assert.Equal(new InAgv(T1), Work(f, W2).Location);
        Assert.Contains(typeof(TransferReported), subscriptions.SubscribedEventTypes);
    }

    [Fact]
    public async Task 受け渡しの窓口が同じ完了を届け直しても重なりとして捨て降ろしの許可のあとでも降ろしの完了としない()
    {
        var f = await SetupAsync();
        var subscriptions = new EventSubscriptions();
        WorksSubscriptions.Register(subscriptions, f.Transfers);
        var bus = new InProcessEventBus(subscriptions);
        TransferReported Reported(TransferSide side) =>
            new(EventMetadata.Start("transport:1", f.Time), T1, WorkTransportRequests.Requester, TransferPartner.Loader(Ld1), side, new WorkTransferred(W2));
        await f.Transfers.OnTransferPermissionRequestedAsync(Permission(T1, "loader:LD0001", TransferSide.Load), Token);
        await bus.PublishAsync(Reported(TransferSide.Load), Token);
        await bus.PublishAsync(Reported(TransferSide.Load), Token); // 届け直し
        await bus.FlushAsync(Token);
        Assert.Equal(new InAgv(T1), Work(f, W2).Location);
        await f.Transfers.OnTransferPermissionRequestedAsync(Permission(T1, "device:FR0001", TransferSide.Unload), Token);

        await bus.PublishAsync(Reported(TransferSide.Load), Token); // 降ろしの許可のあとに、積み込みの完了の届け直し
        await bus.FlushAsync(Token);

        Assert.Equal(new InAgv(T1), Work(f, W2).Location); // まだ降ろしていない
        Assert.Equal([T1], f.Dispatching.Completed);
        Assert.Empty(f.Gateway.ProcessingRequests);
    }

    [Fact]
    public async Task 装置で降ろしたら加工中にして予約した知らせを使い切る()
    {
        var f = await SetupAsync();
        await f.Transfers.OnTransferPermissionRequestedAsync(Permission(T1, "loader:LD0001", TransferSide.Load), Token);
        await f.Transfers.ReportTransferCompletedAsync(T1, W2, Token);

        await f.Transfers.OnTransferPermissionRequestedAsync(Permission(T1, "device:FR0001", TransferSide.Unload), Token);
        await f.Transfers.ReportTransferCompletedAsync(T1, W2, Token);

        Assert.Equal("FR0001 #1 Unload W-2", f.Gateway.Grants[^1]);
        Assert.Equal(new OnDevice(Fr1, DeviceWorkPhase.Processing), Work(f, W2).Location);
        Assert.DoesNotContain(f.Ledger.Acceptances(), a => a.Acceptor == WorkAcceptor.Device(Fr1));
        Assert.DoesNotContain(f.Repository.Saved.Acceptances, a => a.Acceptor == WorkAcceptor.Device(Fr1));
        Assert.DoesNotContain(f.Ledger.Reservations(), r => r.Work == W2);
    }

    [Fact]
    public async Task 降ろした所在と使い切った知らせは一回の保存で書く()
    {
        var f = await SetupAsync();

        await LoadAndUnloadAtFr1Async(f);

        var batch = Assert.Single(f.Repository.Batches, b => b.OfType<LedgerWrite.DeleteAcceptance>().Any());
        Assert.Equal(
            [new LedgerWrite.SaveWork(Work(f, W2)), new LedgerWrite.DeleteAcceptance(WorkAcceptor.Device(Fr1))],
            batch);
    }

    [Fact]
    public async Task 装置で降ろし終えたらワークのIDとその工程のデバイスデータの名前で加工をリクエストする()
    {
        var f = await SetupAsync();
        await LoadAndUnloadAtFr1Async(f);

        Assert.Equal(["FR0001 W-2 d"], f.Gateway.ProcessingRequests);
        Assert.Equal(new OnDevice(Fr1, DeviceWorkPhase.Processing), Work(f, W2).Location);
        Assert.Empty(f.Events.Published.OfType<ProcessingRequestFailed>());
    }

    [Fact]
    public async Task 加工のリクエストを断られたら要確認にして知らせ出し直さない()
    {
        var f = await SetupAsync();
        f.Gateway.Answer = ProcessingAnswer.Refused("デバイスデータがありません");

        await LoadAndUnloadAtFr1Async(f);

        Assert.Single(f.Gateway.ProcessingRequests);
        Assert.Equal(new OnDevice(Fr1, DeviceWorkPhase.NeedsCheck), Work(f, W2).Location);
        var failed = Assert.Single(f.Events.Published.OfType<ProcessingRequestFailed>());
        Assert.Equal((ProcessingFailure.Refused, "デバイスデータがありません"), (failed.Failure, failed.Detail));
        Assert.Empty(Work(f, W2).NextAcceptors()); // 運ばない
    }

    [Fact]
    public async Task 降ろしたあと加工をリクエストする前にワークの記録が消えたら例外にせずリクエストを出さずに知らせる()
    {
        var f = await SetupAsync();
        await f.Transfers.OnTransferPermissionRequestedAsync(Permission(T1, "loader:LD0001", TransferSide.Load), Token);
        await f.Transfers.ReportTransferCompletedAsync(T1, W2, Token);
        await f.Transfers.OnTransferPermissionRequestedAsync(Permission(T1, "device:FR0001", TransferSide.Unload), Token);
        f.Dispatching.OnCompleted = () => f.Ledger.RemoveAsync(W2, Token); // 降ろしの所在を書いたあとに、人が記録を消した

        var result = await f.Transfers.ReportTransferCompletedAsync(T1, W2, Token);

        Assert.Equal(WorkTransferReportResult.Recorded, result);
        Assert.Empty(f.Gateway.ProcessingRequests);
        var failed = Assert.Single(f.Events.Published.OfType<ProcessingRequestFailed>());
        Assert.Equal((Fr1, W2, ProcessingFailure.WorkMissing), (failed.Device, failed.Work, failed.Failure));
    }

    [Fact]
    public async Task 加工のリクエストに返事がなければ要確認にして知らせる()
    {
        var f = await SetupAsync();
        f.Gateway.Answer = null;

        await LoadAndUnloadAtFr1Async(f);

        Assert.Equal(new OnDevice(Fr1, DeviceWorkPhase.NeedsCheck), Work(f, W2).Location);
        Assert.Equal(ProcessingFailure.NoReply, Assert.Single(f.Events.Published.OfType<ProcessingRequestFailed>()).Failure);
    }

    [Fact]
    public async Task 要確認のワークに加工のリクエストを出し直し受けたら加工中にする()
    {
        var f = await SetupAsync();
        f.Gateway.Answer = ProcessingAnswer.Refused("なし");
        await LoadAndUnloadAtFr1Async(f);

        var refusedAgain = await f.Transfers.RetryProcessingAsync(W2, Token);
        Assert.Equal(new OnDevice(Fr1, DeviceWorkPhase.NeedsCheck), Work(f, W2).Location);
        f.Gateway.Answer = null;
        var noReply = await f.Transfers.RetryProcessingAsync(W2, Token);
        f.Gateway.Answer = ProcessingAnswer.Accepted;
        var accepted = await f.Transfers.RetryProcessingAsync(W2, Token);

        Assert.Equal((ProcessingRetryResult.Refused, ProcessingRetryResult.NoReply, ProcessingRetryResult.Accepted), (refusedAgain, noReply, accepted));
        Assert.Equal(new OnDevice(Fr1, DeviceWorkPhase.Processing), Work(f, W2).Location);
        Assert.Equal(4, f.Gateway.ProcessingRequests.Count);
        Assert.Single(f.Events.Published.OfType<ProcessingRequestFailed>()); // 出し直しの結果は、画面に返す（知らせは重ねない）
        Assert.Equal(ProcessingRetryResult.NotNeedsCheck, await f.Transfers.RetryProcessingAsync(W2, Token));
        Assert.Equal(ProcessingRetryResult.WorkNotFound, await f.Transfers.RetryProcessingAsync(new WorkId("W-9"), Token));
    }

    [Fact]
    public async Task 加工のリクエストの出し直しが重なったら二回目は一回目の終わりを待って同じ結果を返しリクエストは一回だけ()
    {
        var f = await SetupAsync();
        f.Gateway.Answer = ProcessingAnswer.Refused("なし");
        await LoadAndUnloadAtFr1Async(f);
        f.Gateway.Silent = true;

        var first = f.Transfers.RetryProcessingAsync(W2, Token);
        var second = f.Transfers.RetryProcessingAsync(W2, Token);
        Assert.False(second.IsCompleted); // 一回目の終わりを待っている
        f.Time.Advance(f.Transfers.ExternalCallTimeout);

        Assert.Equal((ProcessingRetryResult.NoReply, ProcessingRetryResult.NoReply), (await first, await second));
        Assert.Equal(2, f.Gateway.ProcessingRequests.Count); // 降ろしたときの1回と、出し直しの1回
        f.Gateway.Silent = false;
        f.Gateway.Answer = ProcessingAnswer.Accepted;
        Assert.Equal(ProcessingRetryResult.Accepted, await f.Transfers.RetryProcessingAsync(W2, Token)); // 終わったあとは、また出し直せる
    }

    [Fact]
    public async Task 加工が始まっていた要確認のワークは加工中に直せる()
    {
        var f = await SetupAsync();
        f.Gateway.Answer = ProcessingAnswer.Refused("なし");
        await LoadAndUnloadAtFr1Async(f);

        var result = await f.Ledger.CorrectLocationAsync(W2, new OnDevice(Fr1, DeviceWorkPhase.Processing), 0, Token);

        Assert.Equal(LocationCorrectionResult.Corrected, result);
        Assert.Equal((new OnDevice(Fr1, DeviceWorkPhase.Processing), WorkForm.Bare), (Work(f, W2).Location, Work(f, W2).Form));
        Assert.Single(f.Gateway.ProcessingRequests); // リクエストは出さない
    }

    [Fact]
    public async Task 所在不明のワークを加工が終わったに直すと形を出す形にしレシピの続きから運ぶ()
    {
        var f = await SetupAsync();
        await f.Transfers.OnTransferPermissionRequestedAsync(Permission(T1, "loader:LD0001", TransferSide.Load), Token);
        await f.Transfers.ReportTransferCompletedAsync(T1, new WorkId("W-X"), Token); // 所在不明
        var before = f.Events.Published.OfType<WorkWaitingChanged>().Count();

        var result = await f.Ledger.CorrectLocationAsync(W2, new OnDevice(Fr1, DeviceWorkPhase.Finished), 1, Token);

        Assert.Equal(LocationCorrectionResult.Corrected, result);
        var corrected = Work(f, W2);
        Assert.Equal((new OnDevice(Fr1, DeviceWorkPhase.Finished), WorkForm.Framed, 1), (corrected.Location, corrected.Form, ((WorkDesignated)corrected.Stage).CompletedSteps));
        Assert.Equal([WorkAcceptor.Device(Dc1)], corrected.NextAcceptors());
        Assert.Equal(corrected, f.Repository.Saved.Works.Single(w => w.Id == W2));
        Assert.True(f.Events.Published.OfType<WorkWaitingChanged>().Count() > before);
    }

    [Fact]
    public async Task ローダーへ直すのはまだ工程がないかすべて終わったときだけで形はローダーの入庫か出庫する形()
    {
        var f = await SetupAsync();
        await f.Transfers.OnTransferPermissionRequestedAsync(Permission(T1, "loader:LD0001", TransferSide.Load), Token);
        await f.Transfers.ReportTransferCompletedAsync(T1, W2, Token); // AGV の中

        var middle = await f.Ledger.CorrectLocationAsync(W2, new OnLoader(Ld1), 1, Token);
        var done = await f.Ledger.CorrectLocationAsync(W2, new OnLoader(Ld1), 2, Token);

        Assert.Equal((LocationCorrectionResult.DoesNotFitRecipe, LocationCorrectionResult.Corrected), (middle, done));
        Assert.Equal((new OnLoader(Ld1), WorkForm.Framed), (Work(f, W2).Location, Work(f, W2).Form));
        Assert.Empty(Work(f, W2).NextAcceptors()); // 出庫した
        Assert.DoesNotContain(f.Ledger.Reservations(), r => r.Work == W2);
    }

    [Fact]
    public async Task 異常でないワークとレシピと合わない直し方は断る()
    {
        var f = await SetupAsync();
        await f.Transfers.OnTransferPermissionRequestedAsync(Permission(T1, "loader:LD0001", TransferSide.Load), Token);
        await f.Transfers.ReportTransferCompletedAsync(T1, W2, Token); // AGV の中

        Assert.Equal(LocationCorrectionResult.NotAbnormal, await f.Ledger.CorrectLocationAsync(W3, new OnLoader(Ld1), 2, Token));
        Assert.Equal(LocationCorrectionResult.WorkNotFound, await f.Ledger.CorrectLocationAsync(new WorkId("W-9"), new OnLoader(Ld1), 0, Token));
        Assert.Equal(LocationCorrectionResult.StepsOutOfRange, await f.Ledger.CorrectLocationAsync(W2, new OnLoader(Ld1), 3, Token));
        Assert.Equal(LocationCorrectionResult.DoesNotFitRecipe, await f.Ledger.CorrectLocationAsync(W2, new OnDevice(Dc1, DeviceWorkPhase.Processing), 0, Token));
        Assert.Equal(LocationCorrectionResult.DoesNotFitRecipe, await f.Ledger.CorrectLocationAsync(W2, new OnDevice(Fr1, DeviceWorkPhase.Finished), 0, Token));
        Assert.Equal(LocationCorrectionResult.PlaceNotConfigured, await f.Ledger.CorrectLocationAsync(W2, new OnDevice(new DeviceSerialNumber("ZZ0001"), DeviceWorkPhase.Processing), 0, Token));
        await Assert.ThrowsAsync<ArgumentException>(() => f.Ledger.CorrectLocationAsync(W2, new OnDevice(Fr1, DeviceWorkPhase.NeedsCheck), 0, Token));
        Assert.Equal(new InAgv(T1), Work(f, W2).Location);
    }

    private static async Task LoadAndUnloadAtFr1Async(Fixture f)
    {
        await f.Transfers.OnTransferPermissionRequestedAsync(Permission(T1, "loader:LD0001", TransferSide.Load), Token);
        await f.Transfers.ReportTransferCompletedAsync(T1, W2, Token);
        await f.Transfers.OnTransferPermissionRequestedAsync(Permission(T1, "device:FR0001", TransferSide.Unload), Token);
        await f.Transfers.ReportTransferCompletedAsync(T1, W2, Token);
    }

    [Fact]
    public async Task ローダーから取り出されたらワークを外して知らせローダーの上にないワークは外さず知らせる()
    {
        var f = await SetupAsync();

        var notOnLoader = await f.Ledger.ReportTakenOutAsync(Ld1, W3, Token); // W-3 は DC0001 の上
        var taken = await f.Ledger.ReportTakenOutAsync(Ld1, W2, Token);
        var again = await f.Ledger.ReportTakenOutAsync(Ld1, W2, Token);

        Assert.Equal((TakenOutResult.WorkNotOnLoader, TakenOutResult.Removed, TakenOutResult.WorkNotFound), (notOnLoader, taken, again));
        Assert.DoesNotContain(f.Ledger.Works(), w => w.Id == W2);
        Assert.DoesNotContain(f.Ledger.Reservations(), r => r.Work == W2); // 予約も解き、知らせはほかのワークが使える
        var removed = Assert.Single(f.Events.Published.OfType<WorkRemoved>());
        Assert.Equal((W2, (WorkLocation)new OnLoader(Ld1), WorkRemovalCause.TakenOut), (removed.Work, removed.LastLocation, removed.Cause));
        Assert.Equal(W3, Assert.Single(f.Events.Published.OfType<TakenOutMismatched>()).Work);
    }

    [Fact]
    public async Task 人が取り除いたワークも外す前の所在を添えて知らせる()
    {
        var f = await SetupAsync();

        await f.Ledger.RemoveAsync(W3, Token);

        var removed = Assert.Single(f.Events.Published.OfType<WorkRemoved>());
        Assert.Equal((W3, WorkRemovalCause.RemovedByUser), (removed.Work, removed.Cause));
    }

    [Fact]
    public async Task 持てる数の空きがないのに受け入れできるが届いたら覚えて食い違いを知らせる()
    {
        var f = await SetupAsync();

        // DC0001（持てる数 1）には W-3 がある
        Assert.Equal(SignalResult.Recorded, await f.Ledger.ReportDeviceAcceptingAsync(Dc1, Token));

        var over = Assert.Single(f.Events.Published.OfType<DeviceAcceptanceOverCapacity>());
        Assert.Equal((Dc1, 1, 1), (over.Device, over.Held, over.Capacity));
        Assert.Contains(f.Ledger.Acceptances(), a => a.Acceptor == WorkAcceptor.Device(Dc1));
    }

    [Fact]
    public async Task ローダーで降ろしたら出庫したにして出庫を受け入れできるの知らせを使い切る()
    {
        var f = await SetupAsync();
        await f.Transfers.OnTransferPermissionRequestedAsync(Permission(T7, "device:DC0001", TransferSide.Load, "W-3"), Token);
        await f.Transfers.ReportTransferCompletedAsync(T7, W3, Token);

        await f.Transfers.OnTransferPermissionRequestedAsync(Permission(T7, "loader:LD0001", TransferSide.Unload, "W-3"), Token);
        await f.Transfers.ReportTransferCompletedAsync(T7, W3, Token);

        var shipped = Work(f, W3);
        Assert.Equal(new OnLoader(Ld1), shipped.Location);
        Assert.Empty(shipped.NextAcceptors()); // 出庫した（取り出されるのを待つ）
        Assert.DoesNotContain(f.Ledger.Acceptances(), a => a.Acceptor == WorkAcceptor.Loader(Ld1));
    }

    [Fact]
    public async Task 記録と合わない許可は出さずわけを知らせる()
    {
        var f = await SetupAsync();

        await f.Transfers.OnTransferPermissionRequestedAsync(Permission(T1, "device:FR0001", TransferSide.Load), Token); // W-2 はローダーの上
        await f.Transfers.OnTransferPermissionRequestedAsync(Permission(T1, "loader:LD0001", TransferSide.Unload), Token); // W-2 は AGV の中でない
        await f.Transfers.OnTransferPermissionRequestedAsync(Permission(T1, "loader:LD0001", TransferSide.Load, "W-9"), Token);
        await f.Transfers.OnTransferPermissionRequestedAsync(Permission(T1, "loader:LD0001", TransferSide.Load, "W-2", "W-3"), Token);
        await f.Transfers.OnTransferPermissionRequestedAsync(Permission(T1, "station:ST0001", TransferSide.Load), Token);

        Assert.Empty(f.Gateway.Grants);
        Assert.Equal(
            [WorkTransferRefusal.WorkNotThere, WorkTransferRefusal.WorkNotThere, WorkTransferRefusal.WorkNotFound, WorkTransferRefusal.RequestUnreadable, WorkTransferRefusal.RequestUnreadable],
            f.Events.Published.OfType<WorkTransferNotGranted>().Select(e => e.Reason));
    }

    [Fact]
    public async Task 記録から外したワークの許可を頼まれたら外したときのIDに記録から外したを添えて知らせる()
    {
        var f = await SetupAsync();
        await f.Ledger.RemoveAsync(W2, Token);

        await f.Transfers.OnTransferPermissionRequestedAsync(Permission(T1, "loader:LD0001", TransferSide.Load), Token);

        var notGranted = Assert.Single(f.Events.Published.OfType<WorkTransferNotGranted>());
        Assert.Equal((WorkTransferRefusal.WorkNotFound, "W-2（記録から外した）"), (notGranted.Reason, notGranted.Cargo));
        Assert.Equal(W2, f.Ledger.RemovedWorks()[TestWorkNumbers.Of(W2)]);
    }

    [Fact]
    public async Task ほかの要求元の許可は扱わない()
    {
        var f = await SetupAsync();

        await f.Transfers.OnTransferPermissionRequestedAsync(Permission(T1, "loader:LD0001", TransferSide.Load) with { Requester = "consumables" }, Token);

        Assert.Empty(f.Gateway.Grants);
        Assert.Empty(f.Events.Published.OfType<WorkTransferNotGranted>());
    }

    [Fact]
    public async Task 同じ搬送に許可を2回出さず重なった完了は何もしない()
    {
        var f = await SetupAsync();

        await f.Transfers.OnTransferPermissionRequestedAsync(Permission(T1, "loader:LD0001", TransferSide.Load), Token);
        await f.Transfers.OnTransferPermissionRequestedAsync(Permission(T1, "loader:LD0001", TransferSide.Load), Token);
        await f.Transfers.ReportTransferCompletedAsync(T1, W2, Token);
        var again = await f.Transfers.ReportTransferCompletedAsync(T1, W2, Token);
        var unknown = await f.Transfers.ReportTransferCompletedAsync(T7, W2, Token);

        Assert.Single(f.Gateway.Grants);
        var repeated = Assert.Single(f.Events.Published.OfType<WorkTransferPermissionRepeated>()); // 2回目の頼みは、画面とログに1回知らせる
        Assert.Equal((T1, W2, "loader:LD0001"), (repeated.Transport, repeated.Work, repeated.Endpoint));
        Assert.Equal(WorkTransferReportResult.AlreadyReported, again);
        Assert.Equal(WorkTransferReportResult.NotGranted, unknown);
        Assert.Equal([T1], f.Dispatching.Completed);
    }

    [Fact]
    public async Task 完了の所在を残せなければ失敗を返し配車に伝えず同じ完了がもう一度届いたらはじめから扱う()
    {
        var f = await SetupAsync();
        await f.Transfers.OnTransferPermissionRequestedAsync(Permission(T1, "loader:LD0001", TransferSide.Load), Token);
        f.Repository.FailSaves = true;

        await Assert.ThrowsAsync<IOException>(() => f.Transfers.ReportTransferCompletedAsync(T1, W2, Token));

        Assert.Equal(new OnLoader(Ld1), Work(f, W2).Location);
        Assert.Empty(f.Dispatching.Completed);

        f.Repository.FailSaves = false;
        var again = await f.Transfers.ReportTransferCompletedAsync(T1, W2, Token);

        Assert.Equal(WorkTransferReportResult.Recorded, again);
        Assert.Equal(new InAgv(T1), Work(f, W2).Location);
        Assert.Equal([T1], f.Dispatching.Completed);
        Assert.Single(f.Gateway.Grants); // 許可は出したまま（出し直さない）
    }

    [Fact]
    public async Task 約束と違うIDの所在不明を残せなければ同じ完了がもう一度届いたらはじめから扱う()
    {
        var f = await SetupAsync();
        await f.Transfers.OnTransferPermissionRequestedAsync(Permission(T1, "loader:LD0001", TransferSide.Load), Token);
        f.Repository.FailSaves = true;

        await Assert.ThrowsAsync<IOException>(() => f.Transfers.ReportTransferCompletedAsync(T1, new WorkId("W-X"), Token));

        Assert.Empty(f.Events.Published.OfType<WorkTransferMismatched>());
        f.Repository.FailSaves = false;
        Assert.Equal(WorkTransferReportResult.IdMismatched, await f.Transfers.ReportTransferCompletedAsync(T1, new WorkId("W-X"), Token));
        Assert.Equal(new WorkLocationUnknown(WorkLostReason.IdMismatch), Work(f, W2).Location);
        Assert.Single(f.Events.Published.OfType<WorkTransferMismatched>());
    }

    [Fact]
    public async Task 約束と違うIDが届いたら約束したワークを所在不明にして予約を解き配車には伝えて知らせる()
    {
        var f = await SetupAsync();
        await f.Transfers.OnTransferPermissionRequestedAsync(Permission(T1, "loader:LD0001", TransferSide.Load), Token);

        var result = await f.Transfers.ReportTransferCompletedAsync(T1, new WorkId("W-X"), Token);

        Assert.Equal(WorkTransferReportResult.IdMismatched, result);
        Assert.Equal(new WorkLocationUnknown(WorkLostReason.IdMismatch), Work(f, W2).Location);
        Assert.Empty(Work(f, W2).NextAcceptors()); // 運ばない
        Assert.DoesNotContain(f.Ledger.Reservations(), r => r.Work == W2);
        Assert.Contains(f.Ledger.Acceptances(), a => a.Acceptor == WorkAcceptor.Device(Fr1)); // 知らせは、ほかのワークが使える
        Assert.Equal([T1], f.Dispatching.Completed);
        var mismatch = Assert.Single(f.Events.Published.OfType<WorkTransferMismatched>());
        Assert.Equal((W2, new WorkId("W-X")), (mismatch.Expected, mismatch.Reported));
    }

    [Fact]
    public async Task 受け渡しの途中で取りやめたら所在不明にし積んだあとの取りやめはAGVの中のまま()
    {
        var f = await SetupAsync();
        await f.Transfers.OnTransferPermissionRequestedAsync(Permission(T1, "loader:LD0001", TransferSide.Load), Token);
        await f.Transfers.OnTransferPermissionRequestedAsync(Permission(T7, "device:DC0001", TransferSide.Load, "W-3"), Token);
        await f.Transfers.ReportTransferCompletedAsync(T7, W3, Token);

        await f.Transfers.OnTransportCanceledAsync(Canceled(T1, loaded: false, cargoLost: true), Token);
        await f.Transfers.OnTransportCanceledAsync(Canceled(T7, loaded: true, cargoLost: false), Token);

        Assert.Equal(new WorkLocationUnknown(WorkLostReason.TransferInterrupted), Work(f, W2).Location);
        Assert.Equal(WorkLostReason.TransferInterrupted, Assert.Single(f.Events.Published.OfType<WorkLost>()).Reason);
        Assert.Equal(new InAgv(T7), Work(f, W3).Location);
    }

    [Fact]
    public async Task 所在不明にしたことは取りやめが重なっても一回だけ搬送の流れで知らせ約束と違うIDでは食い違いだけを知らせる()
    {
        var f = await SetupAsync();
        await f.Transfers.OnTransferPermissionRequestedAsync(Permission(T1, "loader:LD0001", TransferSide.Load), Token);
        await f.Transfers.OnTransferPermissionRequestedAsync(Permission(T7, "device:DC0001", TransferSide.Load, "W-3"), Token);

        await f.Transfers.OnTransportCanceledAsync(Canceled(T1, loaded: false, cargoLost: true), Token);
        await f.Transfers.OnTransportCanceledAsync(Canceled(T1, loaded: false, cargoLost: true), Token);
        await f.Transfers.ReportTransferCompletedAsync(T7, new WorkId("W-X"), Token);

        var lost = Assert.Single(f.Events.Published.OfType<WorkLost>());
        Assert.Equal((W2, WorkLostReason.TransferInterrupted, "transport:1"), (lost.Work, lost.Reason, lost.Metadata.CorrelationId));
        Assert.Equal(W3, Assert.Single(f.Events.Published.OfType<WorkTransferMismatched>()).Expected);
        Assert.Equal(new WorkLocationUnknown(WorkLostReason.IdMismatch), Work(f, W3).Location);
    }

    [Fact]
    public async Task 許可を送れなかったら知らせて送り直さず届いた完了はそのまま扱う()
    {
        var f = await SetupAsync();
        f.Gateway.Fail = true;

        await f.Transfers.OnTransferPermissionRequestedAsync(Permission(T1, "loader:LD0001", TransferSide.Load), Token);
        await f.Transfers.OnTransferPermissionRequestedAsync(Permission(T1, "loader:LD0001", TransferSide.Load), Token);

        Assert.Single(f.Events.Published.OfType<WorkTransferGrantFailed>());
        Assert.Equal(WorkTransferReportResult.Recorded, await f.Transfers.ReportTransferCompletedAsync(T1, W2, Token));
    }

    [Fact]
    public async Task 許可を送ったまま相手が返事をしなければ待つ時間が過ぎたところで知らせて送り直さない()
    {
        var f = await SetupAsync();
        f.Gateway.Silent = true;

        var granting = f.Transfers.OnTransferPermissionRequestedAsync(Permission(T1, "loader:LD0001", TransferSide.Load), Token);
        f.Time.Advance(f.Transfers.ExternalCallTimeout - TimeSpan.FromSeconds(1));
        Assert.False(granting.IsCompleted); // まだ待っている
        Assert.Empty(f.Events.Published.OfType<WorkTransferGrantFailed>());

        f.Time.Advance(TimeSpan.FromSeconds(1));
        await granting;

        var failed = Assert.Single(f.Events.Published.OfType<WorkTransferGrantFailed>());
        Assert.Equal((T1, W2), (failed.Transport, failed.Work));
        f.Gateway.Silent = false;
        await f.Transfers.OnTransferPermissionRequestedAsync(Permission(T1, "loader:LD0001", TransferSide.Load), Token);
        Assert.Empty(f.Gateway.Grants); // 送り直さない
        Assert.Equal(WorkTransferReportResult.Recorded, await f.Transfers.ReportTransferCompletedAsync(T1, W2, Token)); // 届いた完了は、そのまま扱う
    }

    [Fact]
    public async Task 加工のリクエストを出したまま装置が返事をしなければ待つ時間が過ぎたところで要確認にして知らせる()
    {
        var f = await SetupAsync();
        await f.Transfers.OnTransferPermissionRequestedAsync(Permission(T1, "loader:LD0001", TransferSide.Load), Token);
        await f.Transfers.ReportTransferCompletedAsync(T1, W2, Token);
        await f.Transfers.OnTransferPermissionRequestedAsync(Permission(T1, "device:FR0001", TransferSide.Unload), Token);
        f.Gateway.Silent = true;

        var reporting = f.Transfers.ReportTransferCompletedAsync(T1, W2, Token);
        f.Time.Advance(f.Transfers.ExternalCallTimeout - TimeSpan.FromSeconds(1));
        Assert.False(reporting.IsCompleted); // まだ待っている
        Assert.Equal(new OnDevice(Fr1, DeviceWorkPhase.Processing), Work(f, W2).Location);

        f.Time.Advance(TimeSpan.FromSeconds(1));

        Assert.Equal(WorkTransferReportResult.Recorded, await reporting);
        Assert.Single(f.Gateway.ProcessingRequests); // 出し直さない
        Assert.Equal(new OnDevice(Fr1, DeviceWorkPhase.NeedsCheck), Work(f, W2).Location);
        Assert.Equal(ProcessingFailure.NoReply, Assert.Single(f.Events.Published.OfType<ProcessingRequestFailed>()).Failure);
    }

    [Fact]
    public async Task 再起動したらAGVの中にあったワークは所在不明にして知らせる()
    {
        var f = await SetupAsync();
        await f.Transfers.OnTransferPermissionRequestedAsync(Permission(T1, "loader:LD0001", TransferSide.Load), Token);
        await f.Transfers.ReportTransferCompletedAsync(T1, W2, Token);
        var events = new RecordingPublisher();

        var restarted = new WorkLedger(f.Repository, f.Settings, events, f.Time);
        await restarted.LoadAsync(Token);

        Assert.Equal(new WorkLocationUnknown(WorkLostReason.RestartedOnAgv), restarted.Works().Single(w => w.Id == W2).Location);
        Assert.Equal(new WorkLocationUnknown(WorkLostReason.RestartedOnAgv), f.Repository.Saved.Works.Single(w => w.Id == W2).Location);
        var lost = Assert.Single(events.Published.OfType<WorkLost>());
        Assert.Equal((W2, WorkLostReason.RestartedOnAgv), (lost.Work, lost.Reason));
        Assert.Contains(restarted.Acceptances(), a => a.Acceptor == WorkAcceptor.Device(Fr1)); // 予約は残らず、知らせはまだ使っていない
    }

    [Fact]
    public async Task 再起動でAGVの中にあった複数のワークは一回の保存で所在不明にする()
    {
        var f = await SetupAsync();
        await f.Transfers.OnTransferPermissionRequestedAsync(Permission(T1, "loader:LD0001", TransferSide.Load), Token);
        await f.Transfers.ReportTransferCompletedAsync(T1, W2, Token);
        await f.Transfers.OnTransferPermissionRequestedAsync(Permission(T7, "device:DC0001", TransferSide.Load, "W-3"), Token);
        await f.Transfers.ReportTransferCompletedAsync(T7, W3, Token);
        f.Repository.Batches.Clear();

        var restarted = new WorkLedger(f.Repository, f.Settings, new RecordingPublisher(), f.Time);
        await restarted.LoadAsync(Token);

        var batch = Assert.Single(f.Repository.Batches);
        Assert.Equal(["W-2", "W-3"], batch.Cast<LedgerWrite.SaveWork>().Select(w => w.Work.Id.Value).Order(StringComparer.Ordinal));
    }
}
