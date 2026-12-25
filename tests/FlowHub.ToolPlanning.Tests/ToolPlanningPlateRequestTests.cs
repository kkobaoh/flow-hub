using FlowHub.BuildingBlocks;
using FlowHub.Consumables;
using FlowHub.Consumables.Application;
using FlowHub.Consumables.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Map.Contracts;
using FlowHub.ToolPlanning.Application;
using FlowHub.ToolPlanning.Contracts;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Traffic.Contracts;
using FlowHub.Equipment.Contracts;
using Microsoft.Extensions.Time.Testing;

namespace FlowHub.ToolPlanning.Tests;

/// <summary>
/// 置き場所のプレートを、どのステーションに頼むかのテスト（docs/domain/consumables.md「ステーション」）。
/// </summary>
/// <remarks>
/// 装置 D1（パネル D、置き場所2枚）と D2（パネル E、置き場所1枚）。ステーション S1（パネル P1）と S2（パネル P2）は、ダイシングブレードを扱う。
/// ダイシングブレードはプレート PL（5個載る）。品種 DA はダイシングブレード。プレートを運ぶキャリアの種類は plate。
/// </remarks>
public class ToolPlanningPlateRequestTests
{
    private static readonly DeviceSerialNumber Device = new("D1");
    private static readonly DeviceSerialNumber Other = new("D2");
    private static readonly StationSerialNumber S1 = new("S1");
    private static readonly StationSerialNumber S2 = new("S2");
    private static readonly PanelId P1 = new("P1");
    private static readonly PanelId P2 = new("P2");
    private static readonly PlateTypeId Plate = new("PL");
    private static readonly VarietyId DicingBladeA = new("DA");
    private static readonly DateTimeOffset T0 = new(2026, 12, 4, 9, 0, 0, TimeSpan.Zero);
    private static readonly CancellationToken None = CancellationToken.None;

    private static async Task<ToolPlanningFixture> SetupAsync(bool plateCarrier = true, IEventPublisher? publisher = null)
    {
        var f = ToolPlanningFixture.Create(T0, publisher, publisher);
        var consumables = f.Consumables;
        var dispatching = f.Dispatching;
        consumables.RegisterDevice(new DeviceLayout(Device, new PanelId("D"), [], PlatePlaces: 2));
        consumables.RegisterDevice(new DeviceLayout(Other, new PanelId("E"), [], PlatePlaces: 1));
        consumables.RegisterStation(new StationLayout(S1, P1, [ConsumableKind.DicingBlade]));
        consumables.RegisterStation(new StationLayout(S2, P2, [ConsumableKind.DicingBlade]));
        consumables.RegisterProcessType(new ProcessTypeId("カット"));
        consumables.RegisterPlateType(new PlateTypeSettings(Plate, 5));
        consumables.RegisterKind(new ConsumableKindSettings(ConsumableKind.DicingBlade, new ProcessTypeId("カット"), new PlateCarriage(Plate)));
        consumables.RegisterVariety(DicingBladeA, ConsumableKind.DicingBlade);
        if (plateCarrier)
        {
            await consumables.SetPlateCarrierAsync(new CarrierTypeId("plate"), None);
        }

        dispatching.Distances[(P1, new PanelId("D"))] = 500;
        dispatching.Distances[(P2, new PanelId("D"))] = 200;
        return f;
    }

    private static void Stock(ToolPlanningFixture f, StationSerialNumber station, params string[] ids)
    {
        foreach (var id in ids)
        {
            f.Consumables.RegisterConsumable(new ConsumableId(id), DicingBladeA, ConsumableKind.DicingBlade, ConsumableCondition.New, new AtStation(station));
        }
    }

    private static Task<StockerSettingResult> SetAsync(ToolPlanningFixture f, DeviceSerialNumber device, params (int Place, int Count, int? Rank)[] places) =>
        f.Consumables.SetStockerSettingAsync(
            device,
            new Dictionary<VarietyId, int>(),
            new Dictionary<VarietyId, DevicePriority>(),
            places.ToDictionary(
                p => p.Place,
                p => new PlatePlaceSetting(new Dictionary<VarietyId, int> { [DicingBladeA] = p.Count }) { Priority = p.Rank is { } rank ? DevicePriority.Rank(rank) : DevicePriority.Unranked }),
            None);

    private static (StationSerialNumber Station, string Device, int Place)[] Orders(ToolPlanningFixture f) =>
        [.. f.Stations.PlateOrders.Select(o => (o.Station, o.Order.Device.Value, o.Order.Place))];

    [Fact]
    public async Task 空いた置き場所のプレートを作れるステーションのうち装置に近いところに頼む()
    {
        var f = await SetupAsync();
        Stock(f, S1, "A-1");
        Stock(f, S2, "A-2");
        await f.Consumables.ReportEmptyPlatesAsync(S1, Plate, 1, ReportNumbers.Next(), None);
        await f.Consumables.ReportEmptyPlatesAsync(S2, Plate, 1, ReportNumbers.Next(), None);
        await SetAsync(f, Device, (1, 1, null));

        await f.Planning.ReplanAsync(None);

        Assert.Equal([(S2, "D1", 1)], Orders(f));
    }

    [Fact]
    public async Task プレートを運ぶキャリアは1回の判断で1回だけ読む()
    {
        // 判断の途中で変わっても、この回は同じものを使う（R1。もと #90）
        var f = await SetupAsync();
        Stock(f, S1, "A-1");
        await f.Consumables.ReportEmptyPlatesAsync(S1, Plate, 1, ReportNumbers.Next(), None);
        await SetAsync(f, Device, (1, 1, null));
        var reads = 0;
        f.InterceptPlates.Override("get_" + nameof(IPlateTransports.PlateCarrier), _ =>
        {
            reads++;
            return f.Consumables.PlateCarrier;
        });

        await f.Planning.ReplanAsync(None);

        Assert.Equal(1, reads);
        Assert.Equal([(S1, "D1", 1)], Orders(f));
    }

