using FlowHub.Dispatching.Contracts;
using FlowHub.Map;
using FlowHub.Map.Contracts;

namespace FlowHub.Consumables.Contracts;

/// <summary>
/// ストッカーのスロットの場所。番号は、ストッカーの番号の順、同じストッカーの中ではスロットの番号の順に比べる（どちらも 1 から）。
/// </summary>
public sealed record SlotRef : IComparable<SlotRef>
{
    /// <param name="Stocker">ストッカーの番号（1 以上）。</param>
    /// <param name="Slot">スロットの番号（1 以上）。</param>
    public SlotRef(int Stocker, int Slot)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(Stocker);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(Slot);
        this.Stocker = Stocker;
        this.Slot = Slot;
    }

    public int Stocker { get; }

    public int Slot { get; }

    public void Deconstruct(out int stocker, out int slot) => (stocker, slot) = (Stocker, Slot);

    /// <summary>番号の順に比べる。null は、どのスロットよりも前とする。</summary>
    public int CompareTo(SlotRef? other) =>
        other is null ? 1 : Stocker != other.Stocker ? Stocker.CompareTo(other.Stocker) : Slot.CompareTo(other.Slot);

    public static bool operator <(SlotRef? left, SlotRef? right) => Compare(left, right) < 0;

    public static bool operator >(SlotRef? left, SlotRef? right) => Compare(left, right) > 0;

    public static bool operator <=(SlotRef? left, SlotRef? right) => Compare(left, right) <= 0;

    public static bool operator >=(SlotRef? left, SlotRef? right) => Compare(left, right) >= 0;

    private static int Compare(SlotRef? left, SlotRef? right) => left is null ? (right is null ? 0 : -1) : left.CompareTo(right);
}

/// <summary>
/// 消耗品の所在。
/// </summary>
public abstract record ConsumableLocation;

/// <summary>ステーションにある（どのスペースかは持たない）。</summary>
public sealed record AtStation(StationId Station) : ConsumableLocation;

/// <summary>AGV のキャリアに載って搬送されている。</summary>
public sealed record OnAgv(TransportId Transport) : ConsumableLocation;

/// <summary>装置の受け渡し部にある。入れ先のスロットが決まっていれば、それを持つ。</summary>
public sealed record AtTransferUnit(DeviceId Device, SlotHint PlannedSlot) : ConsumableLocation;

/// <summary>装置のストッカーのスロットにある。</summary>
public sealed record InStocker(DeviceId Device, SlotRef Slot) : ConsumableLocation;

/// <summary>装置の加工部にある（管理しない。存在を描画するだけ）。</summary>
/// <param name="HomeSlot">取り込む前にあったスロット（使い終わったら原則ここに戻る。わからないこともある）。</param>
public sealed record InProcessing(DeviceId Device, SlotHint HomeSlot) : ConsumableLocation;

/// <summary>
/// 所在不明（ID の照合エラーなどで、人が確かめるか、ステーションで ID が読み取られるまで）。
/// </summary>
public abstract record UnknownLocation : ConsumableLocation;

/// <summary>所在不明で、どこにあるかもわからない。</summary>
public sealed record LostLocation : UnknownLocation;

/// <summary>所在不明だが、現物が装置のスロットにあるとわかっている（そのスロットはふさがっている）。</summary>
public sealed record LostInSlot(DeviceId Device, SlotRef Slot) : UnknownLocation;

/// <summary>スロットが決まっているか（受け渡し部の入れ先、加工部の元のスロット）。</summary>
public abstract record SlotHint
{
    /// <summary>決まっていない（わからない）。</summary>
    public static SlotHint None { get; } = new NoSlot();

    public static SlotHint At(SlotRef slot) => new KnownSlot(slot);
}

/// <summary>決まっていない（わからない）。</summary>
public sealed record NoSlot : SlotHint;

/// <summary>そのスロット。</summary>
public sealed record KnownSlot(SlotRef Slot) : SlotHint;

/// <summary>
/// 装置の構成。
/// </summary>
public sealed record DeviceLayout
{
    /// <param name="Id">装置の ID。</param>
    /// <param name="TransferPanel">装置の受け渡し部の、受け渡しパネル。</param>
    /// <param name="SlotsPerStocker">ストッカーごとのスロットの数（ストッカーの番号の順。1以上）。</param>
    public DeviceLayout(DeviceId Id, PanelId TransferPanel, IReadOnlyList<int> SlotsPerStocker)
    {
        ArgumentNullException.ThrowIfNull(SlotsPerStocker);
        foreach (var slots in SlotsPerStocker)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(slots, nameof(SlotsPerStocker));
        }

        this.Id = Id;
        this.TransferPanel = TransferPanel;
        this.SlotsPerStocker = SlotsPerStocker;
    }

    public DeviceId Id { get; }

    public PanelId TransferPanel { get; }

    public IReadOnlyList<int> SlotsPerStocker { get; }

    /// <summary>
    /// 入れるスロットの優先順位（docs/domain.md「装置のストッカー」）。順位を設定したスロットだけを持つ。1 が一番先。
    /// 設定していないスロットは、設定したスロットのあとに使う。
    /// </summary>
    /// <exception cref="ArgumentException">装置にないスロットか、1 より小さい順位のとき。</exception>
    public IReadOnlyDictionary<SlotRef, int> SlotRanks
    {
        get;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            var slots = AllSlots.ToHashSet();
            foreach (var (slot, rank) in value)
            {
                if (!slots.Contains(slot))
                {
                    throw new ArgumentException($"装置 {Id} に、スロット {slot} はありません。", nameof(SlotRanks));
                }

                ArgumentOutOfRangeException.ThrowIfLessThan(rank, 1, nameof(SlotRanks));
            }

            field = new Dictionary<SlotRef, int>(value);
        }
    } = new Dictionary<SlotRef, int>();

    /// <summary>入れるスロットを選ぶ順に並べるための鍵（順位を設定したスロットを先に、順位の小さい順）。</summary>
    public (int Group, int Rank) SlotRankKey(SlotRef slot) => SlotRanks.TryGetValue(slot, out var rank) ? (0, rank) : (1, 0);

    /// <summary>すべてのスロット（番号の順）。</summary>
    public IEnumerable<SlotRef> AllSlots =>
        SlotsPerStocker.SelectMany((count, index) => Enumerable.Range(1, count).Select(slot => new SlotRef(index + 1, slot)));
}

/// <summary>
/// ステーションの構成。
/// </summary>
public sealed record StationLayout(StationId Id, PanelId TransferPanel);

/// <summary>
/// 加工の種類ごとの設定。
/// </summary>
public sealed record ProcessTypeSettings
{
    /// <param name="Id">加工の種類の ID。</param>
    /// <param name="Carrier">その加工の種類の消耗品を運ぶキャリアの種類。</param>
    /// <param name="CarrierCapacity">キャリアに入る消耗品の個数（1以上）。</param>
    public ProcessTypeSettings(ProcessTypeId Id, CarrierTypeId Carrier, int CarrierCapacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(CarrierCapacity);
        this.Id = Id;
        this.Carrier = Carrier;
        this.CarrierCapacity = CarrierCapacity;
    }

    public ProcessTypeId Id { get; }

    public CarrierTypeId Carrier { get; }

    public int CarrierCapacity { get; }
}
