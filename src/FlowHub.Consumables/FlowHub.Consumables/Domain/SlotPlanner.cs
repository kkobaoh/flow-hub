using FlowHub.Consumables.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;

namespace FlowHub.Consumables.Domain;

/// <summary>
/// 受け渡しの相手（装置のストッカー、装置のプレートの置き場所、ステーションのどれか1つ）。
/// </summary>
internal abstract record TransferEnd
{
    private TransferEnd()
    {
    }

    /// <summary>装置のストッカーとの受け渡し。</summary>
    /// <param name="Slots">降ろすときの入れ先、積むときの取り出すスロット（決めていない消耗品は入れない）。</param>
    public sealed record Stocker(DeviceSerialNumber Device, IReadOnlyDictionary<ConsumableId, SlotRef> Slots) : TransferEnd;

    /// <summary>装置のプレートの置き場所との受け渡し（プレートごと置く、取り出す）。</summary>
    public sealed record PlatePlace(DeviceSerialNumber Device, int Place) : TransferEnd;

    /// <summary>ステーションとの受け渡し。</summary>
    public sealed record Station(StationSerialNumber Id) : TransferEnd;
}

/// <summary>
/// 許可を出して、完了の通知を待っている受け渡し。
/// </summary>
/// <param name="End">受け渡しの相手。</param>
/// <param name="Expected">出し入れを頼んだ消耗品。</param>
internal sealed record PendingTransfer(TransferEnd End, TransferSide Side, IReadOnlyList<ConsumableId> Expected)
{
    /// <summary>プレートを届ける搬送なら、頼んだプレート。</summary>
    public PlateRequestId? Plate { get; init; }

    /// <summary>その装置との受け渡しか（ストッカーでも、プレートの置き場所でも）。</summary>
    public bool IsAt(DeviceSerialNumber device) => End switch
    {
        TransferEnd.Stocker s => s.Device == device,
        TransferEnd.PlatePlace p => p.Device == device,
        TransferEnd.Station => false,
        _ => throw new InvalidOperationException($"知らない受け渡しの相手です（{End}）。"),
    };

    /// <summary>そのステーションとの受け渡しか。</summary>
    public bool IsAt(StationSerialNumber station) => End is TransferEnd.Station s && s.Id == station;

    /// <summary>装置との受け渡しか（ストッカーでも、プレートの置き場所でも）。</summary>
    public bool IsAtDevice => End is TransferEnd.Stocker or TransferEnd.PlatePlace;

    /// <summary>装置のストッカーで決めたスロット（ストッカーとの受け渡しでなければ、なし）。</summary>
    public IEnumerable<SlotRef> Slots => End is TransferEnd.Stocker s ? s.Slots.Values : [];

    /// <summary>
    /// 受け渡しが終わったあとの、消耗品の所在。積んだら AGV の中。降ろしたら、プレートの置き場所ならプレートの上、
    /// ストッカーなら受け渡し部（入れ先のスロットつき）、ステーションならステーション。
    /// </summary>
    public ConsumableLocation LocationAfter(TransportId transport, ConsumableId id) =>
        Side == TransferSide.Load
            ? new OnAgv(transport)
            : End switch
            {
                TransferEnd.PlatePlace p => new OnPlate(p.Device, p.Place),
                TransferEnd.Stocker s => new AtTransferUnit(s.Device, s.Slots.TryGetValue(id, out var slot) ? SlotHint.At(slot) : SlotHint.None),
                TransferEnd.Station s => new AtStation(s.Id),
                _ => throw new InvalidOperationException($"知らない受け渡しの相手です（{End}）。"),
            };
}

/// <summary>装置での受け渡しのスロットを決めた結果。</summary>
internal abstract record SlotDecision;

/// <summary>スロットを決めた。</summary>
internal sealed record SlotsDecided(IReadOnlyList<CargoSlot> Slots) : SlotDecision;

/// <summary>決められないので、許可を断る。</summary>
internal sealed record SlotsRefused(TransferRefusalReason Reason, IReadOnlyList<ConsumableId> Consumables) : SlotDecision;

/// <summary>
/// 装置のストッカーのスロットの決め方（docs/domain/consumables.md「装置のストッカー」）。記録と、完了を待っている受け渡しから決める、副作用のない計算。
/// </summary>
internal static class SlotPlanner
{
    /// <summary>
    /// 装置での受け渡しのスロットを決める。降ろすときは入れ先、回収するときは取り出すスロット。決められなければ断る。
    /// </summary>
    public static SlotDecision Decide(
        DeviceLayout layout, TransferSide side, IReadOnlyList<ConsumableId> cargo, IReadOnlyCollection<ConsumableItem> items, IEnumerable<PendingTransfer> pending)
    {
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(cargo);
        switch (side)
        {
            case TransferSide.Unload:
                return Allocate(layout, cargo, items, pending);
            case TransferSide.Load:
                var slots = cargo.Select(id => (Id: id, Slot: StockerSlotOf(layout.Id, items.FirstOrDefault(c => c.Id == id)))).ToArray();
                var missing = slots.Where(s => s.Slot is null).Select(s => s.Id).ToArray();
                return missing.Length > 0
                    ? new SlotsRefused(TransferRefusalReason.NotInStocker, missing)
                    : new SlotsDecided([.. slots.Select(s => new CargoSlot(s.Id, s.Slot!))]);
            default:
                throw new ArgumentOutOfRangeException(nameof(side), side, "想定していない受け渡しの向きです。");
        }
    }

