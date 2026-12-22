using FlowHub.Map;
using FlowHub.Map.Contracts;
using FlowHub.Equipment.Contracts;

namespace FlowHub.Consumables.Contracts;

/// <summary>
/// 回収する理由。回収の往復に積む順に並べている。
/// </summary>
public enum RecoveryReason
{
    /// <summary>照合のエラーや交換で、記録と現物が合わない（スロットをふさいでいるので一番先に回収する）。</summary>
    Mismatch,

    /// <summary>設定にない品種の新品。</summary>
    NotInSetting,

    /// <summary>設定より多い品種のせいで、ほかの品種の不足を補う空きが足りない。</summary>
    Surplus,

    /// <summary>装置から廃棄リクエストを受けた。</summary>
    Discard,
}

/// <summary>
/// 回収が必要な消耗品。
/// </summary>
/// <param name="Variety">品種（未登録の ID を仮に登録したものなど、わからないこともある）。</param>
/// <param name="Kind">消耗品の種類（運ぶキャリアを決める）。</param>
public sealed record DeviceRecovery(ConsumableId Consumable, ConsumableVariety Variety, ConsumableKind Kind, RecoveryReason Reason);

/// <summary>
/// 装置やステーションからの通知を受けた結果。通知を正として所在を更新し、記録と食い違っていた消耗品を返す（ログに残し、画面で警告する）。
/// </summary>
public sealed record NotificationReport(IReadOnlyList<ConsumableId> Mismatched);

/// <summary>
/// 装置の不足と回収の判断の結果。
/// </summary>
/// <param name="Shortages">不足している品種と個数（届ける途中のものを数えたうえで）。</param>
/// <param name="Recoveries">新たに回収が必要な消耗品（回収を頼んだものは入らない）。</param>
/// <param name="FreeSlots">届ける要求を出せる数。今空いているスロットの数から、届ける途中の数を引いた数（0未満にはしない）。</param>
public sealed record DeviceNeeds(IReadOnlyDictionary<VarietyId, int> Shortages, IReadOnlyList<DeviceRecovery> Recoveries, int FreeSlots)
{
    /// <summary>
    /// ストッカーが詰まっているか：不足があるのに空きがなく、空きを作る回収（頼んだもの、頼む予定のもの）もない
    /// （廃棄リクエストを待っている。docs/domain/consumables.md「装置のストッカー」の責務の範囲外。知らせるだけ）。
    /// </summary>
    public bool StockerJammed { get; init; }
}

/// <summary>
/// 出した要求が、まだ要るかを判断するための様子（1回で写したもの）。
/// </summary>
/// <param name="Needs">その要求で運ぶもののぶんの、届ける・回収する予約を外して判断した、装置の不足と回収。</param>
/// <param name="Cargo">その要求で運ぶものの、今の所在と品種（渡した順）。</param>
public sealed record RequestNeeds(DeviceNeeds Needs, IReadOnlyList<RequestCargoState> Cargo);

/// <summary>要求で運ぶ消耗品の、今の所在と品種。</summary>
public sealed record RequestCargoState(ConsumableId Id, ConsumableLocation Location, ConsumableVariety Variety);

/// <summary>ストッカーが詰まって、届けられない装置と、届けられない品種と個数（品種の ID の順）。</summary>
public sealed record StockerJam(DeviceSerialNumber Device, IReadOnlyList<LackingVariety> Lacking);

/// <summary>届けられない品種と個数。</summary>
public sealed record LackingVariety(VarietyId Variety, int Count);

/// <summary>
/// ステーションにある、届けられる消耗品。
/// </summary>
public sealed record StationStock(ConsumableId Consumable, StationSerialNumber Station);

/// <summary>
/// 同じ品種が複数のステーションにあるとき、どのステーションから届けるかの選び方（docs/domain/consumables.md「ステーション」）。
/// </summary>
public enum StationSelectionRule
{
    /// <summary>装置から近い順（既定）。必要なものがそろうステーションのうち、装置までの経路の距離が短いもの。</summary>
    Nearest,

    /// <summary>古いものから。品種ごとに、入庫した日時が一番古いものがあるステーション。</summary>
    Oldest,
}

/// <summary>消耗品を出したステーション（回収したものを返す先）。わからないこともある（再起動したときや、システムの外から来たもの）。</summary>
public abstract record ConsumableOrigin
{
    private protected ConsumableOrigin()
    {
    }

    /// <summary>わからない。</summary>
    public static ConsumableOrigin Unknown { get; } = new UnknownOrigin();

    public static ConsumableOrigin From(StationSerialNumber station) => new KnownOrigin(station);
}

/// <summary>そのステーションから出した。</summary>
public sealed record KnownOrigin : ConsumableOrigin
{
    internal KnownOrigin(StationSerialNumber station)
    {
        ArgumentNullException.ThrowIfNull(station);
        Station = station;
    }

    public StationSerialNumber Station { get; }
}

/// <summary>わからない。</summary>
public sealed record UnknownOrigin : ConsumableOrigin
{
    internal UnknownOrigin()
    {
    }
}

/// <summary>
/// 配車に渡す受け渡しの場所（受け渡しパネルと、受け渡しの相手の参照）。
/// </summary>
public sealed record TransferEndpoint(PanelId Panel, string Endpoint);

/// <summary>
/// 搬送を取りやめて、AGV が積んだまま止まっている消耗品。
/// </summary>
/// <param name="Variety">品種（わからないこともある）。</param>
/// <param name="Deliverable">装置へ届けられるか（新品で、品種がわかり、要確認でない）。届けられなければ、ステーションへ返す。</param>
/// <param name="ReservedFor">届ける予約をした装置（予約していないこともある）。</param>
public sealed record CarriedConsumable(ConsumableId Id, ConsumableVariety Variety, bool Deliverable, DeviceTarget ReservedFor);
