using System.Collections.Immutable;
using FlowHub.Map.Contracts;

namespace FlowHub.Map.Domain;

/// <summary>キャリアの高さの変え方。</summary>
internal abstract record CarrierHeightChange;

/// <summary>この設定にする。</summary>
internal sealed record CarrierHeightSet(CarrierHeightSetting Setting) : CarrierHeightChange;

/// <summary>設定なしにし、空にした時刻も忘れる（受け渡しパネルでなくなったとき）。</summary>
internal sealed record CarrierHeightCleared : CarrierHeightChange;

/// <summary>人が手入力の高さを空にした。設定なしにして、空にした時刻を残す（それより古い測定を捨てるため）。</summary>
internal sealed record CarrierHeightClearedAt(DateTimeOffset At) : CarrierHeightChange;

/// <summary>
/// マップの今の状態（ステートパターン）。まだ公開していない（<see cref="NotPublishedState"/>）か、公開した版がある（<see cref="PublishedState"/>）か。
/// キャリアの高さを設定してよいかの判断は、状態ごとに受け持つ。どの状態も変わらない値で、変えるときは作り直す（読む側がロックなしで読めるように）。
/// </summary>
/// <param name="Heights">受け渡しパネルのキャリアの高さ。</param>
/// <param name="ClearedAt">人が手入力の高さを空にした時刻（高さの設定がないパネルだけ）。それより古い AGV の測定を捨てる。</param>
internal abstract record MapState(
    ImmutableDictionary<PanelId, CarrierHeightSetting> Heights,
    ImmutableDictionary<PanelId, DateTimeOffset> ClearedAt)
{
    /// <summary>まだ何も公開していない。</summary>
    public static MapState Empty { get; } = new NotPublishedState(ImmutableDictionary<PanelId, CarrierHeightSetting>.Empty, ImmutableDictionary<PanelId, DateTimeOffset>.Empty);

    /// <summary>今の版（画面とほかのコンテキストに見せる形）。</summary>
    public abstract CurrentMap Current { get; }

    /// <summary>今の版の番号（まだなら 0）。</summary>
    public abstract int Version { get; }

    /// <summary>今の版が、今の検証の決まりに合わないところ（読み直した版だけ。公開した版は空）。</summary>
    public abstract IReadOnlyList<MapValidationError> Problems { get; }

    /// <summary>その高さの変え方を、使うか。<see cref="CarrierHeightSaveResult.Saved"/> なら、残してから <see cref="Apply"/> する。</summary>
    public abstract CarrierHeightSaveResult Check(PanelId panel, CarrierHeightChange change);

    /// <summary>次の番号の版として公開した状態（公開する版は、検証を通っている）。</summary>
    public PublishedState Publish(MapSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return new PublishedState(snapshot, Version + 1, [], Heights, ClearedAt);
    }

    /// <summary>読み直した版の状態（起動のとき）。</summary>
    public PublishedState Restore(int version, MapSnapshot snapshot, IReadOnlyList<MapValidationError> problems) =>
        new(snapshot, version, problems, Heights, ClearedAt);

    /// <summary>そのパネルのキャリアの高さ（設定がなければ <see cref="CarrierHeightState.None"/>）。</summary>
    public CarrierHeightState HeightOf(PanelId panel) =>
        Heights.TryGetValue(panel, out var height) ? height : CarrierHeightState.None;

    /// <summary>
    /// その版にしたら、受け渡しパネル（特殊消耗品受け渡しパネルを含む）でなくなるパネルのうち、高さか空にした時刻を持つもの
    /// （同じ ID の受け渡しパネルをあとで置き直したときに、前の高さを使わないために消す）。
    /// </summary>
    public IReadOnlyList<PanelId> HeightsLostBy(MapSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return [.. Heights.Keys.Concat(ClearedAt.Keys).Where(panel => !IsTransferPanel(snapshot, panel))];
    }

    /// <summary>高さの変え方を当てた状態（残せたあとに呼ぶ）。</summary>
    public MapState Apply(PanelId panel, CarrierHeightChange change) => change switch
    {
        CarrierHeightSet set => this with { Heights = Heights.SetItem(panel, set.Setting), ClearedAt = ClearedAt.Remove(panel) },
        CarrierHeightCleared => this with { Heights = Heights.Remove(panel), ClearedAt = ClearedAt.Remove(panel) },
        CarrierHeightClearedAt cleared => this with { Heights = Heights.Remove(panel), ClearedAt = ClearedAt.SetItem(panel, cleared.At) },
        _ => throw new InvalidOperationException($"想定していないキャリアの高さの変え方です：{change}"),
    };

    /// <summary>キャリアの高さを持てるパネル（受け渡しパネルと、特殊消耗品受け渡しパネル）か。</summary>
    public static bool IsTransferPanel(MapSnapshot map, PanelId panel)
    {
        ArgumentNullException.ThrowIfNull(map);
        return map.Panels.Any(p => p.Id == panel && p.Type is PanelType.Transfer or PanelType.SpecialTransfer);
    }
}

/// <summary>まだ何も公開していない。高さは設定できない。</summary>
internal sealed record NotPublishedState(
    ImmutableDictionary<PanelId, CarrierHeightSetting> Heights,
    ImmutableDictionary<PanelId, DateTimeOffset> ClearedAt) : MapState(Heights, ClearedAt)
{
    public override CurrentMap Current => CurrentMap.NotPublished;

    public override int Version => 0;

    public override IReadOnlyList<MapValidationError> Problems => [];

    public override CarrierHeightSaveResult Check(PanelId panel, CarrierHeightChange change) => CarrierHeightSaveResult.NoMap;
}

/// <summary>公開した版がある。</summary>
internal sealed record PublishedState(
    MapSnapshot Snapshot,
    int PublishedVersion,
    IReadOnlyList<MapValidationError> PublishedProblems,
    ImmutableDictionary<PanelId, CarrierHeightSetting> Heights,
    ImmutableDictionary<PanelId, DateTimeOffset> ClearedAt) : MapState(Heights, ClearedAt)
{
    public override CurrentMap Current => new PublishedMap(Snapshot);

    public override int Version => PublishedVersion;

    public override IReadOnlyList<MapValidationError> Problems => PublishedProblems;

    /// <summary>
    /// 公開中の版の受け渡しパネルでなければ断る。AGV が測った高さは、新しい設定があるか、人が空にした時刻より古ければ使わない（同じ時刻なら使う）。
    /// 人が入れた高さと空にしたことは、いつも使う。
    /// </summary>
    public override CarrierHeightSaveResult Check(PanelId panel, CarrierHeightChange change)
    {
        if (!IsTransferPanel(Snapshot, panel))
        {
            return CarrierHeightSaveResult.NotTransferPanel;
        }

        return change is CarrierHeightSet { Setting: { Source: CarrierHeightSource.Measured, SetAt: var setAt } }
            && ((Heights.TryGetValue(panel, out var existing) && existing.SetAt > setAt) || (ClearedAt.TryGetValue(panel, out var clearedAt) && clearedAt > setAt))
            ? CarrierHeightSaveResult.Superseded
            : CarrierHeightSaveResult.Saved;
    }
}
