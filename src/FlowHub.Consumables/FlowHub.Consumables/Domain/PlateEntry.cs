using FlowHub.Consumables.Contracts;
using FlowHub.Equipment.Contracts;

namespace FlowHub.Consumables.Domain;

/// <summary>
/// 手入力で、プレートの置き場所に消耗品を入れられるかの判断（docs/domain/consumables.md「消耗品の在庫管理」）。様子を読むだけの、副作用のない計算。
/// </summary>
internal static class PlateEntry
{
    /// <summary>
    /// 入れられない理由。入れられるなら null。もうその置き場所にあるものを直すだけなら（<paramref name="staying"/>）、
    /// 置き場所の確認待ちと個数は見ない（数も場所も変わらないため）。
    /// </summary>
    /// <param name="plate">置き場所にあるプレートの種類。なければ null。</param>
    /// <param name="needsCheck">置き場所が「確かめてください」か。</param>
    /// <param name="kind">入れる品種の、消耗品の種類の設定。</param>
    /// <param name="others">そのプレートのほかの消耗品の種類（加工部に取り込んでいるものも。わからなければ null）。</param>
    /// <param name="capacityOf">プレートの種類の、1枚に載る個数。</param>
    public static ManualEntryResult? Refusal(
        PlateTypeId? plate, bool needsCheck, ConsumableKindSettings kind, IReadOnlyCollection<ConsumableKind?> others, Func<PlateTypeId, int> capacityOf, bool staying)
    {
        ArgumentNullException.ThrowIfNull(kind);
        ArgumentNullException.ThrowIfNull(others);
        ArgumentNullException.ThrowIfNull(capacityOf);
        if (needsCheck && !staying)
        {
            return ManualEntryResult.PlaceNeedsCheck;
        }

        if (plate is null)
        {
            return ManualEntryResult.NoPlateAtPlace;
        }

        if (kind.Carriage is not PlateCarriage carriage || carriage.Plate != plate)
        {
            return ManualEntryResult.PlateTypeMismatch;
        }

        if (others.Any(other => other is not null && other != kind.Kind))
        {
            return ManualEntryResult.PlateMixedKinds;
        }

        return !staying && others.Count >= capacityOf(plate) ? ManualEntryResult.PlateFull : null;
    }
}