    [Fact]
    public async Task 古いものからなら載せる品種の一番古いものがあるステーションに頼む()
    {
        var f = await SetupAsync();
        Stock(f, S1, "A-1");
        Stock(f, S2, "A-2");
        await f.Consumables.ReportEmptyPlatesAsync(S1, Plate, 1, ReportNumbers.Next(), None);
        await f.Consumables.ReportEmptyPlatesAsync(S2, Plate, 1, ReportNumbers.Next(), None);
        await f.Consumables.SetStationSelectionAsync(StationSelectionRule.Oldest, None);
        await SetAsync(f, Device, (1, 1, null));

        await f.Planning.ReplanAsync(None);

        Assert.Equal([(S1, "D1", 1)], Orders(f));
    }

    [Fact]
    public async Task 優先度の順に頼み同じ装置のぶんはまとめて頼む()
    {
        var f = await SetupAsync();
        Stock(f, S2, "A-1", "A-2", "A-3");
        await f.Consumables.ReportEmptyPlatesAsync(S2, Plate, 3, ReportNumbers.Next(), None);
        await SetAsync(f, Device, (1, 1, 2), (2, 1, 1));
        await SetAsync(f, Other, (1, 1, null));

        await f.Planning.ReplanAsync(None);

        Assert.Equal([(S2, "D1", 2), (S2, "D1", 1), (S2, "D2", 1)], Orders(f));
    }

    [Fact]
    public async Task どこでも作れなければ1回知らせて頼まず停止中とキャリアを決めていないときは何もしない()
    {
        var publisher = new RecordingPublisher();
        var f = await SetupAsync(publisher: publisher);
        Stock(f, S1, "A-1");
        await SetAsync(f, Device, (1, 2, null));

        await f.Planning.ReplanAsync(None);
        await f.Planning.ReplanAsync(None);

        Assert.Empty(f.Stations.PlateOrders);
        Assert.Equal([(DicingBladeA, 1)], f.Replenishment.Requests); // 上位へは、補充だけを頼む
        var shortage = Assert.Single(publisher.Published.OfType<PlateShortageNoticed>()); // 空のプレートの不足は、画面で知らせるだけ（上位へは送らない）
        Assert.Equal(Plate, shortage.PlateType);
        Assert.Equal([S1, S2], shortage.Lack.StationsWithoutEmptyPlate);

        var stopped = await SetupAsync();
        stopped.Dispatching.IsRunning = false;
        Stock(stopped, S1, "A-1");
        await stopped.Consumables.ReportEmptyPlatesAsync(S1, Plate, 1, ReportNumbers.Next(), None);
        await SetAsync(stopped, Device, (1, 1, null));
        await stopped.Planning.ReplanAsync(None);
        Assert.Empty(stopped.Stations.PlateOrders);

        var noCarrier = await SetupAsync(plateCarrier: false);
        Stock(noCarrier, S1, "A-1");
        await noCarrier.Consumables.ReportEmptyPlatesAsync(S1, Plate, 1, ReportNumbers.Next(), None);
        await SetAsync(noCarrier, Device, (1, 1, null));
        await noCarrier.Planning.ReplanAsync(None);
        Assert.Empty(noCarrier.Stations.PlateOrders);
    }

    /// <summary>D1 の置き場所1（優先度1）に DA を1個。S2 にだけ在庫と空のプレートがあり、S2 に頼んだところまで進める。</summary>
    private static async Task<(ToolPlanningFixture F, PlateRequestId Request)> RequestedAsync(IEventPublisher? publisher = null)
    {
        var f = await SetupAsync(publisher: publisher);
        Stock(f, S2, "A-1", "A-2");
        await f.Consumables.ReportEmptyPlatesAsync(S2, Plate, 2, ReportNumbers.Next(), None);
        await SetAsync(f, Device, (1, 1, 1));
        f.Time.SetUtcNow(T0.AddMinutes(1));
        await f.Planning.ReplanAsync(None);
        var request = Assert.Single(f.Stations.PlateOrders).Order.Id;
        return (f, request);
    }

    [Fact]
    public async Task 作れると応答があるまでは搬送を頼まず応答があったらプレートの搬送を頼む()
    {
        var (f, request) = await RequestedAsync();
        Assert.Empty(f.Dispatching.Orders);

        await f.Consumables.ReportPlateAnswerAsync(request, PlateAnswer.CanMake, None);
        await f.Planning.ReplanAsync(None);
        await f.Planning.ReplanAsync(None);

        var order = Assert.Single(f.Dispatching.Orders).Order;
        Assert.Equal(
            (ConsumablesService.Requester, P2, Endpoint.Station("S2"), new PanelId("D"), Endpoint.Device("D1"), new CarrierTypeId("plate"), TransportPriority.Rank(1), T0),
            (order.Requester, order.SourcePanel, order.SourceEndpoint, order.DestinationPanel, order.DestinationEndpoint, order.Carrier, order.Priority, order.NeededBy));
        Assert.Equal([$"plate:{request}"], order.CargoRefs);
        var description = f.Planning.DescribeTransports()[Assert.Single(f.Dispatching.Orders).Id];
        Assert.Equal((TransportPurpose.Delivery, TransportMethod.Kanban), (description.Purpose, description.Method));
        Assert.Equal([new CargoCount(ConsumableVariety.Of(DicingBladeA), 1)], description.Cargo);
        Assert.Equal(new PlateAtPlace(Plate, Device, 1), description.Plate);
    }

