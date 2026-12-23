using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
namespace FlowHub.Consumables.Contracts;

/// <summary>
/// 消耗品の管理の、実行中に変わる構成のデータ（ストッカーの設定、入庫の予定、加工の種類、品種）の保存先。再起動しても残すために使う。
/// </summary>
public interface IConsumablesPersistence
{
    /// <summary>
    /// <paramref name="writes"/> の中の書き込みを、1つの束（トランザクション）として残す。途中で失敗したら、どれも残さずに例外を返す
    /// （消耗品の管理は、ロックの中で変えたものを、ロックを外すときにこの口でまとめて残す。2026-12-21）。
    /// </summary>
    void SaveTogether(Action writes);

    /// <summary>装置のストッカーの設定を保存する（前の設定と置き換える。空の設定も「設定あり」として残す）。</summary>
    /// <param name="counts">品種ごとにストックしておく個数。</param>
    /// <param name="priorities">品種ごとの装置ごとの優先度（設定したものだけ）。</param>
    void SaveStockerSetting(
        DeviceSerialNumber device,
        IReadOnlyDictionary<VarietyId, int> counts,
        IReadOnlyDictionary<VarietyId, DevicePriority> priorities,
        IReadOnlyDictionary<int, PlatePlaceSetting> places);

    /// <summary>入庫の予定（ID と品種の対応）を保存する。</summary>
    void AddExpectedArrival(ConsumableId consumable, VarietyId variety);

    /// <summary>入庫の予定を消す（入庫したとき）。</summary>
    void RemoveExpectedArrival(ConsumableId consumable);

    /// <summary>加工の種類を加える。</summary>
    void SaveProcessType(ProcessTypeId processType);

    /// <summary>加工の種類を消す（その加工の種類に入れた消耗品の種類がないときだけ呼ぶ）。</summary>
    void DeleteProcessType(ProcessTypeId processType);

    /// <summary>消耗品の種類の設定を保存する（なければ加え、あれば置き換える）。</summary>
    void SaveKind(ConsumableKindSettings settings);

    /// <summary>プレートの種類を保存する（なければ加え、あれば置き換える）。</summary>
    void SavePlateType(PlateTypeSettings settings);

    /// <summary>プレートの種類を消す（使っている消耗品の種類がないときだけ呼ぶ）。</summary>
    void DeletePlateType(PlateTypeId plateType);

    /// <summary>品種を保存する（なければ加え、あれば消耗品の種類を置き換える）。</summary>
    void SaveVariety(VarietyId variety, ConsumableKind kind);

    /// <summary>品種を消す。その品種の入庫の予定と、ストッカーの設定の行も一緒に消す。</summary>
    void DeleteVariety(VarietyId variety);

    /// <summary>装置を保存する（なければ加え、あれば受け渡しパネルとストッカーを置き換える）。</summary>
    void SaveDevice(DeviceLayout layout);

    /// <summary>装置を消す。その装置のストッカーの設定も一緒に消す。</summary>
    void DeleteDevice(DeviceSerialNumber device);

    /// <summary>ステーションを保存する（なければ加え、あれば受け渡しパネルを置き換える）。</summary>
    void SaveStation(StationLayout layout);

    /// <summary>ステーションの選び方を保存する。</summary>
    void SaveStationSelection(StationSelectionRule rule);

    /// <summary>プレートを運ぶキャリアの種類を保存する。</summary>
    void SavePlateCarrier(CarrierTypeId carrier);

    /// <summary>
    /// ステーションの空のプレートの枚数を保存する（なければ加え、あれば置き換える）。一緒に、受け入れた知らせの番号を残す
    /// （振り直しの印なら、残していた番号を消す）。
    /// </summary>
    void SaveEmptyPlates(StationSerialNumber station, PlateTypeId plateType, int count, EmptyPlatesReportNumber number);

    /// <summary>頼んだプレートを保存する（なければ加え、あれば置き換える）。</summary>
    void SavePlateRequest(PlateRequestRecord request);

    /// <summary>頼んだプレートを消す（取りやめた、作れなかった、届けた）。</summary>
    void DeletePlateRequest(PlateRequestId request);

    /// <summary>装置の置き場所にプレートを置いた。</summary>
    void SavePlacedPlate(DeviceSerialNumber device, int place, PlateTypeId plateType);

    /// <summary>装置の置き場所からプレートがなくなった（回収した、所在不明になった）。</summary>
    void DeletePlacedPlate(DeviceSerialNumber device, int place);

    /// <summary>置き場所のプレートを回収すると決めた（なければ加え、あれば置き換える）。</summary>
    void SavePlateRecovery(DeviceSerialNumber device, int place, DateTimeOffset decidedAt, PlateRecoveryReason reason);

