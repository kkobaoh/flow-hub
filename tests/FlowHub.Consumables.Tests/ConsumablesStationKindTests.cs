using FlowHub.BuildingBlocks;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Consumables.Application;
using FlowHub.Consumables.Contracts;
using FlowHub.Consumables.Domain;
using FlowHub.Dispatching.Contracts;
using FlowHub.Map;
using FlowHub.Map.Contracts;
using FlowHub.Equipment.Contracts;

namespace FlowHub.Consumables.Tests;

/// <summary>
/// ステーションの扱える消耗品の種類のテスト（docs/domain/consumables.md「ステーション」）。
/// </summary>
public class ConsumablesStationKindTests
{
    private static readonly StationSerialNumber DicingBladeStation = new("SD");
    private static readonly StationSerialNumber GrinderWheelStation = new("SG");
    private static readonly ProcessTypeId Cut = new("カット");
    private static readonly ProcessTypeId Peel = new("ピール");
    private static readonly VarietyId DicingBladeA = new("DA");
    private static readonly VarietyId PrecutBoardA = new("PA");
    private static readonly VarietyId GrinderWheelA = new("GA");
    private static readonly IReadOnlySet<PanelId> Panels = new HashSet<PanelId> { new("PSC"), new("PSP") };
    private static readonly CancellationToken None = CancellationToken.None;

    /// <summary>ダイシングブレードとプリカットボードを扱うステーション SD と、グラインダーホイールを扱うステーション SG。品種 DA はダイシングブレード、PA はプリカットボード、GA はグラインダーホイール。</summary>
    private static ConsumablesService Setup()
    {
        var service = ConsumablesFixture.Create();
        service.RegisterStation(new StationLayout(DicingBladeStation, new PanelId("PSC"), [ConsumableKind.PrecutBoard, ConsumableKind.DicingBlade]));
        service.RegisterStation(new StationLayout(GrinderWheelStation, new PanelId("PSP"), [ConsumableKind.GrinderWheel]));
        service.RegisterProcessType(Cut);
        service.RegisterProcessType(Peel);
        service.RegisterPlateType(new PlateTypeSettings(new PlateTypeId("PL"), 5));
        service.RegisterKind(new ConsumableKindSettings(ConsumableKind.DicingBlade, Cut, new PlateCarriage(new PlateTypeId("PL"))));
        service.RegisterKind(new ConsumableKindSettings(ConsumableKind.PrecutBoard, Cut, new PlateCarriage(new PlateTypeId("PL"))));
        service.RegisterKind(new ConsumableKindSettings(ConsumableKind.GrinderWheel, Peel, new CarrierCarriage(new CarrierTypeId("X"), 1)));
        service.RegisterVariety(DicingBladeA, ConsumableKind.DicingBlade);
        service.RegisterVariety(PrecutBoardA, ConsumableKind.PrecutBoard);
        service.RegisterVariety(GrinderWheelA, ConsumableKind.GrinderWheel);
        return service;
    }

    [Fact]
    public void 扱える消耗品の種類は1つ以上で運び方が同じものだけをコードで決めた順に持つ()
    {
        Assert.Throws<ArgumentException>(() => new StationLayout(DicingBladeStation, new PanelId("PSC"), []));
        Assert.Throws<ArgumentException>(() => new StationLayout(DicingBladeStation, new PanelId("PSC"), [ConsumableKind.DicingBlade, ConsumableKind.GrinderWheel]));

        var layout = new StationLayout(DicingBladeStation, new PanelId("PSC"), [ConsumableKind.PrecutBoard, ConsumableKind.DicingBlade, ConsumableKind.PrecutBoard]);

        Assert.Equal([ConsumableKind.DicingBlade, ConsumableKind.PrecutBoard], layout.Kinds);
        Assert.True(layout.Handles(ConsumableKind.PrecutBoard));
        Assert.False(layout.Handles(ConsumableKind.GrinderWheel));
        Assert.Equal(new StationLayout(DicingBladeStation, new PanelId("PSC"), [ConsumableKind.DicingBlade, ConsumableKind.PrecutBoard]), layout);
    }

    [Fact]
    public void 構成に扱える消耗品の種類を出す()
    {
        var service = Setup();

        var stations = service.ReadConfiguration().Stations;

        Assert.Equal([ConsumableKind.DicingBlade, ConsumableKind.PrecutBoard], stations.Single(s => s.Station == DicingBladeStation).Kinds);
        Assert.Equal([ConsumableKind.GrinderWheel], stations.Single(s => s.Station == GrinderWheelStation).Kinds);
    }