    [Fact]
    public async Task できた知らせでも搬送を頼み積む前に取りやめになったらまた頼む()
    {
        var (f, request) = await RequestedAsync();
        await f.Consumables.ReportPlateMadeAsync(request, [new ConsumableId("A-1")], None);
        await f.Planning.ReplanAsync(None);
        var first = Assert.Single(f.Dispatching.Orders).Id;

        await f.Planning.OnTransportCanceledAsync(new TransportCanceled(EventMetadata.CreateRoot("test", f.Time), first, ConsumablesService.Requester, new AgvSerialNumber("AG0001"), Loaded: false), None);

        Assert.Equal(2, f.Dispatching.Orders.Count);
        Assert.Equal([new ConsumableId("A-1")], f.Planning.DescribeTransports()[f.Dispatching.Orders[1].Id].CargoIds);
    }

    [Fact]
    public async Task 設定が変わったらAGVを割り当てる前の搬送は取りやめるがステーションへの頼みは取り消さず割り当てたあとならそのまま届ける()
    {
        var (f, request) = await RequestedAsync();
        await f.Consumables.ReportPlateAnswerAsync(request, PlateAnswer.CanMake, None);
        await f.Planning.ReplanAsync(None);
        var transport = Assert.Single(f.Dispatching.Orders).Id;

        await SetAsync(f, Device, (1, 2, 1));
        await f.Planning.ReplanAsync(None);

        Assert.Equal([transport], f.Dispatching.Cancelled);
        Assert.Single(f.Stations.PlateOrders); // 頼んだプレートは、そのまま作ってもらう（新しくは頼まない）
        Assert.NotNull(f.Consumables.PlateRequest(request));
        Assert.Single(f.Dispatching.Orders); // できるまで、届け先を決め直さない

        // できたら、合う置き場所がないので、ステーションに置いたまま頼みを終え、新しい設定で頼み直す
        await f.Consumables.ReportPlateMadeAsync(request, [new ConsumableId("A-1")], None);
        await f.Planning.ReplanAsync(None);
        Assert.Null(f.Consumables.PlateRequest(request));
        Assert.Equal([2], f.Stations.PlateOrders.Select(o => o.Order.Contents.Single().Count).Skip(1));

        var (g, assignedRequest) = await RequestedAsync();
        await g.Consumables.ReportPlateAnswerAsync(assignedRequest, PlateAnswer.CanMake, None);
        await g.Planning.ReplanAsync(None);
        g.Dispatching.Assigned.Add(Assert.Single(g.Dispatching.Orders).Id);

        await SetAsync(g, Device, (1, 2, 1));
        await g.Planning.ReplanAsync(None);

        Assert.Empty(g.Dispatching.Cancelled);
        Assert.Single(g.Stations.PlateOrders);
    }

    // ---- プレートを積んだまま止まった（PL-3d） ----

    /// <summary>
    /// D1 の置き場所1（DA を1個）のプレートを S2 で積んだあと、搬送を取りやめて、AGV が積んだまま止まったところまで進める。
    /// 取りやめる前に、<paramref name="beforeCancel"/> で設定などを変えられる。
    /// </summary>
    private static async Task<(ToolPlanningFixture F, PlateRequestId Request, TransportId LoadedBy)> HeldAsync(Func<ToolPlanningFixture, TransportId, Task>? beforeCancel = null, IEventPublisher? publisher = null)
    {
        var (f, request) = await RequestedAsync(publisher);
        await f.Consumables.ReportPlateMadeAsync(request, [new ConsumableId("A-1")], None);
        await f.Planning.ReplanAsync(None);
        var loadedBy = Assert.Single(f.Dispatching.Orders).Id;
        f.Dispatching.AssignAll();

        // ステーションで積む
        await TransferAsync(f, loadedBy, request, Endpoint.Station("S2"), TransferSide.Load);
        Assert.Equal(new OnAgv(loadedBy), f.Consumables.GetConsumable(new ConsumableId("A-1")).Location);

        if (beforeCancel is not null)
        {
            await beforeCancel(f, loadedBy);
        }

        await f.Planning.OnTransportCanceledAsync(new TransportCanceled(EventMetadata.CreateRoot("test", f.Time), loadedBy, ConsumablesService.Requester, new AgvSerialNumber("AG0001"), Loaded: true), None);
        return (f, request, loadedBy);
    }

    /// <summary>配車の「搬送の許可を出してほしい」を消耗品の管理に届け、受け渡しの完了を知らせる。</summary>
    private static async Task TransferAsync(ToolPlanningFixture f, TransportId transport, PlateRequestId request, string endpoint, TransferSide side)
    {
        var bus = new InProcessEvents();
        var subscriptions = bus.Subscriptions;
        ConsumablesSubscriptions.Register(subscriptions, f.Consumables);
        await bus.PublishAsync(new TransferPermissionRequested(EventMetadata.CreateRoot("test", f.Time), transport, ConsumablesService.Requester, [$"plate:{request}"], endpoint, side), None);
        await bus.FlushAsync(None);
        await f.Consumables.ReportTransferCompletedAsync(transport, [new ConsumableId("A-1")], None);
    }

    [Fact]
    public async Task プレートを積んだまま止まったらもとの置き場所が同じ設定のままならそこへ届ける()
    {
        var (f, request, loadedBy) = await HeldAsync();

        var (id, order) = Assert.Single(f.Dispatching.FromAgvOrders);
        Assert.Equal(
            (ConsumablesService.Requester, loadedBy, new PanelId("D"), Endpoint.Device("D1"), TransportPriority.First, false),
            (order.Requester, order.LoadedBy, order.DestinationPanel, order.DestinationEndpoint, order.Priority, order.CargoRemains));
        Assert.Equal([$"plate:{request}"], order.CargoRefs);
        Assert.Single(f.Stations.PlateOrders); // もとの置き場所は頼み中のままなので、新しくは頼まない
        Assert.Equal(TransportPurpose.DeliveryFromAgv, f.Planning.DescribeTransports()[id].Purpose);

        // 装置で降ろしたら、置き場所にプレートが置かれる
        await TransferAsync(f, id, request, Endpoint.Device("D1"), TransferSide.Unload);
        Assert.Equal(new OnPlate(Device, 1), f.Consumables.GetConsumable(new ConsumableId("A-1")).Location);
        Assert.Null(f.Consumables.PlateRequest(request));
    }