    /// <summary>置き場所のプレートを回収すると決めたことが、なくなった（積んだ、取り消した）。</summary>
    void DeletePlateRecovery(DeviceSerialNumber device, int place);

    /// <summary>置き場所の、プレートが要るようになった時刻を保存する（なければ加え、あれば置き換える）。</summary>
    void SavePlateNeededSince(DeviceSerialNumber device, int place, DateTimeOffset since);

    /// <summary>置き場所の、プレートが要るようになった時刻を消す（置き場所の設定がなくなった）。</summary>
    void DeletePlateNeededSince(DeviceSerialNumber device, int place);

    /// <summary>置き場所を「確かめてください」にした（もう残っていれば、何もしない）。</summary>
    void SavePlatePlaceToCheck(DeviceSerialNumber device, int place);

    /// <summary>置き場所の「確かめてください」を、人が解いた（残っていなければ、何もしない）。</summary>
    void DeletePlatePlaceToCheck(DeviceSerialNumber device, int place);

    /// <summary>ステーションが、プレートを作れないと応答した（もう残っていれば、何もしない）。</summary>
    void SaveRefusedStation(StationSerialNumber station);

    /// <summary>作れないと応答したステーションに、また頼めるようになった（在庫か空のプレートが増えた）。</summary>
    void DeleteRefusedStation(StationSerialNumber station);

    /// <summary>段取り替えのエラー（頼まれたが、ストッカーの設定になかった品種）を残す（もう残っていれば、何もしない）。</summary>
    void SaveSetupError(DeviceSerialNumber device, VarietyId variety);

    /// <summary>その装置の段取り替えのエラーを、すべて消す（設定を変えた、次のリクエストが通った、装置を消した）。</summary>
    void DeleteSetupErrors(DeviceSerialNumber device);

    /// <summary>ステーションを消す。</summary>
    void DeleteStation(StationSerialNumber station);

    /// <summary>消耗品1個の記録を保存する（なければ加え、あれば置き換える）。届ける・回収する予約は残さない。</summary>
    void SaveConsumable(StoredConsumable record);

    /// <summary>消耗品1個の記録を消す（システムの外に出た、手入力で消した）。</summary>
    void DeleteConsumable(ConsumableId id);

    /// <summary>
    /// 品種の、補充を頼んでまだ入庫されていない数を保存する（0 なら消す）。まだ残していなければ、<see cref="OutstandingReplenishment.WaitingSince"/> を
    /// 待ちはじめた時刻として残す（もう残していれば、時刻は変えない。再起動のあとも、頼んだ時刻から数えるため）。
    /// </summary>
    void SaveOutstandingReplenishment(OutstandingReplenishment outstanding);
}

/// <summary>
/// 消耗品の管理が残すものの窓口。実行中に変わる構成のデータの保存先（<see cref="IConsumablesPersistence"/>）に、
/// 起動したときに読むことと、初期データを入れることを加える。組み立てが使い、消耗品の管理の窓口（ConsumablesService）に保存先として渡す。
/// </summary>
public interface IConsumablesStore : IConsumablesPersistence, IConsumableHistoryStore, IDiscardedConsumableStore
{
    /// <summary>構成のデータが、まだ何もないか。</summary>
    Task<bool> IsEmptyAsync(CancellationToken cancellationToken);

    /// <summary>加工の種類を登録する。</summary>
    Task AddProcessTypeAsync(ProcessTypeId processType, CancellationToken cancellationToken);

    /// <summary>プレートの種類を登録する。</summary>
    Task AddPlateTypeAsync(PlateTypeSettings settings, CancellationToken cancellationToken);

    /// <summary>消耗品の種類の設定を登録する。加工の種類とプレートの種類は、先に登録しておく。</summary>
    /// <exception cref="InvalidOperationException">加工の種類かプレートの種類が登録されていないとき。</exception>
    Task AddKindAsync(ConsumableKindSettings settings, CancellationToken cancellationToken);

    /// <summary>品種を登録する。</summary>
    Task AddVarietyAsync(VarietyId variety, ConsumableKind kind, CancellationToken cancellationToken);

    /// <summary>装置を登録する。</summary>
    Task AddDeviceAsync(DeviceLayout layout, CancellationToken cancellationToken);

    /// <summary>ステーションを登録する。</summary>
    Task AddStationAsync(StationLayout layout, CancellationToken cancellationToken);

    /// <summary>構成のデータを読む（起動したとき）。ID の順に並べる。</summary>
    Task<ConsumablesConfiguration> LoadAsync(CancellationToken cancellationToken);
}

/// <summary>品種と、その品種が属する消耗品の種類。</summary>
public sealed record VarietyConfiguration(VarietyId Variety, ConsumableKind Kind);