    [Fact]
    public async Task 外す種類のものがステーションにあれば変更を断りなければ変えられる()
    {
        var service = Setup();
        service.RegisterConsumable(new ConsumableId("C-1"), DicingBladeA, ConsumableKind.DicingBlade, ConsumableCondition.New, new AtStation(DicingBladeStation));

        var withoutDicingBlade = await service.UpdateStationAsync(new StationLayout(DicingBladeStation, new PanelId("PSC"), [ConsumableKind.PrecutBoard]), Panels, None);
        var withoutStone = await service.UpdateStationAsync(new StationLayout(DicingBladeStation, new PanelId("PSC"), [ConsumableKind.DicingBlade]), Panels, None);

        Assert.Equal(ConfigurationChangeResult.InUse, withoutDicingBlade);
        Assert.Equal(ConfigurationChangeResult.Saved, withoutStone);
        Assert.Equal([ConsumableKind.DicingBlade], service.ReadConfiguration().Stations.Single(s => s.Station == DicingBladeStation).Kinds);
    }

    [Fact]
    public async Task 扱えない種類の消耗品を読み取ったら受け付けて要確認にする()
    {
        var service = Setup();
        service.RegisterExpectedArrival(new ConsumableId("P-1"), GrinderWheelA);
        service.RegisterExpectedArrival(new ConsumableId("C-1"), DicingBladeA);
        service.RegisterConsumable(new ConsumableId("P-2"), GrinderWheelA, ConsumableKind.GrinderWheel, ConsumableCondition.New, new AtStation(GrinderWheelStation));

        await service.ReportReadAtStationAsync(DicingBladeStation, new ConsumableId("P-1"), None);
        await service.ReportReadAtStationAsync(DicingBladeStation, new ConsumableId("C-1"), None);
        await service.ReportReadAtStationAsync(DicingBladeStation, new ConsumableId("P-2"), None);

        var p1 = service.GetConsumable(new ConsumableId("P-1"));
        Assert.Equal((new AtStation(DicingBladeStation), NeedsCheckReason.UnhandledKind), (p1.Location, p1.Check));
        Assert.Equal(NeedsCheckReason.NotNeeded, service.GetConsumable(new ConsumableId("C-1")).Check);
        Assert.Equal(NeedsCheckReason.UnhandledKind, service.GetConsumable(new ConsumableId("P-2")).Check);
    }

    [Fact]
    public async Task ステーションの選び方は既定で装置から近い順で変えると構成に出る()
    {
        var service = Setup();
        Assert.Equal(StationSelectionRule.Nearest, service.ReadConfiguration().StationSelection);

        var result = await service.SetStationSelectionAsync(StationSelectionRule.Oldest, None);

        Assert.Equal(ConfigurationChangeResult.Saved, result);
        Assert.Equal(StationSelectionRule.Oldest, service.StationSelection);
        Assert.Equal(StationSelectionRule.Oldest, service.ReadConfiguration().StationSelection);
    }

    [Fact]
    public async Task 消耗品を出したステーションを覚えステーションにあるあいだと記録にないものはわからない()
    {
        var service = Setup();
        service.RegisterConsumable(new ConsumableId("P-1"), GrinderWheelA, ConsumableKind.GrinderWheel, ConsumableCondition.New, new AtStation(GrinderWheelStation));
        service.RegisterConsumable(new ConsumableId("P-2"), GrinderWheelA, ConsumableKind.GrinderWheel, ConsumableCondition.New, new AtStation(GrinderWheelStation));
        var transport = new TransportId(1);
        await service.OnTransferPermissionRequestedAsync(
            new TransferPermissionRequested(EventMetadata.CreateRoot("test", TimeProvider.System), transport, ConsumablesService.Requester, ["P-1"], Endpoints.Station(GrinderWheelStation), TransferSide.Load),
            None);

        await service.ReportTransferCompletedAsync(transport, [new ConsumableId("P-1")], None);

        Assert.Equal(ConsumableOrigin.From(GrinderWheelStation), service.OriginOf(new ConsumableId("P-1")));
        Assert.Equal(ConsumableOrigin.Unknown, service.OriginOf(new ConsumableId("P-2")));
        Assert.Equal(ConsumableOrigin.Unknown, service.OriginOf(new ConsumableId("Z-9")));
    }

    [Fact]
    public async Task プレートを運ぶキャリアの種類は決めるまでなく決めたらキャリアの種類の候補にも入る()
    {
        var service = Setup();
        Assert.Equal(PlateCarrier.NotSet, service.ReadConfiguration().PlateCarrier);

        var result = await service.SetPlateCarrierAsync(new CarrierTypeId("plate-carrier"), None);

        Assert.Equal(ConfigurationChangeResult.Saved, result);
        Assert.Equal(PlateCarrier.Of(new CarrierTypeId("plate-carrier")), service.ReadConfiguration().PlateCarrier);
        Assert.Equal([new CarrierTypeId("X"), new CarrierTypeId("plate-carrier")], service.CarrierTypes);
    }