    [Fact]
    public async Task もとの置き場所の設定が変わっていたら同じ設定で空いているほかの置き場所へ届けもとの置き場所はまた頼む()
    {
        var (f, request, _) = await HeldAsync(async (fixture, _) =>
        {
            await SetAsync(fixture, Other, (1, 1, null)); // D2 の置き場所1も DA を1個
            await SetAsync(fixture, Device, (1, 2, 1)); // D1 の置き場所1は DA を2個に変えた
        });

        var (id, order) = Assert.Single(f.Dispatching.FromAgvOrders);
        Assert.Equal(Endpoint.Device("D2"), order.DestinationEndpoint);
        Assert.Equal((Other, 1), (f.Consumables.PlateRequest(request)!.Device, f.Consumables.PlateRequest(request)!.Place));
        Assert.Contains(f.Consumables.PlateNeeds(), n => n.Device == Device && n.Place == 1); // もとの置き場所は、また要るところ

        await TransferAsync(f, id, request, Endpoint.Device("D2"), TransferSide.Unload);
        Assert.Equal(new OnPlate(Other, 1), f.Consumables.GetConsumable(new ConsumableId("A-1")).Location);
    }

    [Fact]
    public async Task 同じ設定で空いている置き場所がなければ出したステーションへ返し載っていたものは在庫に戻る()
    {
        var (f, request, loadedBy) = await HeldAsync((fixture, _) => SetAsync(fixture, Device, (1, 2, 1)));

        var (id, order) = Assert.Single(f.Dispatching.FromAgvOrders);
        Assert.Equal((loadedBy, P2, Endpoint.Station("S2"), TransportPriority.First), (order.LoadedBy, order.DestinationPanel, order.DestinationEndpoint, order.Priority));
        Assert.Equal([$"plate:{request}"], order.CargoRefs);
        Assert.Equal(TransportPurpose.ReturnFromAgv, f.Planning.DescribeTransports()[id].Purpose);

        f.Time.SetUtcNow(T0.AddMinutes(30));
        await TransferAsync(f, id, request, Endpoint.Station("S2"), TransferSide.Unload);

        Assert.Equal(new AtStation(S2), f.Consumables.GetConsumable(new ConsumableId("A-1")).Location);
        Assert.Null(f.Consumables.PlateRequest(request));
        Assert.Equal(2, f.Consumables.EmptyPlates(S2, Plate)); // 空のプレートの枚数は、ステーションの知らせを待つ
        Assert.Contains(f.Consumables.PlateNeeds(), n => n.Device == Device && n.Place == 1);
    }

    [Fact]
    public async Task 行けない装置は届け先にせずステーションにも行けなければ積んだまま待つ()
    {
        var (f, _, _) = await HeldAsync((fixture, loadedBy) =>
        {
            var here = new PanelId("X");
            fixture.Dispatching.AgvPanels[loadedBy] = here;
            fixture.Dispatching.Distances[(here, new PanelId("D"))] = null;
            fixture.Dispatching.Distances[(here, P2)] = null;
            return Task.CompletedTask;
        });

        Assert.Empty(f.Dispatching.FromAgvOrders);

        // ステーションへ行けるようになったら、次の判断で返す
        f.Dispatching.Distances[(new PanelId("X"), P2)] = 300;
        await f.Planning.ReplanAsync(None);
        Assert.Equal(Endpoint.Station("S2"), Assert.Single(f.Dispatching.FromAgvOrders).Order.DestinationEndpoint);
    }

    [Fact]
    public async Task 積んだままのプレートが届け先にも出したステーションにも行けなければ待っていることを1回知らせる()
    {
        var publisher = new RecordingPublisher();
        var (f, _, _) = await HeldAsync(
            (fixture, loadedBy) =>
            {
                var here = new PanelId("X");
                fixture.Dispatching.AgvPanels[loadedBy] = here;
                fixture.Dispatching.Distances[(here, new PanelId("D"))] = null;
                fixture.Dispatching.Distances[(here, P2)] = null;
                return Task.CompletedTask;
            },
            publisher);

        await f.Planning.ReplanAsync(None); // 2回判断しても、知らせるのは1回

        Assert.Empty(f.Dispatching.FromAgvOrders);
        var waiting = Assert.Single(publisher.Published.OfType<PlateTransportWaiting>());
        Assert.Equal((Device, 1, PlateWaitReason.HeldPlateUnreachable), (waiting.Device, waiting.Place, waiting.Reason));
    }

    // ---- プレートを回収する（PL-4a） ----

    /// <summary>D1 の置き場所1（優先度1）に、A-1 を載せたプレートを置いたところまで進める（S2 から出した）。</summary>
    private static async Task<ToolPlanningFixture> PlacedAsync(IEventPublisher? publisher = null)
    {
        var (f, request) = await RequestedAsync(publisher);
        await f.Consumables.ReportPlateMadeAsync(request, [new ConsumableId("A-1")], None);
        await f.Planning.ReplanAsync(None);
        var delivery = Assert.Single(f.Dispatching.Orders).Id;
        f.Dispatching.AssignAll();
        await TransferAsync(f, delivery, request, Endpoint.Station("S2"), TransferSide.Load);
        await TransferAsync(f, delivery, request, Endpoint.Device("D1"), TransferSide.Unload);
        await f.Planning.OnTransportCompletedAsync(new TransportCompleted(EventMetadata.CreateRoot("test", f.Time), delivery, ConsumablesService.Requester), None);
        Assert.Equal(new OnPlate(Device, 1), f.Consumables.GetConsumable(new ConsumableId("A-1")).Location);
        return f;
    }

