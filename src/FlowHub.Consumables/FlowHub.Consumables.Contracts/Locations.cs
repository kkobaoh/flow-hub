using FlowHub.Dispatching.Contracts;
using FlowHub.Map;
using FlowHub.Map.Contracts;
using FlowHub.Equipment.Contracts;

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
public sealed record AtStation(StationSerialNumber Station) : ConsumableLocation;

/// <summary>AGV のキャリアに載って搬送されている。</summary>
public sealed record OnAgv(TransportId Transport) : ConsumableLocation;

/// <summary>装置の受け渡し部にある。入れ先のスロットが決まっていれば、それを持つ。</summary>
public sealed record AtTransferUnit(DeviceSerialNumber Device, SlotHint PlannedSlot) : ConsumableLocation;

/// <summary>装置のストッカーのスロットにある。</summary>
public sealed record InStocker(DeviceSerialNumber Device, SlotRef Slot) : ConsumableLocation;

/// <summary>プレートに載って、装置のプレートの置き場所にある（置き場所の番号は 1 から）。</summary>
public sealed record OnPlate(DeviceSerialNumber Device, int Place) : ConsumableLocation;

/// <summary>装置の加工部にある（管理しない。存在を描画するだけ）。</summary>
/// <param name="Home">取り込む前にあった場所（使い終わったら原則ここに戻る。わからないこともある）。</param>
public sealed record InProcessing(DeviceSerialNumber Device, ProcessingHome Home) : ConsumableLocation;

/// <summary>加工部に取り込む前にあった場所（ストッカーのスロットか、プレートの置き場所。わからないこともある）。</summary>
public abstract record ProcessingHome
{
    private ProcessingHome()
    {
    }

    /// <summary>わからない（記録ではその装置のストッカーにもプレートにもなかった）。</summary>
    public static ProcessingHome Unknown { get; } = new UnknownHome();

    /// <summary>ストッカーのスロット。</summary>
    public static ProcessingHome AtSlot(SlotRef slot) => new HomeSlot(slot);

    /// <summary>プレートの置き場所。</summary>
    public static ProcessingHome AtPlace(int place) => new HomePlace(place);

    /// <summary>わからない。</summary>
    public sealed record UnknownHome : ProcessingHome
    {
        internal UnknownHome()
        {
        }
    }

    /// <summary>ストッカーのスロット。</summary>
    public sealed record HomeSlot(SlotRef Slot) : ProcessingHome;

    /// <summary>プレートの置き場所。</summary>
    public sealed record HomePlace(int Place) : ProcessingHome;
}

/// <summary>
/// 所在不明（ID の照合エラーなどで、人が確かめるか、ステーションで ID が読み取られるまで）。
/// </summary>
public abstract record UnknownLocation : ConsumableLocation;

/// <summary>所在不明で、どこにあるかもわからない。</summary>
public sealed record LostLocation : UnknownLocation;

/// <summary>所在不明だが、現物が装置のスロットにあるとわかっている（そのスロットはふさがっている）。</summary>
public sealed record LostInSlot(DeviceSerialNumber Device, SlotRef Slot) : UnknownLocation;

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
    /// <param name="PlatePlaces">プレートの置き場所の枚数（0 以上。ダイシングブレード・プリカットボードをプレートに載せたまま置く）。</param>
    public DeviceLayout(DeviceSerialNumber Id, PanelId TransferPanel, IReadOnlyList<int> SlotsPerStocker, int PlatePlaces = 0)
    {
        ArgumentNullException.ThrowIfNull(SlotsPerStocker);
        ArgumentOutOfRangeException.ThrowIfNegative(PlatePlaces);
        foreach (var slots in SlotsPerStocker)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(slots, nameof(SlotsPerStocker));
        }

        this.Id = Id;
        this.TransferPanel = TransferPanel;
        this.SlotsPerStocker = SlotsPerStocker;
        this.PlatePlaces = PlatePlaces;
    }

    public DeviceSerialNumber Id { get; }

    public PanelId TransferPanel { get; }

    public IReadOnlyList<int> SlotsPerStocker { get; }

    /// <summary>プレートの置き場所の枚数。置き場所の番号は 1 から。</summary>
    public int PlatePlaces { get; }

    /// <summary>その番号の置き場所があるか。</summary>
    public bool HasPlace(int place) => place >= 1 && place <= PlatePlaces;

    /// <summary>
    /// 入れるスロットの優先順位（docs/domain/consumables.md「装置のストッカー」）。順位を設定したスロットだけを持つ。1 が一番先。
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
public sealed record StationLayout
{
    /// <param name="Id">ステーションの ID。</param>
    /// <param name="TransferPanel">ステーションの受け渡しパネル。</param>
    /// <param name="Kinds">扱える消耗品の種類（1つ以上。運び方が同じものだけ。重なりは1つにし、コードで決めた順に並べる）。</param>
    /// <exception cref="ArgumentException">扱える消耗品の種類がないか、運び方の違うものが混ざっているとき。</exception>
    public StationLayout(StationSerialNumber Id, PanelId TransferPanel, IReadOnlyList<ConsumableKind> Kinds)
    {
        ArgumentNullException.ThrowIfNull(Kinds);
        if (Kinds.Count == 0)
        {
            throw new ArgumentException($"ステーション {Id} の扱える消耗品の種類を、1つ以上選んでください。", nameof(Kinds));
        }

        if (Kinds.Any(kind => !kind.CarriedLike(Kinds[0])))
        {
            throw new ArgumentException($"ステーション {Id} では、運び方の違う消耗品の種類を一緒に扱えません。", nameof(Kinds));
        }

        this.Id = Id;
        this.TransferPanel = TransferPanel;
        this.Kinds = [.. ConsumableKind.All.Where(Kinds.Contains)];
    }

    private StationLayout(StationSerialNumber id, PanelId transferPanel)
    {
        Id = id;
        TransferPanel = transferPanel;
        Kinds = [];
    }

    /// <summary>
    /// 扱う消耗品の種類のないステーション。ステーションの登録（Equipment）にあって、消耗品の設定のないもの（登録を戻せなかったときに残る）を
    /// 読むときにだけ使う。画面からは作れない（扱える種類を1つ以上選んでもらう）。
    /// </summary>
    public static StationLayout WithoutKinds(StationSerialNumber id, PanelId transferPanel)
    {
        ArgumentNullException.ThrowIfNull(id);
        return new StationLayout(id, transferPanel);
    }

    public StationSerialNumber Id { get; }

    public PanelId TransferPanel { get; }

    /// <summary>扱える消耗品の種類（コードで決めた順）。</summary>
    public IReadOnlyList<ConsumableKind> Kinds { get; }

    /// <summary>その消耗品の種類を扱えるか。</summary>
    public bool Handles(ConsumableKind kind) => Kinds.Contains(kind);

    public bool Equals(StationLayout? other) =>
        other is not null && Id == other.Id && TransferPanel == other.TransferPanel && Kinds.SequenceEqual(other.Kinds);

    public override int GetHashCode() => HashCode.Combine(Id, TransferPanel, Kinds.Count);
}