    /// <summary>
    /// そのスロットが、ほかの消耗品でふさがっているか（ストッカーにあるもの、現物がスロットにある所在不明のもの、届ける入れ先に決めたもの）。
    /// 取り込み中の元のスロットは、空きとして扱う。
    /// </summary>
    /// <param name="except">数えない消耗品（直している消耗品そのもの）。なければ null。</param>
    public static bool IsTaken(InStocker target, ConsumableId? except, IReadOnlyCollection<ConsumableItem> items, IEnumerable<PendingTransfer> pending)
    {
        ArgumentNullException.ThrowIfNull(target);
        var occupied = items
            .Where(c => c.Id != except)
            .Any(c => c.Location switch
            {
                InStocker s => s.Device == target.Device && s.Slot == target.Slot,
                LostInSlot u => u.Device == target.Device && u.Slot == target.Slot,
                AtTransferUnit u => u.Device == target.Device && SlotOf(u.PlannedSlot) == target.Slot,
                _ => false,
            });
        return occupied || pending.Any(p => p.IsAt(target.Device) && p.Side == TransferSide.Unload && p.Slots.Contains(target.Slot));
    }

    /// <summary>
    /// 装置のふさがっているスロット（減らせない）：消耗品があるスロット（所在不明でスロットがわかっているものを含む）、
    /// 受け渡しで決めたスロット、加工中の消耗品の元のスロット。
    /// </summary>
    public static IReadOnlySet<SlotRef> Occupied(DeviceSerialNumber device, IReadOnlyCollection<ConsumableItem> items, IEnumerable<PendingTransfer> pending) =>
        items
            .Select(c => c.Location switch
            {
                InStocker s when s.Device == device => s.Slot,
                LostInSlot u when u.Device == device => u.Slot,
                AtTransferUnit u when u.Device == device => SlotOf(u.PlannedSlot),
                InProcessing { Home: ProcessingHome.HomeSlot home } p when p.Device == device => home.Slot,
                _ => null,
            })
            .OfType<SlotRef>()
            .Concat(pending.Where(p => p.IsAt(device)).SelectMany(p => p.Slots))
            .ToHashSet();

    /// <summary>決まっていればそのスロット。</summary>
    public static SlotRef? SlotOf(SlotHint hint) => hint switch
    {
        KnownSlot known => known.Slot,
        NoSlot => null,
        _ => throw new ArgumentOutOfRangeException(nameof(hint), hint, "知らないスロットの決まり方です。"),
    };

    /// <summary>
    /// 入れ先のスロットを、空いているうち番号が一番小さいものから決める。消耗品があるスロットと、入れ先に決めたスロットは使わない。
    /// 空いているスロットが足りなければ、取り込み中の元のスロットも番号の順に使う。
    /// </summary>
    private static SlotDecision Allocate(DeviceLayout layout, IReadOnlyList<ConsumableId> cargo, IReadOnlyCollection<ConsumableItem> items, IEnumerable<PendingTransfer> pending)
    {
        var device = layout.Id;
        var taken = items
            .Select(c => c.Location switch
            {
                InStocker stocker when stocker.Device == device => stocker.Slot,
                AtTransferUnit unit when unit.Device == device => SlotOf(unit.PlannedSlot),
                LostInSlot lost when lost.Device == device => lost.Slot,
                _ => null,
            })
            .OfType<SlotRef>()
            .Concat(pending.Where(p => p.IsAt(device) && p.Side == TransferSide.Unload).SelectMany(p => p.Slots))
            .ToHashSet();
        var homes = items
            .Select(c => c.Location is InProcessing { Home: ProcessingHome.HomeSlot home } processing && processing.Device == device ? home.Slot : null)
            .OfType<SlotRef>()
            .ToHashSet();

        var available = layout.AllSlots
            .Where(slot => !taken.Contains(slot))
            .OrderBy(slot => homes.Contains(slot))
            .ThenBy(layout.SlotRankKey)
            .ThenBy(slot => slot)
            .ToArray();
        return available.Length < cargo.Count
            ? new SlotsRefused(TransferRefusalReason.NotEnoughFreeSlots, cargo)
            : new SlotsDecided([.. cargo.Select((id, index) => new CargoSlot(id, available[index]))]);
    }

    /// <summary>
    /// 回収で取り出すスロット。その装置のストッカーにあるものと、照合のエラーなどで現物がスロットにあるとわかっている所在不明のもの。なければ null。
    /// </summary>
    private static SlotRef? StockerSlotOf(DeviceSerialNumber device, ConsumableItem? item) => item?.Location switch
    {
        InStocker stocker when stocker.Device == device => stocker.Slot,
        LostInSlot lost when lost.Device == device => lost.Slot,
        _ => null,
    };
}
