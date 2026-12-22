using FlowHub.Consumables.Application;
using FlowHub.Consumables.Contracts;
using FlowHub.Equipment.Contracts;

namespace FlowHub.LayoutSimulator;

/// <summary>
/// スロットのある装置が、消耗品を使う動き。ストッカーの設定にある品種ごとに、新品を1個ずつ加工部に取り込み、使う時間がたったら
/// 元のスロットに戻して廃棄リクエストを出し、すぐ次の新品を取り込む（知らせは、本物の装置と同じ口で送る）。
/// </summary>
/// <remarks>
/// - 取り込むのは、設定にある品種の、照合の合っている新品で、回収や廃棄が決まっていないもの。スロットの番号の小さいものから。
/// - 戻すのは元のスロット。元のスロットがふさがっていたら、空いているスロットの番号の小さいところ。空きがなければ、空くまで加工部に持ったまま待つ。
/// - 取り込める新品がない品種がある間、その装置は「止まっている」とする。
/// プレートに載ったまま置く装置（ダイシングブレード・プリカットボード）は、装置のシミュレーター（FlowHub.Simulator）が動かすので、ここでは扱わない。
/// </remarks>
internal sealed class DeviceDemand(ConsumablesService consumables, DemandSettings settings, Random random, Func<CancellationToken, Task> afterWork)
{
    private readonly Dictionary<(DeviceSerialNumber Device, VarietyId Variety), InUse> _inUse = [];

    /// <summary>使い終えた消耗品の数。</summary>
    public int Used { get; private set; }

    /// <summary>次に使い終わる時刻（使っているものがなければ null）。</summary>
    public DateTimeOffset? NextDue => _inUse.Count == 0 ? null : _inUse.Values.Min(u => u.DoneAt);

    /// <summary>設定にある品種のうち、取り込める新品がなくて使えていないものがある装置。</summary>
    public IReadOnlyList<DeviceSerialNumber> StarvedDevices() =>
        [.. consumables.ReadStatuses().Devices
            .Where(device => device.Stocker.Any(line => line.Target > 0 && !_inUse.ContainsKey((device.Device, line.Variety))))
            .Select(device => device.Device)];

    /// <summary>使い終わったものを戻して廃棄リクエストを出し、使っていない品種の新品を取り込む。</summary>
    /// <returns>何かしたか。</returns>
    public async Task<bool> StepAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var changed = false;
        foreach (var (key, use) in _inUse.Where(pair => pair.Value.DoneAt <= now).OrderBy(pair => pair.Value.DoneAt).ThenBy(pair => pair.Key.Device.Value, StringComparer.Ordinal).ThenBy(pair => pair.Key.Variety.Value, StringComparer.Ordinal).ToArray())
        {
            if (ReturnSlot(key.Device, use.Slot) is not { } slot)
            {
                continue; // 戻すスロットがない（ふさがっている）。空くまで待つ
            }

            await consumables.ReportReturnedToStockerAsync(key.Device, use.Consumable, slot, cancellationToken).ConfigureAwait(false);
            await afterWork(cancellationToken).ConfigureAwait(false);
            await consumables.RequestDiscardAsync(key.Device, use.Consumable, cancellationToken).ConfigureAwait(false);
            await afterWork(cancellationToken).ConfigureAwait(false);
            _inUse.Remove(key);
            Used++;
            changed = true;
        }

        foreach (var device in consumables.ReadStatuses().Devices.OrderBy(d => d.Device.Value, StringComparer.Ordinal))
        {
            foreach (var line in device.Stocker.Where(l => l.Target > 0).OrderBy(l => l.Variety.Value, StringComparer.Ordinal))
            {
                // 様子は、知らせるたびに変わるので、取り込む前に読み直す。読み直すのは重いので、はじめに読んだ様子に候補があるときだけにする
                // （読んだあとに入った新品は、何かが変わったときにもう一度呼ばれるので、そのときに取り込む）
                if (_inUse.ContainsKey((device.Device, line.Variety))
                    || SlotChoice.NextNew(device.StockerSlots, line.Variety) is null
                    || NextNew(device.Device, line.Variety) is not { } next)
                {
                    continue;
                }

                await consumables.ReportTakenIntoProcessingAsync(device.Device, next.Consumable, cancellationToken).ConfigureAwait(false);
                await afterWork(cancellationToken).ConfigureAwait(false);
                _inUse[(device.Device, line.Variety)] = new InUse(next.Consumable, next.Slot, now + settings.Sample(device.Device.Value, line.Variety.Value, random));
                changed = true;
            }
        }

        return changed;
    }

    /// <summary>その装置のストッカーにある、取り込める新品。様子は、知らせるたびに変わるので読み直す。</summary>
    private (ConsumableId Consumable, SlotRef Slot)? NextNew(DeviceSerialNumber device, VarietyId variety) =>
        SlotChoice.NextNew(StockerSlotsOf(device), variety);

    /// <summary>戻すスロット。様子は、知らせるたびに変わるので読み直す。</summary>
    private SlotRef? ReturnSlot(DeviceSerialNumber device, SlotRef original) =>
        SlotChoice.ReturnSlot(StockerSlotsOf(device), original);

    private IReadOnlyList<StockerSlot> StockerSlotsOf(DeviceSerialNumber device) =>
        consumables.ReadStatuses().Devices.Single(d => d.Device == device).StockerSlots;

    private sealed record InUse(ConsumableId Consumable, SlotRef Slot, DateTimeOffset DoneAt);
}

/// <summary>スロットのある装置の動きが、ストッカーのスロットの中から選ぶ決まり（副作用のない計算）。</summary>
internal static class SlotChoice
{
    /// <summary>
    /// 取り込める新品：その品種の、照合の合っている新品で、回収や廃棄が決まっていないもの。スロットの番号の小さいもの。なければ null。
    /// </summary>
    public static (ConsumableId Consumable, SlotRef Slot)? NextNew(IReadOnlyList<StockerSlot> slots, VarietyId variety) =>
        slots
            .OrderBy(slot => slot.Slot)
            .Select(slot => slot.Content is OccupiedSlot { Consumable: var held } ? (Held: held, slot.Slot) : ((HeldConsumable Held, SlotRef Slot)?)null)
            .FirstOrDefault(found => found is { Held: { Condition: ConsumableCondition.New, Mismatched: false, DiscardRequested: false, Recovery: NotRecovering } held }
                && held.Variety is KnownVariety known && known.Variety == variety) is { } next
            ? (next.Held.Id, next.Slot)
            : null;

    /// <summary>戻すスロット：元のスロットが空いていればそこ、ふさがっていれば空いているスロットの番号の小さいところ、なければ null。</summary>
    public static SlotRef? ReturnSlot(IReadOnlyList<StockerSlot> slots, SlotRef original) =>
        slots.Any(slot => slot.Slot == original && slot.Content is EmptySlot)
            ? original
            : slots.Where(slot => slot.Content is EmptySlot).OrderBy(slot => slot.Slot).Select(slot => slot.Slot).FirstOrDefault();
}
