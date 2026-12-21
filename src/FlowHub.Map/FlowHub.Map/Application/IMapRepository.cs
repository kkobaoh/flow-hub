using FlowHub.Map.Contracts;

namespace FlowHub.Map.Application;

/// <summary>
/// マップを残す先（ポート）。公開した版、キャリアの高さ、下書きを残す。決まりごと（版の番号、新しい設定を使う、下書きの番号の照合）は、
/// <see cref="MapService"/> が受け持ち、ここはそのとおりに読み書きするだけにする。
/// </summary>
internal interface IMapRepository
{
    /// <summary>起動したときに、一番新しい版とキャリアの高さを読む。</summary>
    Task<StoredMap> LoadAsync(CancellationToken cancellationToken);

    /// <summary>公開した版を、番号を付けて残す。</summary>
    void SaveVersion(int version, MapSnapshot snapshot);

    /// <summary>キャリアの高さを残す（<see cref="CarrierHeightCleared"/> なら消す。<see cref="CarrierHeightClearedAt"/> なら、空にした時刻だけを残す）。</summary>
    void SaveCarrierHeight(PanelId panel, CarrierHeightChange change);

    /// <summary>今の下書き。</summary>
    MapDraftState ReadDraft();

    /// <summary>下書きを、番号を付けて書く（<see cref="MapDraftState.Saved"/> が null なら、中身を消して番号だけ残す）。</summary>
    void WriteDraft(MapDraftState state);

    /// <summary>残してある版の番号（小さい順）。</summary>
    Task<IReadOnlyList<int>> GetPublishedVersionsAsync(CancellationToken cancellationToken);
}

/// <summary>起動したときに読んだもの。</summary>
/// <param name="Latest">一番新しい版（まだ公開していなければ <see cref="NoPublishedVersion"/>）。</param>
/// <param name="CarrierHeights">受け渡しパネルごとのキャリアの高さ。</param>
/// <param name="ClearedAt">人が手入力の高さを空にした、受け渡しパネルごとの時刻（高さの設定がないパネルだけ）。</param>
internal sealed record StoredMap(
    StoredVersion Latest,
    IReadOnlyDictionary<PanelId, CarrierHeightSetting> CarrierHeights,
    IReadOnlyDictionary<PanelId, DateTimeOffset> ClearedAt);

/// <summary>残してある一番新しい版。</summary>
internal abstract record StoredVersion;

/// <summary>まだ公開していない。</summary>
internal sealed record NoPublishedVersion : StoredVersion;

/// <summary>公開した版。</summary>
internal sealed record PublishedVersion(int Version, MapSnapshot Snapshot) : StoredVersion
{
    /// <summary>今の検証の決まりに合わないところ（なければ空）。</summary>
    public IReadOnlyList<MapValidationError> Problems { get; init; } = [];
}

/// <summary>キャリアの高さの変え方。</summary>
internal abstract record CarrierHeightChange;

/// <summary>この設定にする。</summary>
internal sealed record CarrierHeightSet(CarrierHeightSetting Setting) : CarrierHeightChange;

/// <summary>設定なしにし、空にした時刻も忘れる（受け渡しパネルでなくなったとき）。</summary>
internal sealed record CarrierHeightCleared : CarrierHeightChange;

/// <summary>人が手入力の高さを空にした。設定なしにして、空にした時刻を残す（それより古い測定を捨てるため）。</summary>
internal sealed record CarrierHeightClearedAt(DateTimeOffset At) : CarrierHeightChange;