/// <summary>装置のストッカーの設定（品種ごとにストックしておく個数と、装置ごとの優先度）。</summary>
public sealed record StockerSettingConfiguration(DeviceSerialNumber Device, IReadOnlyDictionary<VarietyId, int> Counts)
{
    /// <summary>品種ごとの装置ごとの優先度（設定したものだけ。ない品種は順位なし）。</summary>
    public IReadOnlyDictionary<VarietyId, DevicePriority> Priorities { get; init; } = new Dictionary<VarietyId, DevicePriority>();

    /// <summary>プレートの置き場所ごとの設定（設定した置き場所だけ。番号は 1 から）。</summary>
    public IReadOnlyDictionary<int, PlatePlaceSetting> Places { get; init; } = new Dictionary<int, PlatePlaceSetting>();
}

/// <summary>入庫の予定（前もって登録された ID と品種の対応）。</summary>
public sealed record ExpectedArrival(ConsumableId Consumable, VarietyId Variety);

/// <summary>
/// 起動するときに読み込む、消耗品の管理の構成のデータ。
/// </summary>
public sealed record ConsumablesConfiguration(
    IReadOnlyList<DeviceLayout> Devices,
    IReadOnlyList<StationLayout> Stations,
    IReadOnlyList<ProcessTypeId> ProcessTypes,
    IReadOnlyList<VarietyConfiguration> Varieties,
    IReadOnlyList<StockerSettingConfiguration> StockerSettings,
    IReadOnlyList<ExpectedArrival> ExpectedArrivals)
{
    /// <summary>消耗品の種類の設定（決めてあるものだけ）。</summary>
    public IReadOnlyList<ConsumableKindSettings> Kinds { get; init; } = [];

    /// <summary>プレートの種類。</summary>
    public IReadOnlyList<PlateTypeSettings> PlateTypes { get; init; } = [];

    /// <summary>ステーションの選び方（保存していなければ、装置から近い順）。</summary>
    public StationSelectionRule StationSelection { get; init; } = StationSelectionRule.Nearest;

    /// <summary>プレートを運ぶキャリアの種類（保存していなければ、まだ決めていない）。</summary>
    public PlateCarrier PlateCarrier { get; init; } = PlateCarrier.NotSet;

    /// <summary>ステーションごと、プレートの種類ごとの空のプレートの枚数。</summary>
    public IReadOnlyList<EmptyPlatesConfiguration> EmptyPlates { get; init; } = [];

    /// <summary>ステーションごとの、最後に受け入れた空のプレートの知らせの番号。</summary>
    public IReadOnlyList<EmptyPlatesReportNumberConfiguration> EmptyPlatesReportNumbers { get; init; } = [];

    /// <summary>頼んだプレート（番号の順）。</summary>
    public IReadOnlyList<PlateRequestRecord> PlateRequests { get; init; } = [];

    /// <summary>装置の置き場所にあるプレート。</summary>
    public IReadOnlyList<PlacedPlateConfiguration> PlacedPlates { get; init; } = [];

    /// <summary>回収すると決めたプレート（装置の ID と置き場所の番号の順）。</summary>
    public IReadOnlyList<PlateRecoveryConfiguration> PlateRecoveries { get; init; } = [];

    /// <summary>置き場所の、プレートが要るようになった時刻（装置の ID と置き場所の番号の順）。</summary>
    public IReadOnlyList<PlateNeededSinceConfiguration> PlateNeededSince { get; init; } = [];

    /// <summary>「確かめてください」の置き場所（装置の ID と置き場所の番号の順）。</summary>
    public IReadOnlyList<PlatePlaceToCheckConfiguration> PlatePlacesToCheck { get; init; } = [];

    /// <summary>プレートを作れないと応答したステーション（ID の順）。</summary>
    public IReadOnlyList<StationSerialNumber> RefusedStations { get; init; } = [];

    /// <summary>段取り替えのエラー（装置の ID と品種の ID の順）。</summary>
    public IReadOnlyList<SetupErrorConfiguration> SetupErrors { get; init; } = [];

    /// <summary>消耗品の記録（ID の順）。</summary>
    public IReadOnlyList<StoredConsumable> Consumables { get; init; } = [];

    /// <summary>品種ごとの、補充を頼んでまだ入庫されていない数（品種の ID の順）。</summary>
    public IReadOnlyList<OutstandingReplenishment> OutstandingReplenishments { get; init; } = [];
}

/// <summary>ステーションの、あるプレートの種類の空のプレートの枚数。</summary>
public sealed record EmptyPlatesConfiguration(StationSerialNumber Station, PlateTypeId PlateType, int Count);

/// <summary>装置の置き場所にあるプレート。</summary>
public sealed record PlacedPlateConfiguration(DeviceSerialNumber Device, int Place, PlateTypeId PlateType);

/// <summary>回収すると決めたプレート（決めた時刻とわけ）。搬送は残さないので、再起動したら、まだ頼んでいないものとして戻す。</summary>
public sealed record PlateRecoveryConfiguration(DeviceSerialNumber Device, int Place, DateTimeOffset DecidedAt, PlateRecoveryReason Reason);

