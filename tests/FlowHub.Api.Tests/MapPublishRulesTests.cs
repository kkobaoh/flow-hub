using FlowHub.Api.Composition;
using FlowHub.Map.Contracts;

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
        var problems = MapPublishRules.EquipmentProblems(Map(), [new TransferPartnerPlace("装置", "AA0001", new PanelId("T1")), new TransferPartnerPlace("ローダー", "LD0001", new PanelId("SP"))]);

        Assert.Empty(problems);
    }

    [Fact]
    public void 受け渡しパネルが新しい版にないか受け渡しパネルでない相手を装置もステーションもローダーも問題にする()
    {
        var problems = MapPublishRules.EquipmentProblems(Map(),
        [
            new TransferPartnerPlace("装置", "AA0001", new PanelId("X")),
            new TransferPartnerPlace("ステーション", "ST0001", new PanelId("A")),
            new TransferPartnerPlace("ローダー", "LD0001", new PanelId("LD")),
        ]);

        Assert.Equal(
            [
                "装置 AA0001 の受け渡しパネル X が、この版にないか、受け渡しパネルではありません。消耗品の構成で受け渡しパネルを変えるか、装置を消してください。",
                "ステーション ST0001 の受け渡しパネル A が、この版にないか、受け渡しパネルではありません。消耗品の構成で受け渡しパネルを変えるか、ステーションを消してください。",
                "ローダー LD0001 の受け渡しパネル LD が、この版にないか、受け渡しパネルではありません。消耗品の構成で受け渡しパネルを変えるか、ローダーを消してください。",
            ],
            problems);
    }
}