using FlowHub.Consumables.Contracts;

namespace FlowHub.Consumables.Domain;

/// <summary>
/// 装置の不足と回収の判断（docs/domain/consumables.md「装置のストッカー」「配車」）。装置の設定と、台帳にある中身・予約を比べる、副作用のない計算。
/// 品種ごとの過不足は <see cref="StockerEvaluator"/> が決め、ここは、台帳から中身を集めることと、照合のエラーと廃棄リクエストの回収を足すことを受け持つ。
/// </summary>
internal static class DeviceEvaluator
{
    /// <summary>
    /// 装置の設定と中身を比べ、不足と回収を判断する。設定がまだない装置は、不足も回収もないものとする（不整合の回収だけを返す）。
    /// </summary>
    /// <param name="setting">装置のストッカーの設定。まだなければ null。</param>
    /// <remarks>
    /// 取り込み中の元のスロットは、届ける数の上限では空きとして数える（足りなければ入れ先に使うため）。
    /// </remarks>
    public static DeviceNeeds Evaluate(DeviceLayout layout, DeviceStockerSetting? setting, ConsumableLedger ledger)
    {
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(ledger);
        var device = layout.Id;
        var capacity = layout.SlotsPerStocker.Sum();
        var inStocker = ledger.Items.Where(c => c.Location is InStocker s && s.Device == device).ToArray();
        var atTransferUnit = ledger.Items.Where(c => c.Location is AtTransferUnit u && u.Device == device).ToArray();
        var lostAtSlot = ledger.Items.Where(c => c.Location is LostInSlot u && u.Device == device).ToArray();
        var reserved = ledger.ReservedFor(device);

        var free = Math.Max(0, capacity - inStocker.Length - atTransferUnit.Length - lostAtSlot.Length - reserved.Count);
        var mismatches = lostAtSlot
            .Where(c => !ledger.IsReservedForRecovery(c.Id))
            .OrderBy(c => c.Id.Value, StringComparer.Ordinal)
            .Select(c => new DeviceRecovery(c.Id, c.VarietyOrUnknown, c.KnownKind, RecoveryReason.Mismatch))
            .ToArray();
        if (setting is null)
        {
            return new DeviceNeeds(new Dictionary<VarietyId, int>(), mismatches, free);
        }

        // 届ける途中：届ける予約をしたものと、受け渡し部にある新品
        var inbound = reserved
            .Concat(atTransferUnit.Where(c => c.Condition == ConsumableCondition.New))
            .Where(c => c.Variety is not null)
            .GroupBy(c => c.Variety!)
            .ToDictionary(g => g.Key, g => g.Count());
        var evaluation = StockerEvaluator.Evaluate(
            new StockerSetting(setting.Counts, capacity),
            new StockerContents(
                inStocker
                    .Where(c => c.Variety is not null)
                    .Select(c => new StockedItem(c.Id, c.Variety!, c.Condition))
                    .ToArray(),
                inbound,
                ledger.Recoveries));

        var discards = inStocker
            .Where(c => ledger.IsDiscardRequested(c.Id) && !ledger.IsReservedForRecovery(c.Id))
            .OrderBy(c => c.Id.Value, StringComparer.Ordinal)
            .Select(c => new DeviceRecovery(c.Id, c.VarietyOrUnknown, c.KnownKind, RecoveryReason.Discard));
        var recoveries = mismatches
            .Concat(evaluation.Recoveries.Select(r =>
            {
                var c = ledger[r.Id];
                return new DeviceRecovery(c.Id, c.VarietyOrUnknown, c.KnownKind, r.Reason);
            }))
            .Concat(discards)
            .ToArray();

        // 空きを作る回収：頼む予定のもの（recoveries）か、もう頼んだもの（回収の予約）
        var recovering = inStocker.Concat(atTransferUnit).Concat(lostAtSlot).Any(c => ledger.IsReservedForRecovery(c.Id));
        return new DeviceNeeds(evaluation.Shortages, recoveries, free)
        {
            StockerJammed = free == 0 && evaluation.Shortages.Values.Sum() > 0 && recoveries.Length == 0 && !recovering,
        };
    }
}
