using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Consumables.Contracts;
using FlowHub.Equipment.Contracts;

namespace FlowHub.Consumables.Application;

/// <summary>
/// 出庫の待ちの見張り。ステーションに出庫を頼んでから、決めた時間がたっても出た知らせが来なければ、1回だけ知らせる
/// （<see cref="ShipmentOverdue"/>。docs/domain/consumables.md「消耗品の在庫管理」。2026-12-23 に決定）。
/// </summary>
/// <remarks>頼んだ時刻は消耗品の記録と一緒に DB に残し、起動したときもその時刻から数える。</remarks>
internal sealed class ShipmentWatch
{
    private readonly OverdueWatch<ConsumableId> _watch;

    public ShipmentWatch(ConsumablesState state, ConsumablesOutbound outbound) =>
        _watch = new OverdueWatch<ConsumableId>(
            state,
            id => $"出庫の待ちの確かめ（shipment:{id}）",
            (id, since) => state.Ledger.TryFind(id, out var consumable) && consumable.Location is AtStation { Station: var station }
                ? () => outbound.PublishAsync(new ShipmentOverdue(EventMetadata.CreateRoot(CorrelationIds.Of("station", station), state.Time), id, station, since), CancellationToken.None)
                : null);

    /// <summary>出庫を頼んでから、出ないと知らせるまでの時間（既定60分）。</summary>
    public TimeSpan After
    {
        get => _watch.After;
        set => _watch.After = value;
    }

    /// <summary>今、出庫を頼んでいるものに合わせる（ロックの中で、保存したあとに呼ぶ）。新しく頼んだものは待ちはじめ、なくなったものは待ちを終える。</summary>
    public void Follow(IReadOnlyDictionary<ConsumableId, DateTimeOffset> shipping)
    {
        foreach (var ended in _watch.Keys.Where(id => !shipping.ContainsKey(id)).ToArray())
        {
            _watch.End(ended);
        }

        foreach (var (id, requestedAt) in shipping)
        {
            _watch.Start(id, requestedAt);
        }
    }
}