    [Fact]
    public async Task 空のプレートの枚数はステーションの知らせを正としプレートの種類ごとに出す()
    {
        var service = Setup();
        var plate = new PlateTypeId("PL");

        await service.ReportEmptyPlatesAsync(DicingBladeStation, plate, 3, ReportNumbers.Next(), None);
        await service.ReportEmptyPlatesAsync(DicingBladeStation, plate, 2, ReportNumbers.Next(), None);

        Assert.Equal(2, service.EmptyPlates(DicingBladeStation, plate));
        Assert.Equal(0, service.EmptyPlates(GrinderWheelStation, plate));
        Assert.Equal([new EmptyPlateCount(DicingBladeStation, 2)], service.ReadConfiguration().PlateTypes.Single().EmptyPlates);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => service.ReportEmptyPlatesAsync(DicingBladeStation, plate, -1, ReportNumbers.Next(), None));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ReportEmptyPlatesAsync(DicingBladeStation, new PlateTypeId("NONE"), 1, ReportNumbers.Next(), None));
    }

    // ---- 空のプレートの知らせの番号 ----

    [Fact]
    public async Task 最後に受け入れた番号以下の空のプレートの知らせは捨てて何も変えない()
    {
        var service = Setup();
        var plate = new PlateTypeId("PL");

        Assert.Equal(EmptyPlatesReportResult.Accepted, await service.ReportEmptyPlatesAsync(DicingBladeStation, plate, 3, EmptyPlatesReportNumber.From(5), None));
        Assert.Equal(EmptyPlatesReportResult.Stale, await service.ReportEmptyPlatesAsync(DicingBladeStation, plate, 1, EmptyPlatesReportNumber.From(5), None)); // 重なった
        Assert.Equal(EmptyPlatesReportResult.Stale, await service.ReportEmptyPlatesAsync(DicingBladeStation, plate, 1, EmptyPlatesReportNumber.From(4), None)); // 古い
        Assert.Equal(3, service.EmptyPlates(DicingBladeStation, plate));

        Assert.Equal(EmptyPlatesReportResult.Accepted, await service.ReportEmptyPlatesAsync(DicingBladeStation, plate, 2, EmptyPlatesReportNumber.From(7), None)); // 飛んでもよい
        Assert.Equal(2, service.EmptyPlates(DicingBladeStation, plate));
    }

    [Fact]
    public async Task 空のプレートの知らせの番号はステーションごとに数えプレートの種類はまたぐ()
    {
        var service = Setup();
        var plate = new PlateTypeId("PL");
        var other = new PlateTypeId("PL2");
        service.RegisterPlateType(new PlateTypeSettings(other, 5));
        await service.ReportEmptyPlatesAsync(DicingBladeStation, plate, 3, EmptyPlatesReportNumber.From(5), None);

        Assert.Equal(EmptyPlatesReportResult.Accepted, await service.ReportEmptyPlatesAsync(GrinderWheelStation, plate, 1, EmptyPlatesReportNumber.From(1), None)); // 記録がなければ何番でも
        Assert.Equal(EmptyPlatesReportResult.Stale, await service.ReportEmptyPlatesAsync(DicingBladeStation, other, 1, EmptyPlatesReportNumber.From(3), None));
        Assert.Equal(0, service.EmptyPlates(DicingBladeStation, other));
    }

    [Fact]
    public async Task 振り直しの印の知らせはいつでも受け入れて次は何番でも受け入れる()
    {
        var service = Setup();
        var plate = new PlateTypeId("PL");
        await service.ReportEmptyPlatesAsync(DicingBladeStation, plate, 3, EmptyPlatesReportNumber.From(5), None);

        Assert.Equal(EmptyPlatesReportResult.Accepted, await service.ReportEmptyPlatesAsync(DicingBladeStation, plate, 1, EmptyPlatesReportNumber.Restart, None));
        Assert.Equal(EmptyPlatesReportResult.Accepted, await service.ReportEmptyPlatesAsync(DicingBladeStation, plate, 2, EmptyPlatesReportNumber.From(1), None));
        Assert.Equal(EmptyPlatesReportResult.Accepted, await service.ReportEmptyPlatesAsync(DicingBladeStation, plate, 4, EmptyPlatesReportNumber.Restart, None)); // 続いても受け入れる
        Assert.Equal(4, service.EmptyPlates(DicingBladeStation, plate));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-2)]
    public void 空のプレートの知らせの番号は1以上か振り直しの印にする(long value) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => EmptyPlatesReportNumber.From(value));

    [Fact]
    public void 通信の負の1は振り直しの印にする() =>
        Assert.Same(EmptyPlatesReportNumber.Restart, EmptyPlatesReportNumber.From(-1));
}
