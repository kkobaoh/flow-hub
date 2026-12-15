using FlowHub.Consumables.Contracts;

namespace FlowHub.ToolPlanning.Domain;

/// <summary>割り当て済みの要求を、要るか確かめるか。</summary>
internal enum RequestCheck
{
    /// <summary>その要求のぶんを数えずに判断して、要らなくなっていれば取りやめる。</summary>
    Evaluate,

    /// <summary>回収する要求で、もう積み込んだ（ステーションへ運んでいる途中なので、取りやめない）。</summary>
    KeepLoadedRecovery,

    /// <summary>届ける要求で、装置で降ろし終えた（もう届いているので、取りやめない。搬送が終わる知らせを待つ）。</summary>
    KeepDelivered,
}

/// <summary>
/// 割り当て済みの要求が、まるごと要らなくなったかの判断（docs/domain/dispatching.md「搬送の優先度」）。副作用のない計算。
/// </summary>
internal static class UnneededRequests
{
    /// <summary>その要求を、要るか確かめるか。</summary>
    /// <param name="locationOf">消耗品の今の所在。回収する要求は、積み込んだものが見つかったら、残りは聞かない。</param>
    public static RequestCheck Check(TripKind kind, IReadOnlyList<ConsumableId> cargo, Func<ConsumableId, ConsumableLocation> locationOf)
    {
        ArgumentNullException.ThrowIfNull(cargo);
        ArgumentNullException.ThrowIfNull(locationOf);
        return kind switch
        {
            // 積み込んだあとの回収は、ステーションへ運んでいる途中なので取りやめない
            TripKind.Recovery when cargo.Any(c => locationOf(c) is OnAgv) => RequestCheck.KeepLoadedRecovery,

            // 届いた消耗品に予約を付け直すと、受け渡し部にあるぶんと予約のぶんで、2重に数えてしまう
            TripKind.Delivery when cargo.All(c => locationOf(c) is not (AtStation or OnAgv)) => RequestCheck.KeepDelivered,
            TripKind.Recovery or TripKind.Delivery => RequestCheck.Evaluate,
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "知らない要求の種類です。"),
        };
    }

    /// <summary>
    /// その要求で運ぶものが、まだ要るか（判断は、その要求のぶんの予約を外して行ったもの）。
    /// 届ける要求は、運んでいるどれかの品種が装置で不足しているとき。回収する要求は、運んでいるどれかの消耗品が、まだ回収が要るとき。
    /// </summary>
    public static bool IsStillNeeded(TripKind kind, IReadOnlyList<ConsumableId> cargo, DeviceNeeds needs, Func<ConsumableId, ConsumableVariety> varietyOf)
    {
        ArgumentNullException.ThrowIfNull(cargo);
        ArgumentNullException.ThrowIfNull(needs);
        ArgumentNullException.ThrowIfNull(varietyOf);
        return kind switch
        {
            TripKind.Delivery => cargo.Any(c => varietyOf(c) is KnownVariety { Variety: var variety } && needs.Shortages.ContainsKey(variety)),
            TripKind.Recovery => cargo.Any(c => needs.Recoveries.Any(r => r.Consumable == c)),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "知らない要求の種類です。"),
        };
    }
}
