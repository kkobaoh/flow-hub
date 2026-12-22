using System.Globalization;
using FlowHub.Consumables.Contracts;

namespace FlowHub.Api.Composition.Screens;

/// <summary>
/// 画面へ送る、「廃棄した」消耗品の記録。
/// </summary>
/// <param name="Result">いつも <c>found</c>（記録がなければ、<c>notFound</c> だけを返す）。</param>
/// <param name="Variety">品種。わからなければ null。</param>
/// <param name="Condition">排出したときの、新品か中古品か（<c>new</c>、<c>used</c>）。</param>
/// <param name="Station">排出したステーション。</param>
/// <param name="At">排出の知らせを受けた日時（ISO 8601）。</param>
internal sealed record DiscardedConsumableView(string Result, string Id, string? Variety, string Condition, string Station, string At)
{
    public static DiscardedConsumableView From(DiscardedConsumable discarded)
    {
        ArgumentNullException.ThrowIfNull(discarded);
        return new DiscardedConsumableView(
            "found",
            discarded.Id.Value,
            discarded.Variety is KnownVariety { Variety: var variety } ? variety.Value : null,
            ConditionText.Of(discarded.Condition),
            discarded.Station.Value,
            discarded.At.ToString("O", CultureInfo.InvariantCulture));
    }
}