/// <summary>置き場所の、プレートが要るようになった時刻。</summary>
public sealed record PlateNeededSinceConfiguration(DeviceSerialNumber Device, int Place, DateTimeOffset Since);

/// <summary>「確かめてください」の置き場所（プレートが所在不明になった。人が確かめて解くまで、プレートを頼まない）。</summary>
public sealed record PlatePlaceToCheckConfiguration(DeviceSerialNumber Device, int Place);

/// <summary>段取り替えのエラー：装置から頼まれたが、ストッカーの設定になかった品種（品種として登録していないものも）。</summary>
public sealed record SetupErrorConfiguration(DeviceSerialNumber Device, VarietyId Variety);

/// <summary>
/// 再起動しても残す、消耗品1個の記録（docs/domain/system.md「外部とのやり取りと、再起動の決まり」。未決事項 #9 を 2026-12-05 に決定）。
/// 届ける・回収する予約は残さない（搬送が残らないため。再起動したら判断し直す）。
/// </summary>
public sealed record StoredConsumable(ConsumableId Id, ConsumableVariety Variety, StoredKind Kind, ConsumableCondition Condition, ConsumableLocation Location, NeedsCheckReason Check)
{
    /// <summary>ステーションに入庫した順の番号と日時。</summary>
    public StoredArrival Arrival { get; init; } = StoredArrival.None;

    /// <summary>出したステーション。</summary>
    public ConsumableOrigin Origin { get; init; } = ConsumableOrigin.Unknown;

    /// <summary>廃棄リクエスト。</summary>
    public StoredDiscard Discard { get; init; } = StoredDiscard.None;

    /// <summary>出庫の頼み（まだ出ていないもの）。</summary>
    public StoredShipment Shipment { get; init; } = StoredShipment.None;

    /// <summary>指名した届け先の装置。</summary>
    public DeviceTarget Designation { get; init; } = DeviceTarget.None;

    /// <summary>品種の対応なしに入庫したか（新品と直したら、補充の入庫に数える）。</summary>
    public bool ArrivedUnregistered { get; init; }
}

/// <summary>残した消耗品の種類（わからないこともある）。</summary>
public abstract record StoredKind
{
    /// <summary>わからない。</summary>
    public static StoredKind Unknown { get; } = new UnknownStoredKind();

    public static StoredKind Of(ConsumableKind kind) => new KnownStoredKind(kind);
}

/// <summary>種類がわからない。</summary>
public sealed record UnknownStoredKind : StoredKind;

/// <summary>種類。</summary>
public sealed record KnownStoredKind(ConsumableKind Kind) : StoredKind;

/// <summary>残した、ステーションに入庫した順の番号と日時。</summary>
public abstract record StoredArrival
{
    /// <summary>入庫していない。</summary>
    public static StoredArrival None { get; } = new NotArrived();

    public static StoredArrival Of(long order, DateTimeOffset at) => new ArrivedAt(order, at);
}

/// <summary>入庫していない。</summary>
public sealed record NotArrived : StoredArrival;

/// <summary>入庫した順の番号と日時。</summary>
public sealed record ArrivedAt(long Order, DateTimeOffset At) : StoredArrival;

/// <summary>残した廃棄リクエスト。</summary>
public abstract record StoredDiscard
{
    /// <summary>廃棄リクエストはない。</summary>
    public static StoredDiscard None { get; } = new NoDiscard();

    public static StoredDiscard By(DeviceSerialNumber device) => new DiscardRequested(device);
}

/// <summary>廃棄リクエストはない。</summary>
public sealed record NoDiscard : StoredDiscard;

/// <summary>その装置が廃棄リクエストを出した。</summary>
public sealed record DiscardRequested(DeviceSerialNumber Device) : StoredDiscard;

/// <summary>残した出庫の頼み。</summary>
public abstract record StoredShipment
{
    /// <summary>出庫を頼んでいない。</summary>
    public static StoredShipment None { get; } = new NoShipment();

    public static StoredShipment Requested(DateTimeOffset at) => new ShipmentWaiting(at);
}

/// <summary>出庫を頼んでいない。</summary>
public sealed record NoShipment : StoredShipment;

/// <summary>出庫を頼んで、まだ出ていない（出ないと知らせる期限は、頼んだ時刻から数える）。</summary>
public sealed record ShipmentWaiting(DateTimeOffset RequestedAt) : StoredShipment;

/// <summary>品種の、補充を頼んでまだ入庫されていない数と、待ちはじめた時刻（0 から増えたとき。補充が来ないと知らせる期限は、ここから数える）。</summary>
public sealed record OutstandingReplenishment(VarietyId Variety, int Count, DateTimeOffset WaitingSince);
