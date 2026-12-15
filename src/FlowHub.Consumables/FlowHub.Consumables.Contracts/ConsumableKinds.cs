using FlowHub.Dispatching.Contracts;

namespace FlowHub.Consumables.Contracts;

/// <summary>
/// 消耗品の種類（docs/domain/consumables.md「加工の種類と消耗品の種類」）。コードで決め、画面からは加えたり消したりしない。
/// 運び方（プレート搬送か、専用 AGV 搬送か）は、消耗品の種類で決まる。
/// </summary>
public abstract record ConsumableKind
{
    private protected ConsumableKind(string id, string name)
    {
        Id = id;
        Name = name;
    }

    /// <summary>ダイシングブレード（プレート搬送）。</summary>
    public static ConsumableKind DicingBlade { get; } = new PlateCarriedKind("dicingBlade", "ダイシングブレード");

    /// <summary>プリカットボード（プレート搬送。プリカットボード専用のプレートで運ぶ）。</summary>
    public static ConsumableKind PrecutBoard { get; } = new PlateCarriedKind("precutBoard", "プリカットボード");

    /// <summary>グラインダーホイール（専用 AGV 搬送）。</summary>
    public static ConsumableKind GrinderWheel { get; } = new AgvCarriedKind("grinderWheel", "グラインダーホイール");

    /// <summary>すべての消耗品の種類（画面に出す順）。</summary>
    public static IReadOnlyList<ConsumableKind> All { get; } = [DicingBlade, PrecutBoard, GrinderWheel];

    /// <summary>ID（DB や画面とのやり取りに使う）。</summary>
    public string Id { get; }

    /// <summary>画面に出す名前。</summary>
    public string Name { get; }

    /// <summary>ID から消耗品の種類を引く。</summary>
    /// <exception cref="ArgumentException">知らない ID のとき。</exception>
    public static ConsumableKind FromId(string id) =>
        All.SingleOrDefault(kind => kind.Id == id) ?? throw new ArgumentException($"知らない消耗品の種類です（{id}）。", nameof(id));

    /// <summary>運び方が同じか（ステーションで兼用できるか）。</summary>
    public abstract bool CarriedLike(ConsumableKind other);

    public sealed override string ToString() => Id;
}

/// <summary>プレート搬送の消耗品の種類（ワーク搬送と兼用の AGV が、プレートに載せて運ぶ）。</summary>
public sealed record PlateCarriedKind : ConsumableKind
{
    internal PlateCarriedKind(string id, string name)
        : base(id, name)
    {
    }

    public override bool CarriedLike(ConsumableKind other) => other is PlateCarriedKind;
}

/// <summary>専用 AGV 搬送の消耗品の種類（消耗品搬送専用 AGV が、キャリアにそのまま入れて運ぶ）。</summary>
public sealed record AgvCarriedKind : ConsumableKind
{
    internal AgvCarriedKind(string id, string name)
        : base(id, name)
    {
    }

    public override bool CarriedLike(ConsumableKind other) => other is AgvCarriedKind;
}

/// <summary>プレートの種類の ID。</summary>
public sealed record PlateTypeId
{
    public PlateTypeId(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        Value = value;
    }

    public string Value { get; }

    public override string ToString() => Value;
}

/// <summary>プレートの種類。1枚に載る個数は、プレートの種類で決まる（どの品種でも同じ）。</summary>
public sealed record PlateTypeSettings
{
    /// <param name="Id">プレートの種類の ID。</param>
    /// <param name="Capacity">1枚に載る個数（1 以上）。</param>
    public PlateTypeSettings(PlateTypeId Id, int Capacity)
    {
        ArgumentNullException.ThrowIfNull(Id);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(Capacity);
        this.Id = Id;
        this.Capacity = Capacity;
    }

    public PlateTypeId Id { get; }

    public int Capacity { get; }
}

/// <summary>消耗品の種類の運ぶものの設定。プレート搬送ならプレートの種類、専用 AGV 搬送ならキャリアの種類と個数。</summary>
public abstract record KindCarriage
{
    private protected KindCarriage()
    {
    }
}

/// <summary>プレート搬送：使うプレートの種類。</summary>
public sealed record PlateCarriage : KindCarriage
{
    public PlateCarriage(PlateTypeId plate)
    {
        ArgumentNullException.ThrowIfNull(plate);
        Plate = plate;
    }

    public PlateTypeId Plate { get; }
}

/// <summary>専用 AGV 搬送：キャリアの種類と、キャリアに入る個数。</summary>
public sealed record CarrierCarriage : KindCarriage
{
    /// <param name="carrier">キャリアの種類。</param>
    /// <param name="capacity">キャリアに入る個数（1 以上）。</param>
    public CarrierCarriage(CarrierTypeId carrier, int capacity)
    {
        ArgumentNullException.ThrowIfNull(carrier);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        Carrier = carrier;
        Capacity = capacity;
    }

    public CarrierTypeId Carrier { get; }

    public int Capacity { get; }
}

/// <summary>
/// 消耗品の種類ごとの設定。どの加工の種類に入れるかと、運ぶものの設定。運ぶものの設定は、消耗品の種類の運び方に合わせる。
/// </summary>
public sealed record ConsumableKindSettings
{
    /// <exception cref="ArgumentException">運ぶものの設定が、消耗品の種類の運び方に合わないとき。</exception>
    public ConsumableKindSettings(ConsumableKind Kind, ProcessTypeId ProcessType, KindCarriage Carriage)
    {
        ArgumentNullException.ThrowIfNull(Kind);
        ArgumentNullException.ThrowIfNull(ProcessType);
        ArgumentNullException.ThrowIfNull(Carriage);
        var fits = (Kind, Carriage) switch
        {
            (PlateCarriedKind, PlateCarriage) => true,
            (AgvCarriedKind, CarrierCarriage) => true,
            (PlateCarriedKind or AgvCarriedKind, PlateCarriage or CarrierCarriage) => false,
            _ => throw new ArgumentOutOfRangeException(nameof(Kind), Kind, "知らない消耗品の種類か、運ぶものの設定です。"),
        };
        if (!fits)
        {
            throw new ArgumentException($"{Kind.Name} の運び方に合わない設定です。", nameof(Carriage));
        }

        this.Kind = Kind;
        this.ProcessType = ProcessType;
        this.Carriage = Carriage;
    }

    public ConsumableKind Kind { get; }

    public ProcessTypeId ProcessType { get; }

    public KindCarriage Carriage { get; }
}

/// <summary>消耗品の種類を使うように決めてあるか（加工の種類を選んだか）。</summary>
public abstract record KindSetup
{
    private protected KindSetup()
    {
    }

    /// <summary>まだ決めていない（使わない。品種を加えられない）。</summary>
    public static KindSetup NotSetUp { get; } = new KindNotSetUp();

    public static KindSetup Of(ConsumableKindSettings settings) => new KindSetUp(settings);
}

/// <summary>まだ決めていない。</summary>
public sealed record KindNotSetUp : KindSetup
{
    internal KindNotSetUp()
    {
    }
}

/// <summary>決めてある。</summary>
public sealed record KindSetUp : KindSetup
{
    internal KindSetUp(ConsumableKindSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        Settings = settings;
    }

    public ConsumableKindSettings Settings { get; }
}
