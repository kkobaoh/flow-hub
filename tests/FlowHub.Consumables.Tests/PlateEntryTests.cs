using FlowHub.Consumables.Contracts;
using FlowHub.Consumables.Domain;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.Map.Contracts;

namespace FlowHub.Consumables.Tests;

/// <summary>
/// 手入力で、プレートの置き場所に入れられるかの判断のテスト（docs/domain/consumables.md「消耗品の在庫管理」）。
/// </summary>
public class PlateEntryTests
{
    private static readonly PlateTypeId Plate = new("PL");
    private static readonly ConsumableKindSettings Blade = new(ConsumableKind.DicingBlade, new ProcessTypeId("カット"), new PlateCarriage(Plate));

    private static ManualEntryResult? Refusal(
        PlateTypeId? plate, bool needsCheck = false, ConsumableKindSettings? kind = null, ConsumableKind?[]? others = null, bool staying = false) =>
        PlateEntry.Refusal(plate, needsCheck, kind ?? Blade, others ?? [], _ => 2, staying);

    [Fact]
    public void プレートがあり種類が合い空きがあれば入れられる()
    {
        Assert.Null(Refusal(Plate));
        Assert.Null(Refusal(Plate, others: [ConsumableKind.DicingBlade])); // 2個まで載るプレートの、2個め
    }

    [Fact]
    public void プレートがない置き場所と確認を待っている置き場所は断る()
    {
        Assert.Equal(ManualEntryResult.NoPlateAtPlace, Refusal(plate: null));
        Assert.Equal(ManualEntryResult.PlaceNeedsCheck, Refusal(plate: null, needsCheck: true));
        Assert.Equal(ManualEntryResult.PlaceNeedsCheck, Refusal(Plate, needsCheck: true));
    }

    [Fact]
    public void プレートの種類に合わない品種は断る()
    {
        Assert.Equal(ManualEntryResult.PlateTypeMismatch, Refusal(new PlateTypeId("ほか")));
        Assert.Equal(
            ManualEntryResult.PlateTypeMismatch,
            Refusal(Plate, kind: new ConsumableKindSettings(ConsumableKind.GrinderWheel, new ProcessTypeId("ピール"), new CarrierCarriage(new CarrierTypeId("X"), 1))));
    }

    [Fact]
    public void 違う消耗品の種類が載っているプレートは断り種類のわからないものは混ざっているとしない()
    {
        Assert.Equal(ManualEntryResult.PlateMixedKinds, Refusal(Plate, others: [ConsumableKind.PrecutBoard]));
        Assert.Null(Refusal(Plate, others: [null]));
    }

    [Fact]
    public void 一枚に載る個数まで載っているプレートは断る()
    {
        Assert.Equal(ManualEntryResult.PlateFull, Refusal(Plate, others: [ConsumableKind.DicingBlade, null])); // 種類のわからないものも数える
    }

    [Fact]
    public void もうそこにあるものを直すだけなら確認待ちと個数は見ないが種類は見る()
    {
        Assert.Null(Refusal(Plate, needsCheck: true, others: [ConsumableKind.DicingBlade, ConsumableKind.DicingBlade], staying: true));
        Assert.Equal(ManualEntryResult.PlateTypeMismatch, Refusal(new PlateTypeId("ほか"), staying: true));
        Assert.Equal(ManualEntryResult.PlateMixedKinds, Refusal(Plate, others: [ConsumableKind.PrecutBoard], staying: true));
    }
}
