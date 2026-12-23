using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment;
using FlowHub.Equipment.Contracts;
using FlowHub.Map.Contracts;
using FlowHub.WorkPlanning.Contracts;
using FlowHub.WorkPlanning.Domain;
using FlowHub.Works.Contracts;

namespace FlowHub.WorkPlanning.Tests;

/// <summary>
/// 選び直しの判断（副作用のない計算）を、直に確かめるテスト：運ぶ先の種類ごとの扱い（<see cref="DestinationKind"/>）、
/// 運べるワークの仕分け（<see cref="WorkReplanner.Prepare"/>）、選んだ結果と待つわけ（<see cref="WorkReplanner.Decide"/>）、前に知らせたかの差分（<see cref="WorkReplanner.ToNotice"/>）。
/// </summary>
public class WorkReplannerTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 9, 9, 0, 0, TimeSpan.Zero);
    private static readonly LoaderSerialNumber Ld1 = new("LD0001");
    private static readonly DeviceSerialNumber Fr1 = new("FR0001");
    private static readonly DeviceSerialNumber Fr2 = new("FR0002");
    private static readonly DeviceSerialNumber Dc1 = new("DC0001");
    private static readonly CarrierTypeId Bare = new("bare-carrier");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static Recipe RecipeOf(params DeviceSerialNumber[][] steps) =>
        new(new RecipeId("R"), [.. steps.Select(step => new RecipeStep([.. step.Select(d => new RecipeStepDevice(d, new DeviceDataName("d")))]))]);

    /// <summary>レシピ（FR0001 か FR0002）→ DC0001 を指定した、ローダーの上のワーク。</summary>
    private static WorkRecord Work(string id, WorkForm form = WorkForm.Bare, int waitingSince = 0, WorkLocation? location = null) => new(
        new WorkNumber(long.Parse(id[(id.IndexOf('-', StringComparison.Ordinal) + 1)..], System.Globalization.CultureInfo.InvariantCulture)), // W-3 なら 3
        new WorkId(id),
        form,
        location ?? new OnLoader(Ld1),
        WorkEntrySource.Loader(Ld1),
        T0,
        T0.AddMinutes(waitingSince),
        new WorkDesignated(RecipeOf([Fr1, Fr2], [Dc1]), new WorkSizeId("12インチ"), WorkPriority.None, 0));

    /// <summary>LD0001 は L1、FR0001 は P1、FR0002 は P2 にある（DC0001 は登録にない）。</summary>
    private static TransferPlace? PlaceOf(WorkAcceptor acceptor) => acceptor switch
    {
        LoaderAcceptor { SerialNumber: var l } when l == Ld1 => new TransferPlace(new PanelId("L1"), "loader:LD0001"),
        DeviceAcceptor { SerialNumber: var d } when d == Fr1 => new TransferPlace(new PanelId("P1"), "device:FR0001"),
        DeviceAcceptor { SerialNumber: var d } when d == Fr2 => new TransferPlace(new PanelId("P2"), "device:FR0002"),
        _ => null,
    };

    private static WorkCarrier CarrierFor(WorkForm form) => form == WorkForm.Bare ? WorkCarrier.Of(Bare) : WorkCarrier.NotSet;

    // ---- 運ぶ先の種類 ----

    [Fact]
    public async Task 運ぶ先の種類ごとにシリアルナンバーと受け渡しパネルを答え登録になければないとする()
    {
        var equipment = InMemoryEquipment.Create();
        var panels = new HashSet<PanelId> { new("P1"), new("L1") };
        Assert.Equal(RegistrationResult.Saved, await equipment.AddAsync(new DeviceRegistration(Fr1, new PanelId("P1"), new DeviceKind("FR")), panels, Token));
        Assert.Equal(RegistrationResult.Saved, await equipment.AddAsync(new LoaderRegistration(Ld1, new PanelId("L1"), new LoaderKind("LD")), panels, Token));

        Assert.Equal("FR0001", DestinationKind.Of(WorkAcceptor.Device(Fr1)).SerialNumber);
        Assert.Equal("LD0001", DestinationKind.Of(WorkAcceptor.Loader(Ld1)).SerialNumber);
        Assert.Equal(new TransferPlace(new PanelId("P1"), TransferPartnerReference.Of(Fr1)), DestinationKind.Of(WorkAcceptor.Device(Fr1)).PlaceIn(equipment));
        Assert.Equal(new TransferPlace(new PanelId("L1"), TransferPartnerReference.Of(Ld1)), DestinationKind.Of(WorkAcceptor.Loader(Ld1)).PlaceIn(equipment));
        Assert.Null(DestinationKind.Of(WorkAcceptor.Device(Dc1)).PlaceIn(equipment));
    }

    [Fact]
    public void ワークのいる場所はローダーか装置の上の相手でAGVの中と所在不明は例外にする()
    {
        Assert.Equal(WorkAcceptor.Loader(Ld1), DestinationKind.At(new OnLoader(Ld1)));
        Assert.Equal(WorkAcceptor.Device(Fr1), DestinationKind.At(new OnDevice(Fr1, DeviceWorkPhase.Finished)));
        Assert.Throws<ArgumentOutOfRangeException>(() => DestinationKind.At(new InAgv(new TransportId(1))));
        Assert.Throws<ArgumentOutOfRangeException>(() => DestinationKind.At(new WorkLocationUnknown(WorkLostReason.IdMismatch)));
    }

    // ---- 仕分け ----

    [Fact]
    public void 予約のないワークと知らせだけを使いキャリアの種類といる場所がわからないワークは待つわけを付ける()
    {
        var reserved = Work("W-1");
        var noCarrier = Work("W-2", WorkForm.Framed);
        var unregistered = Work("W-3", location: new OnLoader(new LoaderSerialNumber("LD0009")));
        var movable = Work("W-4");
        var processing = Work("W-5", location: new OnDevice(Fr1, DeviceWorkPhase.Processing)); // 運ぶのを待っていない

        var input = WorkReplanner.Prepare(
            [reserved, noCarrier, unregistered, movable, processing],
            [new WorkReservation(reserved.Id, WorkAcceptor.Device(Fr1))],
            [new AcceptanceSignal(WorkAcceptor.Device(Fr1), T0), new AcceptanceSignal(WorkAcceptor.Device(Fr2), T0.AddMinutes(1))],
            CarrierFor,
            PlaceOf);

        Assert.Equal([new MovableWork(movable, Bare, new TransferPlace(new PanelId("L1"), "loader:LD0001"))], input.Movable);
        Assert.Equal([new DestinationPull(WorkAcceptor.Device(Fr2), T0.AddMinutes(1))], input.Pulls); // FR0001 の知らせは予約してある
        Assert.Equal(
            [new WaitingReason(noCarrier.Id, WorkTransportWaitingReason.CarrierNotSet), new WaitingReason(unregistered.Id, WorkTransportWaitingReason.PlaceNotRegistered)],
            input.Waiting);
    }

    [Fact]
    public void 距離は運べるワークの受け入れできる運ぶ先にだけ見積もる()
    {
        var input = WorkReplanner.Prepare(
            [Work("W-1"), Work("W-2")],
            [],
            [new AcceptanceSignal(WorkAcceptor.Device(Fr2), T0), new AcceptanceSignal(WorkAcceptor.Device(Dc1), T0)],
            CarrierFor,
            PlaceOf);

        Assert.Equal(
            [
                new DistanceQuery(new WorkId("W-1"), WorkAcceptor.Device(Fr2), new PanelId("L1"), Bare),
                new DistanceQuery(new WorkId("W-2"), WorkAcceptor.Device(Fr2), new PanelId("L1"), Bare),
            ],
            input.DistanceQueries());
    }

    // ---- 選んだ結果 ----

    [Fact]
    public void 選んだ搬送には運ぶワークの仕分けを添え行けないワークは仕分けの待つわけのあとに加える()
    {
        var input = WorkReplanner.Prepare(
            [Work("W-1", waitingSince: 0), Work("W-2", waitingSince: 1), Work("W-3", WorkForm.Framed)],
            [],
            [new AcceptanceSignal(WorkAcceptor.Device(Fr1), T0)],
            CarrierFor,
            PlaceOf);

        var decision = WorkReplanner.Decide(input, (work, _) => work == new WorkId("W-1") ? TravelDistance.Unreachable : TravelDistance.Of(500));

        var (trip, movable) = Assert.Single(decision.Trips);
        Assert.Equal((new WorkId("W-2"), WorkAcceptor.Device(Fr1), 500), (trip.Work, trip.Destination, trip.DistanceMillimeters));
        Assert.Equal(new WorkId("W-2"), movable.Record.Id);
        Assert.Equal(
            [new WaitingReason(new WorkId("W-3"), WorkTransportWaitingReason.CarrierNotSet), new WaitingReason(new WorkId("W-1"), WorkTransportWaitingReason.DestinationsUnreachable)],
            decision.Waiting);
    }

    [Fact]
    public void 受け入れできる運ぶ先がないだけのふつうの待ちには待つわけを付けない()
    {
        var input = WorkReplanner.Prepare([Work("W-1")], [], [], CarrierFor, PlaceOf);

        var decision = WorkReplanner.Decide(input, (_, _) => TravelDistance.Of(1));

        Assert.Empty(decision.Trips);
        Assert.Empty(decision.Waiting);
    }

    [Fact]
    public async Task 指定のないワークが運べるワークに混じっていたら例外にする()
    {
        // 指定を待っている進み具合は、外からは作れないので、入庫しただけのワークから取る
        var site = await WorkPlanningSite.CreateAsync(T0, carriers: true, Token);
        await site.Ledger.ReportEnteredAsync(Ld1, ReadWorkId.Of(new WorkId("W-2")), Token);
        var awaiting = Work("W-1") with { Stage = site.Ledger.Works().Single(w => w.Id == new WorkId("W-2")).Stage };
        Assert.IsType<AwaitingDesignation>(awaiting.Stage);
        var input = new ReplanInput([new MovableWork(awaiting, Bare, new TransferPlace(new PanelId("L1"), "loader:LD0001"))], [], []);

        Assert.Throws<InvalidOperationException>(() => WorkReplanner.Decide(input, (_, _) => TravelDistance.Of(1)));
    }

    // ---- 前に知らせたかの差分 ----

    [Fact]
    public void 待つわけは待ち始めたときとわけが変わったときだけ知らせる()
    {
        var noticed = new Dictionary<WorkId, WorkTransportWaitingReason>
        {
            [new WorkId("W-1")] = WorkTransportWaitingReason.CarrierNotSet,
            [new WorkId("W-2")] = WorkTransportWaitingReason.CarrierNotSet,
            [new WorkId("W-9")] = WorkTransportWaitingReason.PlaceNotRegistered, // もう待っていない（忘れる）
        };

        var notices = WorkReplanner.ToNotice(
            noticed,
            [
                new WaitingReason(new WorkId("W-1"), WorkTransportWaitingReason.CarrierNotSet), // 前と同じ
                new WaitingReason(new WorkId("W-2"), WorkTransportWaitingReason.DestinationsUnreachable), // わけが変わった
                new WaitingReason(new WorkId("W-3"), WorkTransportWaitingReason.PlaceNotRegistered), // 待ち始めた
            ]);

        Assert.Equal(
            [new WaitingReason(new WorkId("W-2"), WorkTransportWaitingReason.DestinationsUnreachable), new WaitingReason(new WorkId("W-3"), WorkTransportWaitingReason.PlaceNotRegistered)],
            notices);
    }
}
