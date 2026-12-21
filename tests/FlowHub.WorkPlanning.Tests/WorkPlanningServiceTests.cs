using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.Map.Contracts;
using FlowHub.Traffic.Contracts;
using FlowHub.WorkPlanning.Contracts;
using FlowHub.Works.Contracts;

namespace FlowHub.WorkPlanning.Tests;

/// <summary>
/// ワークの搬送計画を配車につなぐテスト。選んだら、先に知らせを予約してから配車に頼む（予約は DB に残さない）。
/// </summary>
public class WorkPlanningServiceTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 9, 9, 0, 0, TimeSpan.Zero);
    private static readonly LoaderSerialNumber Ld1 = new("LD0001");
    private static readonly DeviceSerialNumber Fr1 = new("FR0001"); // そのまま → フレーム
    private static readonly DeviceSerialNumber Dc1 = new("DC0001"); // フレーム → フレーム
    private static readonly WorkId W1 = new("W-1");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>
    /// ローダー LD0001（受け渡しパネル L1。そのままで入庫、フレームで出庫）、装置 FR0001（P1）と DC0001（P2）、レシピ R1（FR0001 → DC0001）。
    /// ワーク W-1 を入庫し、R1 を指定した（そのままの形。運ぶ先の候補は FR0001）。キャリアの種類は、そのまま bare-carrier、フレーム frame-carrier。
    /// </summary>
    private static Task<WorkPlanningSite> SetupAsync(bool carriers = true) => WorkPlanningSite.CreateAsync(Start, carriers, Token);

    [Fact]
    public async Task 受け入れできる装置へ知らせを予約してから搬送を頼む()
    {
        var f = await SetupAsync();
        f.Time.SetUtcNow(Start.AddMinutes(5));
        await f.Ledger.ReportDeviceAcceptingAsync(Fr1, Token);

        await f.Service.ReplanAsync(Token);

        var (id, order) = Assert.Single(f.Dispatching.Orders);
        Assert.Equal(WorkTransports.Requester, order.Requester);
        Assert.Equal([f.NumberOf(W1).CargoRef], order.CargoRefs); // 運ぶものの参照は、ワークの変わらない内部の番号
        Assert.Equal((new PanelId("L1"), "loader:LD0001"), (order.SourcePanel, order.SourceEndpoint));
        Assert.Equal((new PanelId("P1"), "device:FR0001"), (order.DestinationPanel, order.DestinationEndpoint));
        Assert.Equal(new CarrierTypeId("bare-carrier"), order.Carrier);
        Assert.Equal(TransportPriority.Rank(2), order.Priority);
        Assert.Equal(Start, order.NeededBy); // 指定した時刻（待ち始めた時刻）のほうが早い
        Assert.Equal([new WorkReservation(W1, WorkAcceptor.Device(Fr1))], f.Ledger.Reservations());
        var requested = Assert.Single(f.Events.Published.OfType<WorkTransportRequested>());
        Assert.Equal((W1, id), (requested.Work, requested.Transport));
        Assert.Equal(("loader:LD0001", "device:FR0001"), (requested.From, requested.To)); // 文ではなく値で運ぶ（文にするのは購読者。R12。2026-12-21）
        Assert.True(requested.DistanceMillimeters > 0);
    }

    [Fact]
    public async Task 選び直しても頼んだワークを二重に頼まない()
    {
        var f = await SetupAsync();
        await f.Ledger.ReportDeviceAcceptingAsync(Fr1, Token);

        await f.Service.ReplanAsync(Token);
        await f.Service.ReplanAsync(Token);

        Assert.Single(f.Dispatching.Orders);
    }

    [Fact]
    public async Task 受け入れできる知らせがなければ頼まず知らせもしない()
    {
        var f = await SetupAsync();

        await f.Service.ReplanAsync(Token);

        Assert.Empty(f.Dispatching.Orders);
        Assert.Empty(f.Events.Published.OfType<WorkTransportWaiting>());
    }

    [Fact]
    public async Task 停止中は選ばない()
    {
        var f = await SetupAsync();
        await f.Ledger.ReportDeviceAcceptingAsync(Fr1, Token);
        f.Dispatching.IsRunning = false;

        await f.Service.ReplanAsync(Token);

        Assert.Empty(f.Dispatching.Orders);
        Assert.Empty(f.Ledger.Reservations());
    }

    [Fact]
    public async Task キャリアの種類を決めていない形のワークは頼まず待ち始めたときに1回だけ知らせる()
    {
        var f = await SetupAsync(carriers: false);
        await f.Ledger.ReportDeviceAcceptingAsync(Fr1, Token);

        await f.Service.ReplanAsync(Token);
        await f.Service.ReplanAsync(Token);

        Assert.Empty(f.Dispatching.Orders);
        var waiting = Assert.Single(f.Events.Published.OfType<WorkTransportWaiting>());
        Assert.Equal((W1, WorkTransportWaitingReason.CarrierNotSet), (waiting.Work, waiting.Reason));

        await f.Settings.SetCarrierAsync(WorkForm.Bare, new CarrierTypeId("bare-carrier"), Token);
        await f.Service.ReplanAsync(Token);

        Assert.Single(f.Dispatching.Orders);
    }

    [Fact]
    public async Task 判断のあいだも画面は頼んだ搬送の一覧をロックで待たずに読める()
    {
        // 判断は、配車の答えを待つあいだもロックを持つので、画面の読みは写しから返す（R17。もと #94）
        var f = await SetupAsync();
        await f.Ledger.ReportDeviceAcceptingAsync(Fr1, Token);
        await f.Service.ReplanAsync(Token);
        var id = Assert.Single(f.Dispatching.Orders).Id;
        await f.Service.OnTransportCanceledAsync(
            new TransportCanceled(EventMetadata.CreateRoot($"transport:{id}", f.Time), id, WorkTransports.Requester, new AgvSerialNumber("AG0001"), Loaded: false), Token);
        IReadOnlyDictionary<TransportId, WorkNumber>? seen = null;
        f.Dispatching.BeforeEstimate = async () => seen = await Task.Run(f.Service.ActiveTrips, Token).WaitAsync(TimeSpan.FromSeconds(5), Token);

        await f.Service.ReplanAsync(Token);

        Assert.NotNull(seen);
        Assert.Empty(seen);
        Assert.Equal(2, f.Dispatching.Orders.Count);
        Assert.Single(f.Service.ActiveTrips());
    }

    [Fact]
    public async Task 距離はまとめて配車に頼む()
    {
        // 1件ずつ頼むと、そのたびに配車のロックを取るので、まとめて1回で頼む（R17。もと #94）
        var f = await SetupAsync();
        await f.Ledger.ReportDeviceAcceptingAsync(Fr1, Token);

        await f.Service.ReplanAsync(Token);

        Assert.Equal(0, f.Dispatching.SingleDistanceRequests);
        Assert.Equal([1], f.Dispatching.DistanceBatches);
        Assert.Single(f.Dispatching.Orders);
    }

    [Fact]
    public async Task 受け入れできる装置にどれも行けなければ頼まず1回だけ知らせる()
    {
        var f = await SetupAsync();
        await f.Ledger.ReportDeviceAcceptingAsync(Fr1, Token);
        f.Dispatching.DistancesTo[new PanelId("P1")] = null;

        await f.Service.ReplanAsync(Token);
        await f.Service.ReplanAsync(Token);

        Assert.Empty(f.Dispatching.Orders);
        Assert.Empty(f.Ledger.Reservations());
        var waiting = Assert.Single(f.Events.Published.OfType<WorkTransportWaiting>());
        Assert.Equal(WorkTransportWaitingReason.DestinationsUnreachable, waiting.Reason);
    }

    [Fact]
    public async Task 配車に頼めなかったら予約を戻して例外を伝える()
    {
        var f = await SetupAsync();
        await f.Ledger.ReportDeviceAcceptingAsync(Fr1, Token);
        f.Dispatching.FailRequests = true;

        await Assert.ThrowsAsync<IOException>(() => f.Service.ReplanAsync(Token));

        Assert.Empty(f.Ledger.Reservations());
    }

    [Fact]
    public async Task ワークを取り出したら積む前の搬送を取りやめ積んだあとは取りやめない()
    {
        var f = await SetupAsync();
        await f.Ledger.ReportDeviceAcceptingAsync(Fr1, Token);
        await f.Service.ReplanAsync(Token);
        var id = Assert.Single(f.Dispatching.Orders).Id;
        EventMetadata Metadata() => EventMetadata.CreateRoot("work:W-1", f.Time);

        await f.Service.OnWorkRemovedAsync(new WorkRemoved(Metadata(), W1, f.NumberOf(W1), new InAgv(id), WorkRemovalCause.RemovedByUser), Token);
        Assert.Empty(f.Dispatching.Canceled);

        await f.Service.OnWorkRemovedAsync(new WorkRemoved(Metadata(), W1, f.NumberOf(W1), new OnLoader(Ld1), WorkRemovalCause.TakenOut), Token);
        Assert.Equal([id], f.Dispatching.Canceled);
        Assert.Empty(f.Service.ActiveTrips());
    }

    [Theory]
    [InlineData(TransportCancelResult.Canceling)]
    [InlineData(TransportCancelResult.Completing)]
    [InlineData(TransportCancelResult.NotCancelable)]
    public async Task ワークを取り出したとき取りやめられなかった搬送は頼んだ搬送の記録に残し取りやめを重ねて頼まない(TransportCancelResult answer)
    {
        var f = await SetupAsync();
        await f.Ledger.ReportDeviceAcceptingAsync(Fr1, Token);
        await f.Service.ReplanAsync(Token);
        var id = Assert.Single(f.Dispatching.Orders).Id;
        f.Dispatching.CancelResult = answer;
        WorkRemoved Removed() => new(EventMetadata.CreateRoot("work:W-1", f.Time), W1, f.NumberOf(W1), new OnLoader(Ld1), WorkRemovalCause.TakenOut);

        await f.Service.OnWorkRemovedAsync(Removed(), Token);
        await f.Service.OnWorkRemovedAsync(Removed(), Token); // 同じ知らせが重なって届いた

        Assert.Equal([id], f.Dispatching.Canceled);
        Assert.Equal([id], f.Service.ActiveTrips().Keys); // 取りやめ・完了の知らせで消す
        await f.Service.OnTransportCompletedAsync(new TransportCompleted(EventMetadata.CreateRoot("x", f.Time), id, WorkTransports.Requester), Token);
        Assert.Empty(f.Service.ActiveTrips());
    }

    [Fact]
    public async Task ワークを取り出したとき配車が知らない搬送と返したら頼んだ搬送の記録と取りやめの印を消す()
    {
        var f = await SetupAsync();
        await f.Ledger.ReportDeviceAcceptingAsync(Fr1, Token);
        await f.Service.ReplanAsync(Token);
        var id = Assert.Single(f.Dispatching.Orders).Id;
        f.Dispatching.CancelResult = TransportCancelResult.UnknownTransport;
        WorkRemoved Removed() => new(EventMetadata.CreateRoot("work:W-1", f.Time), W1, f.NumberOf(W1), new OnLoader(Ld1), WorkRemovalCause.TakenOut);

        await f.Service.OnWorkRemovedAsync(Removed(), Token);

        Assert.Equal([id], f.Dispatching.Canceled);
        Assert.Empty(f.Service.ActiveTrips()); // もう配車にない搬送なので、取りやめ・完了の知らせは来ない
    }

    [Fact]
    public async Task ワークを取り出したとき取りやめを頼めなかった搬送は記録に残し次の知らせでまた頼む()
    {
        var f = await SetupAsync();
        await f.Ledger.ReportDeviceAcceptingAsync(Fr1, Token);
        await f.Service.ReplanAsync(Token);
        var id = Assert.Single(f.Dispatching.Orders).Id;
        f.Dispatching.CancelResult = null;
        WorkRemoved Removed() => new(EventMetadata.CreateRoot("work:W-1", f.Time), W1, f.NumberOf(W1), new OnLoader(Ld1), WorkRemovalCause.TakenOut);

        await Assert.ThrowsAsync<IOException>(() => f.Service.OnWorkRemovedAsync(Removed(), Token));
        Assert.Equal([id], f.Service.ActiveTrips().Keys);

        f.Dispatching.CancelResult = TransportCancelResult.Canceled;
        await f.Service.OnWorkRemovedAsync(Removed(), Token);

        Assert.Equal([id, id], f.Dispatching.Canceled);
        Assert.Empty(f.Service.ActiveTrips());
    }

    [Fact]
    public async Task 頼んだ搬送が完了したら頼んだ搬送の記録を消しほかの要求元の完了は扱わない()
    {
        var f = await SetupAsync();
        await f.Ledger.ReportDeviceAcceptingAsync(Fr1, Token);
        await f.Service.ReplanAsync(Token);
        var id = Assert.Single(f.Dispatching.Orders).Id;

        await f.Service.OnTransportCompletedAsync(new TransportCompleted(EventMetadata.CreateRoot("x", f.Time), id, "consumables"), Token);
        Assert.Equal([id], f.Service.ActiveTrips().Keys);

        await f.Service.OnTransportCompletedAsync(new TransportCompleted(EventMetadata.CreateRoot("x", f.Time), id, WorkTransports.Requester), Token);
        Assert.Empty(f.Service.ActiveTrips());
    }

    [Fact]
    public async Task 積む前に取りやめた搬送は予約を解いて記録を消しほかの要求元の取りやめは扱わない()
    {
        var f = await SetupAsync();
        await f.Ledger.ReportDeviceAcceptingAsync(Fr1, Token);
        await f.Service.ReplanAsync(Token);
        var id = Assert.Single(f.Dispatching.Orders).Id;
        var agv = new AgvSerialNumber("AG0001");
        EventMetadata Metadata() => EventMetadata.CreateRoot($"transport:{id}", f.Time);

        await f.Service.OnTransportCanceledAsync(new TransportCanceled(Metadata(), id, "consumables", agv, Loaded: false), Token);
        Assert.Single(f.Ledger.Reservations());
        Assert.Equal([id], f.Service.ActiveTrips().Keys);

        await f.Service.OnTransportCanceledAsync(new TransportCanceled(Metadata(), id, WorkTransports.Requester, agv, Loaded: false), Token);
        Assert.Empty(f.Ledger.Reservations());
        Assert.Empty(f.Service.ActiveTrips());
    }

    [Fact]
    public async Task 割り当て前に取りやめた搬送も予約を解いて記録を消しほかの要求元の取りやめと重なった知らせは扱わない()
    {
        var f = await SetupAsync();
        await f.Ledger.ReportDeviceAcceptingAsync(Fr1, Token);
        await f.Service.ReplanAsync(Token);
        var id = Assert.Single(f.Dispatching.Orders).Id;
        TransportCanceledBeforeAssignment Canceled(string requester) => new(EventMetadata.CreateRoot($"transport:{id}", f.Time), id, requester);

        // 配車からのイベントとして、本物と同じ購読で届ける（画面で、割り当て前の搬送を取りやめたとき）
        await f.PublishAsync(Canceled("consumables"), Token);
        Assert.Single(f.Ledger.Reservations());
        Assert.Equal([id], f.Service.ActiveTrips().Keys);

        await f.PublishAsync(Canceled(WorkTransports.Requester), Token);
        Assert.Empty(f.Ledger.Reservations());
        Assert.Empty(f.Service.ActiveTrips());
        var released = f.Events.Published.OfType<WorkWaitingChanged>().Count(); // 予約を解いたことの知らせ（選び直すきっかけ）

        await f.PublishAsync(Canceled(WorkTransports.Requester), Token); // 同じ知らせが、もう一度届いた
        Assert.Equal(released, f.Events.Published.OfType<WorkWaitingChanged>().Count());
    }

    [Fact]
    public async Task 積んだあとに取りやめた搬送は予約を残して記録だけを消しあとでワークを取り除いても取りやめを頼まない()
    {
        var f = await SetupAsync();
        await f.Ledger.ReportDeviceAcceptingAsync(Fr1, Token);
        await f.Service.ReplanAsync(Token);
        var id = Assert.Single(f.Dispatching.Orders).Id;
        EventMetadata Metadata() => EventMetadata.CreateRoot($"transport:{id}", f.Time);

        await f.Service.OnTransportCanceledAsync(new TransportCanceled(Metadata(), id, WorkTransports.Requester, new AgvSerialNumber("AG0001"), Loaded: true), Token);

        Assert.Single(f.Ledger.Reservations()); // ワークは AGV の中。予約は、ワークの管理が所在と一緒に扱う
        Assert.Empty(f.Service.ActiveTrips()); // 取りやめた搬送に完了は来ないので、ここで消す

        // 所在を直したあとなどに、人がワークを取り除いた：取りやめ済みの搬送に、取りやめを頼まない
        await f.Service.OnWorkRemovedAsync(new WorkRemoved(Metadata(), W1, f.NumberOf(W1), new WorkLocationUnknown(WorkLostReason.TransferInterrupted), WorkRemovalCause.RemovedByUser), Token);
        Assert.Empty(f.Dispatching.Canceled);
    }

    [Fact]
    public async Task ワークのいる場所が受け渡す相手の登録になければ頼まず1回だけ知らせる()
    {
        var f = await SetupAsync();
        Assert.Equal(RegistrationResult.Saved, await f.Equipment.RemoveAsync(Ld1, Token)); // W-1 のいるローダーが、登録から消えた
        await f.Ledger.ReportDeviceAcceptingAsync(Fr1, Token);

        await f.Service.ReplanAsync(Token);
        await f.Service.ReplanAsync(Token);

        Assert.Empty(f.Dispatching.Orders);
        Assert.Empty(f.Ledger.Reservations());
        var waiting = Assert.Single(f.Events.Published.OfType<WorkTransportWaiting>());
        Assert.Equal((W1, WorkTransportWaitingReason.PlaceNotRegistered), (waiting.Work, waiting.Reason));
    }

    [Fact]
    public async Task 頼めないわけが変わったらまた知らせる()
    {
        var f = await SetupAsync(carriers: false);
        await f.Ledger.ReportDeviceAcceptingAsync(Fr1, Token);
        f.Dispatching.DistancesTo[new PanelId("P1")] = null;
        await f.Service.ReplanAsync(Token);

        await f.Settings.SetCarrierAsync(WorkForm.Bare, new CarrierTypeId("bare-carrier"), Token); // キャリアは決めたが、行けない
        await f.Service.ReplanAsync(Token);
        await f.Service.ReplanAsync(Token);

        Assert.Empty(f.Dispatching.Orders);
        Assert.Equal(
            [WorkTransportWaitingReason.CarrierNotSet, WorkTransportWaitingReason.DestinationsUnreachable],
            f.Events.Published.OfType<WorkTransportWaiting>().Select(w => w.Reason));
    }

    [Fact]
    public async Task 待たなくなったら知らせたことを忘れまた待ち始めたら知らせる()
    {
        var f = await SetupAsync();
        await f.Ledger.ReportDeviceAcceptingAsync(Fr1, Token);
        f.Dispatching.DistancesTo[new PanelId("P1")] = null;
        await f.Service.ReplanAsync(Token);
        Assert.Single(f.Events.Published.OfType<WorkTransportWaiting>());

        // 行けるようになって頼んだ（待たなくなった）あと、積む前に取りやめになり、また行けなくなった
        f.Dispatching.DistancesTo[new PanelId("P1")] = 1000;
        await f.Service.ReplanAsync(Token);
        var id = Assert.Single(f.Dispatching.Orders).Id;
        await f.Service.OnTransportCanceledAsync(
            new TransportCanceled(EventMetadata.CreateRoot($"transport:{id}", f.Time), id, WorkTransports.Requester, new AgvSerialNumber("AG0001"), Loaded: false), Token);
        f.Dispatching.DistancesTo[new PanelId("P1")] = null;
        await f.Service.ReplanAsync(Token);

        Assert.Single(f.Dispatching.Orders);
        Assert.Equal(
            [WorkTransportWaitingReason.DestinationsUnreachable, WorkTransportWaitingReason.DestinationsUnreachable],
            f.Events.Published.OfType<WorkTransportWaiting>().Select(w => w.Reason));
    }

    [Fact]
    public async Task 選んでいるあいだにワークがなくなり予約を断られたら頼まずに飛ばす()
    {
        var f = await SetupAsync();
        await f.Ledger.ReportDeviceAcceptingAsync(Fr1, Token);
        f.Dispatching.BeforeEstimate = () => f.Ledger.RemoveAsync(W1, Token); // 距離を見積もっているあいだに、人がワークを取り除いた

        await f.Service.ReplanAsync(Token);

        Assert.Empty(f.Dispatching.Orders);
        Assert.Empty(f.Ledger.Reservations());
        Assert.Empty(f.Service.ActiveTrips());
        Assert.Empty(f.Events.Published.OfType<WorkTransportRequested>());
        Assert.Contains(f.Ledger.Acceptances(), a => a.Acceptor == WorkAcceptor.Device(Fr1)); // 知らせは、まだ使っていない
    }

    [Fact]
    public async Task 途中の搬送を頼めなかったら先に頼めた搬送は知らせ残りは頼まず頼めなかった予約だけを戻す()
    {
        var f = await SetupAsync();
        var fr2 = new DeviceSerialNumber("FR0002");
        var fr3 = new DeviceSerialNumber("FR0003");
        var (w2, w3) = (new WorkId("W-2"), new WorkId("W-3"));
        await f.AddDeviceAsync(fr2, new PanelId("P3"), WorkForm.Bare, WorkForm.Framed, Token);
        await f.AddDeviceAsync(fr3, new PanelId("P4"), WorkForm.Bare, WorkForm.Framed, Token);
        var anyFr = new Recipe(new RecipeId("R3"), [WorkPlanningSite.Step(Fr1, fr2, fr3), WorkPlanningSite.Step(Dc1)]);
        Assert.Equal(RecipeChange.Saved, (await f.Settings.AddRecipeAsync(anyFr, Token)).Change);
        await f.EnterAsync(w2, anyFr.Id, WorkPriority.Rank(3), Token);
        await f.EnterAsync(w3, anyFr.Id, WorkPriority.Rank(4), Token);
        foreach (var device in new[] { Fr1, fr2, fr3 })
        {
            await f.Ledger.ReportDeviceAcceptingAsync(device, Token);
        }

        // 優先度の順に W-1 → FR0001、W-2 → FR0002、W-3 → FR0003 と選ぶ。2本目から、配車に頼めない
        f.Dispatching.FailFromRequest = 2;

        await Assert.ThrowsAsync<IOException>(() => f.Service.ReplanAsync(Token));

        Assert.Equal([f.NumberOf(W1).CargoRef], Assert.Single(f.Dispatching.Orders).Order.CargoRefs);
        Assert.Equal(W1, Assert.Single(f.Events.Published.OfType<WorkTransportRequested>()).Work);
        Assert.Equal([f.NumberOf(W1)], f.Service.ActiveTrips().Values);
        Assert.Equal([new WorkReservation(W1, WorkAcceptor.Device(Fr1))], f.Ledger.Reservations());
    }

    [Fact]
    public async Task 停止中に選ばなかった搬送をスタートの知らせで選び直す()
    {
        var f = await SetupAsync();
        await f.Ledger.ReportDeviceAcceptingAsync(Fr1, Token);
        f.Dispatching.IsRunning = false;
        await f.Service.ReplanAsync(Token);
        Assert.Empty(f.Dispatching.Orders);

        f.Dispatching.IsRunning = true;
        await f.PublishAsync(new OperationStarted(EventMetadata.CreateRoot("operation", f.Time)), Token);

        Assert.Equal([f.NumberOf(W1).CargoRef], Assert.Single(f.Dispatching.Orders).Order.CargoRefs);
    }

    [Fact]
    public async Task 加工が終わったワークを装置の上から次の工程の装置へフレームのキャリアで運ぶ()
    {
        var f = await SetupAsync();
        await f.Ledger.ReportDeviceAcceptingAsync(Fr1, Token);
        await f.Service.ReplanAsync(Token);
        var (first, toFr1) = Assert.Single(f.Dispatching.Orders);
        await f.CarryAsync(first, toFr1, Token);
        f.Time.Advance(TimeSpan.FromMinutes(10));
        Assert.Equal(ProcessingFinishedResult.Recorded, await f.Ledger.ReportProcessingFinishedAsync(Fr1, W1, Token));
        f.Time.Advance(TimeSpan.FromMinutes(5));
        await f.Ledger.ReportDeviceAcceptingAsync(Dc1, Token);

        await f.Service.ReplanAsync(Token);

        var (id, order) = f.Dispatching.Orders[^1];
        Assert.Equal(2, f.Dispatching.Orders.Count);
        Assert.Equal([f.NumberOf(W1).CargoRef], order.CargoRefs); // 運ぶものの参照は、ワークの変わらない内部の番号
        Assert.Equal((new PanelId("P1"), "device:FR0001"), (order.SourcePanel, order.SourceEndpoint));
        Assert.Equal((new PanelId("P2"), "device:DC0001"), (order.DestinationPanel, order.DestinationEndpoint));
        Assert.Equal(new CarrierTypeId("frame-carrier"), order.Carrier); // FR0001 が、フレームに載せて出した
        Assert.Equal(Start.AddMinutes(10), order.NeededBy); // 加工が終わった時刻（待ち始めた時刻）のほうが早い
        Assert.Equal([new WorkReservation(W1, WorkAcceptor.Device(Dc1))], f.Ledger.Reservations());
        Assert.Equal([id], f.Service.ActiveTrips().Keys);
    }

    [Fact]
    public async Task 最後の工程が終わったワークを入庫したローダーへ出庫し出庫したあとは運ばない()
    {
        var f = await SetupAsync();
        foreach (var device in new[] { Fr1, Dc1 })
        {
            await f.Ledger.ReportDeviceAcceptingAsync(device, Token);
            await f.Service.ReplanAsync(Token);
            var (transport, toDevice) = f.Dispatching.Orders[^1];
            await f.CarryAsync(transport, toDevice, Token);
            Assert.Equal(ProcessingFinishedResult.Recorded, await f.Ledger.ReportProcessingFinishedAsync(device, W1, Token));
        }

        await f.Service.ReplanAsync(Token);
        Assert.Equal(2, f.Dispatching.Orders.Count); // ローダーが「出庫を受け入れできる」と知らせるまで、頼まない

        await f.Ledger.ReportLoaderAcceptingAsync(Ld1, Token);
        await f.Service.ReplanAsync(Token);

        var (id, order) = f.Dispatching.Orders[^1];
        Assert.Equal(3, f.Dispatching.Orders.Count);
        Assert.Equal((new PanelId("P2"), "device:DC0001"), (order.SourcePanel, order.SourceEndpoint));
        Assert.Equal((new PanelId("L1"), "loader:LD0001"), (order.DestinationPanel, order.DestinationEndpoint));
        Assert.Equal(new CarrierTypeId("frame-carrier"), order.Carrier);
        Assert.Equal([new WorkReservation(W1, WorkAcceptor.Loader(Ld1))], f.Ledger.Reservations());

        await f.CarryAsync(id, order, Token);
        await f.Ledger.ReportLoaderAcceptingAsync(Ld1, Token);
        await f.Service.ReplanAsync(Token);

        Assert.Equal(new OnLoader(Ld1), Assert.Single(f.Ledger.Works()).Location);
        Assert.Equal(3, f.Dispatching.Orders.Count); // 出庫したワーク（取り出されるのを待つ）は、もう運ばない
        Assert.Empty(f.Service.ActiveTrips());
    }
}