    [Fact]
    public async Task 回収するプレートを積む途中で中断して取りやめたら消耗品の管理より先に知らせを受けても回収をもう一度頼まない()
    {
        var f = await PlacedAsync();
        await f.Consumables.ReportPlateRecoveryRequestedAsync(Device, 1, None);
        await f.Planning.ReplanAsync(None);
        var recovery = f.Dispatching.Orders[1].Id;
        f.Dispatching.AssignAll();
        var bus = new InProcessEvents();
        var subscriptions = bus.Subscriptions;
        ConsumablesSubscriptions.Register(subscriptions, f.Consumables);
        await bus.PublishAsync(new TransferPermissionRequested(EventMetadata.CreateRoot("test", f.Time), recovery, ConsumablesService.Requester, ["placed-plate:1:D1"], Endpoint.Device("D1"), TransferSide.Load), None);
        await bus.FlushAsync(None);

        // 搬送計画が先に受ける（消耗品の管理の購読は、まだ届いていない）
        await f.Planning.OnTransportCanceledAsync(new TransportCanceled(EventMetadata.CreateRoot("test", f.Time), recovery, ConsumablesService.Requester, new AgvSerialNumber("AG0001"), Loaded: false, CargoLost: true), None);

        Assert.Equal(2, f.Dispatching.Orders.Count); // 届けた搬送と、取りやめた回収だけ
        Assert.Equal(new LostLocation(), f.Consumables.GetConsumable(new ConsumableId("A-1")).Location);
    }

    [Fact]
    public async Task 回収すると決めたプレートを装置から出したステーションへ運ぶ搬送を頼む()
    {
        var f = await PlacedAsync();
        f.Time.SetUtcNow(T0.AddMinutes(40));
        await f.Consumables.ReportPlateRecoveryRequestedAsync(Device, 1, None);

        await f.Planning.ReplanAsync(None);
        await f.Planning.ReplanAsync(None); // 2回判断しても、頼むのは1回

        Assert.Equal(2, f.Dispatching.Orders.Count);
        var (id, order) = f.Dispatching.Orders[1];
        Assert.Equal(
            (new PanelId("D"), Endpoint.Device("D1"), P2, Endpoint.Station("S2"), new CarrierTypeId("plate"), TransportPriority.Rank(1), T0.AddMinutes(40)),
            (order.SourcePanel, order.SourceEndpoint, order.DestinationPanel, order.DestinationEndpoint, order.Carrier, order.Priority, order.NeededBy));
        Assert.Equal(["placed-plate:1:D1"], order.CargoRefs);
        var description = f.Planning.DescribeTransports()[id];
        Assert.Equal((TransportPurpose.Recovery, TransportMethod.Kanban), (description.Purpose, description.Method));
        Assert.Equal([new ConsumableId("A-1")], description.CargoIds);
        Assert.Equal(new PlateAtPlace(Plate, Device, 1), description.Plate);
    }

    [Fact]
    public async Task 加工部に取り込んでいるものがあるプレートの回収は戻るまで頼まず待っていることを1回知らせる()
    {
        var publisher = new RecordingPublisher();
        var f = await PlacedAsync(publisher);
        await f.Consumables.ReportTakenIntoProcessingAsync(Device, new ConsumableId("A-1"), None);
        await f.Consumables.ReportPlateRecoveryRequestedAsync(Device, 1, None);

        await f.Planning.ReplanAsync(None);
        await f.Planning.ReplanAsync(None);

        Assert.Single(f.Dispatching.Orders); // 届けた搬送だけ
        var waiting = Assert.Single(publisher.Published.OfType<PlateTransportWaiting>());
        Assert.Equal((Device, 1, PlateWaitReason.ItemsInProcessing), (waiting.Device, waiting.Place, waiting.Reason));

        await f.Consumables.ReportReturnedToPlateAsync(Device, new ConsumableId("A-1"), 1, None);
        await f.Planning.ReplanAsync(None);

        Assert.Equal(["placed-plate:1:D1"], f.Dispatching.Orders[1].Order.CargoRefs);
    }

    [Fact]
    public async Task 回収の搬送を積む前に取りやめたらまた頼み返す先に行けなければ頼まずに待つ()
    {
        var f = await PlacedAsync();
        await f.Consumables.ReportPlateRecoveryRequestedAsync(Device, 1, None);
        f.Dispatching.Distances[(new PanelId("D"), P1)] = null;
        f.Dispatching.Distances[(new PanelId("D"), P2)] = null;

        await f.Planning.ReplanAsync(None);
        Assert.Single(f.Dispatching.Orders); // 届けた搬送だけ。どのステーションにも行けないので、回収は頼まない

        f.Dispatching.Distances[(new PanelId("D"), P2)] = 200;
        await f.Planning.ReplanAsync(None);
        var first = f.Dispatching.Orders[1].Id;

        await f.Planning.OnTransportCanceledAsync(new TransportCanceled(EventMetadata.CreateRoot("test", f.Time), first, ConsumablesService.Requester, new AgvSerialNumber("AG0001"), Loaded: false), None);

        Assert.Equal(3, f.Dispatching.Orders.Count);
        Assert.Equal(["placed-plate:1:D1"], f.Dispatching.Orders[2].Order.CargoRefs);
    }

    [Fact]
    public async Task 回収するプレートを返すステーションにどこも行けなければ頼まずに待っていることを1回知らせる()
    {
        var publisher = new RecordingPublisher();
        var f = await PlacedAsync(publisher);
        await f.Consumables.ReportPlateRecoveryRequestedAsync(Device, 1, None);
        f.Dispatching.Distances[(new PanelId("D"), P1)] = null;
        f.Dispatching.Distances[(new PanelId("D"), P2)] = null;

        await f.Planning.ReplanAsync(None);
        await f.Planning.ReplanAsync(None);

        Assert.Single(f.Dispatching.Orders); // 届けた搬送だけ
        var waiting = Assert.Single(publisher.Published.OfType<PlateTransportWaiting>());
        Assert.Equal((Device, 1, PlateWaitReason.ReturnStationUnreachable), (waiting.Device, waiting.Place, waiting.Reason));
    }

