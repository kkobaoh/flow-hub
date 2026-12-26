using FlowHub.Api.Composition;
using FlowHub.Map.Contracts;
using FlowHub.Traffic.Contracts;

namespace FlowHub.Api.Tests;

/// <summary>マップを公開するときの、受け渡す相手の受け渡しパネルの確かめ（docs/domain/traffic.md「パネルとマップ」）のテスト。</summary>
public class MapPublishRulesTests
{
    private static MapSnapshot Map() => MapSnapshot.Create(
        [
            new Panel(new PanelId("A"), PanelType.Normal, false),
            new Panel(new PanelId("T1"), PanelType.Transfer, false),
            new Panel(new PanelId("SP"), PanelType.SpecialTransfer, false) { CarrierLoweringHeading = LoweringHeading.At(new Heading(0)) },
        ],
        [
            new Connection(new PanelId("A"), new PanelId("T1"), 800, new Heading(0), OneWay: false),
            new Connection(new PanelId("A"), new PanelId("SP"), 800, new Heading(90), OneWay: false),
        ]).Snapshot!;

    [Fact]
    public void 受け渡しパネルが新しい版にある相手は問題にしない()
    {
        var problems = MapPublishRules.EquipmentProblems(Map(), [new TransferPartnerPlace(new("装置", "device"), "AA0001", new PanelId("T1")), new TransferPartnerPlace(new("ローダー", "loader"), "LD0001", new PanelId("SP"))]);

        Assert.Empty(problems);
    }

    [Fact]
    public void 受け渡しパネルが新しい版にないか受け渡しパネルでない相手を装置もステーションもローダーも問題にする()
    {
        var problems = MapPublishRules.EquipmentProblems(Map(),
        [
            new TransferPartnerPlace(new("装置", "device"), "AA0001", new PanelId("X")),
            new TransferPartnerPlace(new("ステーション", "station"), "ST0001", new PanelId("A")),
            new TransferPartnerPlace(new("ローダー", "loader"), "LD0001", new PanelId("LD")),
        ]);

        Assert.Equal(
            [
                "装置 AA0001 の受け渡しパネル X が、この版にないか、受け渡しパネルではありません。消耗品の構成で受け渡しパネルを変えるか、装置を消してください。",
                "ステーション ST0001 の受け渡しパネル A が、この版にないか、受け渡しパネルではありません。消耗品の構成で受け渡しパネルを変えるか、ステーションを消してください。",
                "ローダー LD0001 の受け渡しパネル LD が、この版にないか、受け渡しパネルではありません。消耗品の構成で受け渡しパネルを変えるか、ローダーを消してください。",
            ],
            problems.Select(problem => problem.Japanese));
    }

    private static AgvView Agv(string id, string at, AgvState state = AgvState.Idle) =>
        new(new AgvSerialNumber(id), AgvPosition.At(new PanelId(at), new Heading(0)), state, CarrierRaised: true, CumulativeDistanceMm: 0);

    [Fact]
    public void 走っているAGVと途中で止まって指示が残っているAGVがいれば公開しない()
    {
        var onTheWay = MapPublishRules.AgvsOnTheWay(
        [
            Agv("AG0003", "A", AgvState.EmergencyStopped) with { HasUnfinishedCommands = true },
            Agv("AG0001", "A", AgvState.Moving),
            Agv("AG0002", "A", AgvState.EmergencyStopped),
            Agv("AG0004", "A"),
        ]);

        Assert.Equal(["AG0001", "AG0003"], onTheWay);
    }

    [Fact]
    public void AGVがいるパネルとこれから使うパネルが新しい版になければ問題にする()
    {
        var problems = MapPublishRules.AgvProblems(Map(),
        [
            Agv("AG0003", "A") with { PanelsInUse = [new PanelId("A"), new PanelId("T1")] },
            Agv("AG0002", "A") with { PanelsInUse = [new PanelId("A"), new PanelId("Y")] },
            Agv("AG0001", "X") with { PanelsInUse = [new PanelId("X")] },
            new AgvView(new AgvSerialNumber("AG0004"), AgvPosition.Unknown, AgvState.Idle, CarrierRaised: true, CumulativeDistanceMm: 0),
        ]);

        Assert.Equal(
            [
                "AGV AG0001 がいるパネル X が、この版にありません。先に AGV をこの版にあるパネルへ動かすか、AGV の登録から外してください。",
                "AGV AG0002 が使うことになっているパネル Y（行き先か、予約しているパネル）が、この版にありません。先に AGV を着かせるか、位置リセットするか、ロックして行き先をなくしてください。",
            ],
            problems.Select(problem => problem.Japanese));
    }
}
