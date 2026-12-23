using FlowHub.Consumables.Contracts;

namespace FlowHub.Api.Composition.Screens;

/// <summary>新品か中古品かを、画面へ送る文字にする。</summary>
internal static class ConditionText
{
    /// <summary>品種がわからないものは、記録の状態も確かでないので null。</summary>
    public static string? Of(VarietyId? variety, ConsumableCondition condition) =>
        variety is null ? null : Of(condition);

    public static string Of(ConsumableCondition condition) => condition switch
    {
        ConsumableCondition.New => "new",
        ConsumableCondition.Used => "used",
        _ => throw new InvalidOperationException($"知らない消耗品の状態です（{condition}）。"),
    };

    /// <summary>画面から届いた文字を、新品か中古品かにする。知らない文字なら、頼みの形の誤り。</summary>
    public static ConsumableCondition Parse(string? text) => text switch
    {
        "new" => ConsumableCondition.New,
        "used" => ConsumableCondition.Used,
        _ => throw new ArgumentException($"新品か中古品かの指定が正しくありません（{text}）。", nameof(text)),
    };
}