    [Fact]
    public async Task 回収するプレートの種類を扱うステーションがなければ頼まずに返す先が決まらないと1回知らせる()
    {
        // プリカットボードはプレート PB で運ぶ。S1 も S2 もプリカットボードを扱わないので、返す先の候補がない
        var publisher = new RecordingPublisher();
        var f = await SetupAsync(publisher: publisher);
        var precutBoard = new VarietyId("PA");
        f.Consumables.RegisterPlateType(new PlateTypeSettings(new PlateTypeId("PB"), 5));
        f.Consumables.RegisterKind(new ConsumableKindSettings(ConsumableKind.PrecutBoard, new ProcessTypeId("カット"), new PlateCarriage(new PlateTypeId("PB"))));
        f.Consumables.RegisterVariety(precutBoard, ConsumableKind.PrecutBoard);
        await f.Consumables.SetStockerSettingAsync(
            Other,
            new Dictionary<VarietyId, int>(),
            new Dictionary<VarietyId, DevicePriority>(),
            new Dictionary<int, PlatePlaceSetting> { [1] = new PlatePlaceSetting(new Dictionary<VarietyId, int> { [precutBoard] = 1 }) },
            None);
        await f.Consumables.ReportPlateRecoveryRequestedAsync(Other, 1, None); // 装置は、置き場所1にプレートがあると言っている

        await f.Planning.ReplanAsync(None);
        await f.Planning.ReplanAsync(None);

        Assert.Empty(f.Dispatching.Orders);
        var waiting = Assert.Single(publisher.Published.OfType<PlateTransportWaiting>());
        Assert.Equal((Other, 1, PlateWaitReason.NoStationForKind), (waiting.Device, waiting.Place, waiting.Reason));
    }

    /// <summary>プレートの回収と、キャリアで運ぶ消耗品の回収（装置 D3 の設定にない GA。2往復ぶん）が、同じ判断で要るところまで進める。</summary>
    private static async Task<ToolPlanningFixture> WithRecoveriesAsync()
    {
        var f = await PlacedAsync();
        var grinderWheel = new VarietyId("GA");
        var stockerDevice = new DeviceSerialNumber("D3");
        f.Consumables.RegisterKind(new ConsumableKindSettings(ConsumableKind.GrinderWheel, new ProcessTypeId("カット"), new CarrierCarriage(new CarrierTypeId("X"), 2)));
        f.Consumables.RegisterVariety(grinderWheel, ConsumableKind.GrinderWheel);
        f.Consumables.RegisterStation(new StationLayout(new StationSerialNumber("S3"), new PanelId("P3"), [ConsumableKind.GrinderWheel]));
        f.Consumables.RegisterDevice(new DeviceLayout(stockerDevice, new PanelId("F"), SlotsPerStocker: [3]));
        foreach (var slot in new[] { 1, 2, 3 })
        {
            f.Consumables.RegisterConsumable(new ConsumableId($"G-{slot}"), grinderWheel, ConsumableKind.GrinderWheel, ConsumableCondition.New, new InStocker(stockerDevice, new SlotRef(1, slot)));
        }

        var inSetting = new VarietyId("GB");
        f.Consumables.RegisterVariety(inSetting, ConsumableKind.GrinderWheel);
        await f.Consumables.SetStockerSettingAsync(stockerDevice, new Dictionary<VarietyId, int> { [inSetting] = 0 }, None);
        await f.Consumables.ReportPlateRecoveryRequestedAsync(Device, 1, None);
        f.Dispatching.TransportBatches.Clear();
        return f;
    }

    [Fact]
    public async Task 同じ判断の回収とプレートの搬送はまとめて1回で配車に頼む()
    {
        // 配車は、頼まれるたびに全台の割り当てをやり直すので、1回にまとめる（R17。2026-12-21 にユーザーが決定）
        var f = await WithRecoveriesAsync();

        await f.Planning.ReplanAsync(None);

        Assert.Equal([3], f.Dispatching.TransportBatches);
        Assert.Equal(["G-1,G-2", "G-3", "placed-plate:1:D1"], f.Dispatching.Orders.Skip(1).Select(o => string.Join(",", o.Order.CargoRefs)));
        Assert.Equal(3, f.Planning.DescribeTransports().Count); // どれも、番号を取り違えずに覚えている
        Assert.Equal([new ConsumableId("A-1")], f.Planning.DescribeTransports()[f.Dispatching.Orders[^1].Id].CargoIds);
    }

    [Fact]
    public async Task まとめた頼みを配車が受け付けなければ全部の予約を戻し次の判断でまた全部を頼む()
    {
        var f = await WithRecoveriesAsync();
        f.Dispatching.FailRequests = true;

        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Planning.ReplanAsync(None));

        Assert.All(f.Consumables.ReadConsumables(), c => Assert.IsType<NoReservation>(c.Reservation));
        Assert.Empty(f.Planning.DescribeTransports());
        f.Dispatching.FailRequests = false;
        await f.Planning.ReplanAsync(None);
        Assert.Equal([3], f.Dispatching.TransportBatches);
    }

    [Fact]
    public async Task 判断が途中で失敗してもためた通信は送り頼んでいる途中の往復は忘れて次の判断でまた頼む()
    {
        // D1 の置き場所1にプレートがある。グラインダーホイール（AGV のキャリアで運ぶ種類）を扱うステーション S3 と、ストッカーのある装置 D3 を足す
        var f = await PlacedAsync();
        var grinderWheel = new VarietyId("GA");
        var grinderWheelStation = new StationSerialNumber("S3");
        var stockerDevice = new DeviceSerialNumber("D3");
        f.Consumables.RegisterKind(new ConsumableKindSettings(ConsumableKind.GrinderWheel, new ProcessTypeId("カット"), new CarrierCarriage(new CarrierTypeId("X"), 2)));
        f.Consumables.RegisterVariety(grinderWheel, ConsumableKind.GrinderWheel);
        f.Consumables.RegisterStation(new StationLayout(grinderWheelStation, new PanelId("P3"), [ConsumableKind.GrinderWheel]));
        f.Consumables.RegisterDevice(new DeviceLayout(stockerDevice, new PanelId("F"), SlotsPerStocker: [2]));
        f.Consumables.RegisterConsumable(new ConsumableId("P-1"), grinderWheel, ConsumableKind.GrinderWheel, ConsumableCondition.New, new AtStation(grinderWheelStation));
        await f.Consumables.SetStockerSettingAsync(stockerDevice, new Dictionary<VarietyId, int> { [grinderWheel] = 1 }, None); // P-1 を届ける往復ができる
        await SetAsync(f, Other, (1, 1, null)); // D2 の置き場所1のプレートを、S2 に頼むことになる（ためる通信）
        await f.Consumables.ReportPlateRecoveryRequestedAsync(Device, 1, None); // 判断の最後に、回収の搬送を配車に頼む
        f.Dispatching.FailRequests = true; // 配車が受け付けない

        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Planning.ReplanAsync(None));

        Assert.Equal([(S2, "D1", 1), (S2, "D2", 1)], Orders(f)); // ためた通信（プレートの頼み）は送った
        Assert.Empty(f.Stations.Picks); // 届ける往復は、ステーションに頼んでいない

        f.Dispatching.FailRequests = false;
        await f.Planning.ReplanAsync(None);

        Assert.Equal(2, f.Stations.PlateOrders.Count); // プレートの頼みは、2回出さない
        Assert.Single(f.Stations.Picks); // 頼んでいる途中の往復を忘れているので、また頼む
        Assert.Contains(f.Dispatching.ActiveOrders, o => o.CargoRefs.SequenceEqual(["P-1"]));
        Assert.Contains(f.Dispatching.ActiveOrders, o => o.CargoRefs.SequenceEqual(["placed-plate:1:D1"]));
    }

    [Fact]
    public async Task プレートを運ぶキャリアを決めていなければ頼まずに待っていることを1回知らせる()
    {
        var publisher = new RecordingPublisher();
        var f = await SetupAsync(plateCarrier: false, publisher);
        Stock(f, S2, "A-1");
        await f.Consumables.ReportEmptyPlatesAsync(S2, Plate, 1, ReportNumbers.Next(), None);
        await SetAsync(f, Device, (1, 1, 1));

        await f.Planning.ReplanAsync(None);
        await f.Planning.ReplanAsync(None);

        Assert.Empty(f.Stations.PlateOrders);
        var waiting = Assert.Single(publisher.Published.OfType<PlateTransportWaiting>());
        Assert.Equal((Device, 1, PlateWaitReason.CarrierNotSet), (waiting.Device, waiting.Place, waiting.Reason));
    }

    [Fact]
    public async Task プレートの受け渡しの途中で中断した置き場所は人が解くまで頼まずに待っていることを1回知らせ解いたら頼む()
    {
        var publisher = new RecordingPublisher();
        var (f, request) = await RequestedAsync(publisher);
        await f.Consumables.ReportPlateAnswerAsync(request, PlateAnswer.CanMake, None);
        await f.Planning.ReplanAsync(None);
        var delivery = Assert.Single(f.Dispatching.Orders).Id;
        f.Dispatching.AssignAll();
        var bus = new InProcessEvents();
        var subscriptions = bus.Subscriptions;
        ConsumablesSubscriptions.Register(subscriptions, f.Consumables);
        await bus.PublishAsync(new TransferPermissionRequested(EventMetadata.CreateRoot("test", f.Time), delivery, ConsumablesService.Requester, [PlateCargo.Of(request)], Endpoint.Station("S2"), TransferSide.Load), None);
        await bus.FlushAsync(None);

        await f.Planning.OnTransportCanceledAsync(new TransportCanceled(EventMetadata.CreateRoot("test", f.Time), delivery, ConsumablesService.Requester, new AgvSerialNumber("AG0001"), Loaded: false, CargoLost: true), None);
        await f.Planning.ReplanAsync(None);
        await f.Planning.ReplanAsync(None);

        Assert.Single(f.Stations.PlateOrders); // 確かめてくださいの置き場所には、頼まない
        var waiting = Assert.Single(publisher.Published.OfType<PlateTransportWaiting>());
        Assert.Equal((Device, 1, PlateWaitReason.PlaceNeedsCheck), (waiting.Device, waiting.Place, waiting.Reason));

        Assert.Equal(PlaceCheckResult.Resolved, await f.Consumables.ResolvePlaceCheckAsync(Device, 1, None));
        await f.Planning.ReplanAsync(None);

        Assert.Equal(2, f.Stations.PlateOrders.Count);
        Assert.Equal((Device, 1), (f.Stations.PlateOrders[1].Order.Device, f.Stations.PlateOrders[1].Order.Place));
    }

    [Fact]
    public async Task 設定が変わったあとにできたプレートは同じ設定で空いているほかの置き場所へ届ける()
    {
        var (f, request) = await RequestedAsync(); // D1 の置き場所1に DA を1個
        await SetAsync(f, Other, (1, 1, 2)); // D2 の置き場所1も DA を1個（優先度2）
        await SetAsync(f, Device, (1, 2, 1)); // D1 の置き場所1は、2個に変えた
        await f.Consumables.ReportPlateMadeAsync(request, [new ConsumableId("A-1")], None);

        await f.Planning.ReplanAsync(None);

        var order = Assert.Single(f.Dispatching.Orders, o => o.Order.CargoRefs.SequenceEqual([$"plate:{request}"])).Order;
        Assert.Equal((Endpoint.Device("D2"), TransportPriority.Rank(2)), (order.DestinationEndpoint, order.Priority));
        Assert.Equal((Other, 1), (f.Consumables.PlateRequest(request)!.Device, f.Consumables.PlateRequest(request)!.Place));
    }

    [Fact]
    public async Task 届けている途中の置き場所に記録にないプレートの指示が来たら届けるのを止める()
    {
        // AGV を割り当てる前：搬送を取りやめ、できたプレートはステーションに置いたまま頼みを終える（ほかに合う置き場所がない）
        var (f, request) = await RequestedAsync();
        await f.Consumables.ReportPlateMadeAsync(request, [new ConsumableId("A-1")], None);
        await f.Planning.ReplanAsync(None);
        var transport = Assert.Single(f.Dispatching.Orders).Id;

        await f.Consumables.ReportPlateRecoveryRequestedAsync(Device, 1, None); // 装置は、置き場所1にプレートがあると言っている
        await f.Planning.ReplanAsync(None);

        Assert.Equal([transport], f.Dispatching.Cancelled);
        Assert.Null(f.Consumables.PlateRequest(request));
        Assert.Contains(f.Dispatching.ActiveOrders, o => o.CargoRefs.SequenceEqual(["placed-plate:1:D1"])); // 記録にないプレートは、回収する

        // AGV を割り当てたあと：それでも取りやめる
        var (g, assigned) = await RequestedAsync();
        await g.Consumables.ReportPlateMadeAsync(assigned, [new ConsumableId("A-1")], None);
        await g.Planning.ReplanAsync(None);
        var moving = Assert.Single(g.Dispatching.Orders).Id;
        g.Dispatching.AssignAll();

        await g.Consumables.ReportPlateRecoveryRequestedAsync(Device, 1, None);
        await g.Planning.ReplanAsync(None);

        Assert.Equal([moving], g.Dispatching.CancelRequests);
    }

    [Fact]
    public async Task プレートを頼んだときと回収を頼んだときに選んだわけを公開する()
    {
        var publisher = new RecordingPublisher();
        var f = await PlacedAsync(publisher);
        await f.Consumables.ReportPlateRecoveryRequestedAsync(Device, 1, None);
        f.Dispatching.Distances[(new PanelId("D"), P2)] = 700;

        await f.Planning.ReplanAsync(None);

        var decided = publisher.Published.OfType<PlanningDecided>().ToArray();
        Assert.Contains(decided, d => d.Decision.StartsWith("プレート ", StringComparison.Ordinal) && d.Reason.StartsWith("S2 に頼む（選び方は近い順。装置まで 200mm", StringComparison.Ordinal));
        var recovery = Assert.Single(decided, d => d.Decision.Contains("を S2 へ回収する", StringComparison.Ordinal));
        Assert.Equal("S2 へ（載っている 1個のうち 1個を出したステーションで、候補のうち出した数がいちばん多い。700mm）", recovery.Reason);
        Assert.StartsWith("transport:", recovery.Metadata.CorrelationId, StringComparison.Ordinal);
    }

    // ---- 在庫の手入力（docs/domain/consumables.md「消耗品の在庫管理」） ----

    private static Task<ManualEntryResult> RegisterOnPlateAsync(ToolPlanningFixture f, string id) =>
        f.Planning.RegisterManuallyAsync(new ConsumableId(id), DicingBladeA, ConsumableCondition.New, new OnPlate(Device, 1), new OperatorName("tester"), None);

    [Fact]
    public async Task 回収にAGVを割り当て済みのプレートには手入力で入れられず載っているものも直したり消したりできない()
    {
        var f = await PlacedAsync();
        await f.Consumables.ReportPlateRecoveryRequestedAsync(Device, 1, None);
        await f.Planning.ReplanAsync(None);
        f.Dispatching.AssignAll();
        var a1 = new ConsumableId("A-1");
        Stock(f, S1, "B-1");

        Assert.Equal(ManualEntryResult.PlateInTransport, await RegisterOnPlateAsync(f, "M-1"));
        Assert.Equal(ManualEntryResult.PlateInTransport, await f.Planning.EditManuallyAsync(new ConsumableId("B-1"), DicingBladeA, ConsumableCondition.New, new OnPlate(Device, 1), new OperatorName("tester"), None));
        Assert.Equal(ManualEntryResult.InAssignedTransport, await f.Planning.EditManuallyAsync(a1, DicingBladeA, ConsumableCondition.Used, new AtStation(S1), new OperatorName("tester"), None));
        Assert.Equal(ManualEntryResult.InAssignedTransport, await f.Planning.DeleteManuallyAsync(a1, new OperatorName("tester"), None));

        Assert.Equal(new OnPlate(Device, 1), f.Consumables.GetConsumable(a1).Location);
        Assert.Equal(2, f.Dispatching.Orders.Count); // 届けた搬送と、回収の搬送（取りやめも、出し直しもしない）
    }

    [Fact]
    public async Task 割り当て前の回収は取りやめてから手入力で入れ入れたものも載せて回収を頼み直す()
    {
        var f = await PlacedAsync();
        await f.Consumables.ReportPlateRecoveryRequestedAsync(Device, 1, None);
        await f.Planning.ReplanAsync(None);
        var first = f.Dispatching.Orders[1].Id;

        Assert.Equal(ManualEntryResult.Saved, await RegisterOnPlateAsync(f, "M-1"));

        Assert.Contains(first, f.Dispatching.Cancelled);
        Assert.Equal(3, f.Dispatching.Orders.Count);
        Assert.Equal([new ConsumableId("A-1"), new ConsumableId("M-1")], f.Planning.DescribeTransports()[f.Dispatching.Orders[2].Id].CargoIds);
    }

    [Fact]
    public async Task 回収していないプレートなら搬送に触らずに手入力で入れられる()
    {
        var f = await PlacedAsync();

        Assert.Equal(ManualEntryResult.Saved, await RegisterOnPlateAsync(f, "M-1"));

        Assert.Single(f.Dispatching.Orders); // 届けた搬送だけ
        Assert.Equal(new OnPlate(Device, 1), f.Consumables.GetConsumable(new ConsumableId("M-1")).Location);
    }
}
