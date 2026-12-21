using System.Collections.Immutable;
using FlowHub.Map.Contracts;

namespace FlowHub.Map.Application;

/// <summary>
/// マップのコンテキストの窓口。今の版とキャリアの高さを手元に持ち、公開、キャリアの高さの設定、下書きの保存を行う。
/// 残すのは <see cref="IMapRepository"/> に頼み、残してから手元を変える（残せなかったら、手元は変えない）。
/// </summary>
/// <remarks>キャリアの高さは、たびたび変わり、経路探索や予約に関係しないので、スナップショット（版）とは別に持つ。</remarks>
internal sealed class MapService(IMapRepository repository) : IMapEditor
{
    // 書き換え（公開、キャリアの高さ）は1つずつ順に行う。読む側は、このロックを取らずに、今の写し（_state）を読む
    private readonly Lock _writeLock = new();

    // 下書きは、版や高さとは別のロックで順に読み書きする（下書きを残しているあいだも、版や高さを変えられるように）
    private readonly Lock _draftLock = new();

    // 今の版、番号、高さの写し。残してから、作り直したものと差し替える（読む側は、差し替える前か後のどちらかを、まるごと読む）
    private volatile MapState _state = MapState.Empty;

    public CurrentMap Current => _state.Map is { } map ? new PublishedMap(map) : CurrentMap.NotPublished;

    public int CurrentVersion => _state.Version;

    public IReadOnlyList<MapValidationError> CurrentProblems => _state.Problems;

    /// <summary>一番新しい版とキャリアの高さを読んで、手元に置く（開いたとき）。</summary>
    internal async Task LoadAsync(CancellationToken cancellationToken)
    {
        var stored = await repository.LoadAsync(cancellationToken).ConfigureAwait(false);
        lock (_writeLock)
        {
            var state = stored.Latest switch
            {
                PublishedVersion published => MapState.Empty with { Map = published.Snapshot, Version = published.Version, Problems = published.Problems },
                NoPublishedVersion => MapState.Empty,
                _ => throw new InvalidOperationException($"想定していない版の読み方です：{stored.Latest}"),
            };

            foreach (var (panel, setting) in stored.CarrierHeights)
            {
                if (state.Map is { } map && IsTransferPanel(map, panel))
                {
                    state = state with { Heights = state.Heights.SetItem(panel, setting) }; // 残したときに確かめているので、もう一度は確かめない
                }
                else
                {
                    // 版を残してから高さを消すまでのあいだに落ちたときの残り。今の版の受け渡しパネルでないので消す
                    repository.SaveCarrierHeight(panel, new CarrierHeightCleared());
                }
            }

            foreach (var (panel, at) in stored.ClearedAt)
            {
                if (state.Map is { } map && IsTransferPanel(map, panel))
                {
                    state = state with { ClearedAt = state.ClearedAt.SetItem(panel, at) };
                }
                else
                {
                    repository.SaveCarrierHeight(panel, new CarrierHeightCleared());
                }
            }

            _state = state;
        }
    }

    /// <summary>
    /// マップを公開する。次の番号の版として残してから、今の版にする。
    /// 新しい版で受け渡しパネル（特殊消耗品受け渡しパネルを含む）でなくなったパネルのキャリアの高さは消す
    /// （同じ ID の受け渡しパネルをあとで置き直したときに、前の高さを使わないため）。
    /// </summary>
    public void Publish(MapSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        lock (_writeLock)
        {
            // 受け渡しパネルでなくなるパネルの高さを、先に消す。消せなければ公開しない（版も番号も変えない）。
            // 消せたぶんの高さは戻さない（測り直せばよい。2026-12-10 に決定）
            foreach (var panel in _state.Heights.Keys.Concat(_state.ClearedAt.Keys).Where(panel => !IsTransferPanel(snapshot, panel)).ToArray())
            {
                Change(panel, new CarrierHeightCleared());
            }

            var version = _state.Version + 1;
            repository.SaveVersion(version, snapshot);
            _state = _state with { Map = snapshot, Version = version, Problems = [] }; // 公開する版は、検証を通っている
        }
    }

    public CarrierHeightState CarrierHeightOf(PanelId panel) =>
        _state.Heights.TryGetValue(panel, out var height) ? height : CarrierHeightState.None;

    /// <summary>
    /// AGV が測ったキャリアの高さを設定する。新しく設定されたほうを使い、使うことにしたら残す。人が空にした時刻より古い測定は捨てる（同じ時刻なら使う）。
    /// </summary>
    public CarrierHeightSaveResult SetCarrierHeight(PanelId panel, int heightMm, DateTimeOffset setAt)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(heightMm);
        return ChangeHeight(panel, new CarrierHeightSet(new CarrierHeightSetting(heightMm, CarrierHeightSource.Measured, setAt)), IsSuperseded);

        bool IsSuperseded() =>
            (_state.Heights.TryGetValue(panel, out var existing) && existing.SetAt > setAt) // すでに新しい設定がある
            || (_state.ClearedAt.TryGetValue(panel, out var clearedAt) && clearedAt > setAt); // 人が空にする前に測ったもの（遅れて届いた）
    }

    public CarrierHeightSaveResult SetManualCarrierHeight(PanelId panel, int heightMm, DateTimeOffset setAt)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(heightMm);
        return ChangeHeight(panel, new CarrierHeightSet(new CarrierHeightSetting(heightMm, CarrierHeightSource.Manual, setAt)), static () => false);
    }

    public CarrierHeightSaveResult ClearManualCarrierHeight(PanelId panel, DateTimeOffset setAt) =>
        ChangeHeight(panel, new CarrierHeightClearedAt(setAt), static () => false);

    /// <summary>
    /// 高さを、公開中の版の受け渡しパネルなら残して使う。人が入れたときも AGV が測ったときも、ここを通す。
    /// <paramref name="isSuperseded"/> は、ロックの中で、もっと新しい設定があるかを確かめる（人が入れたものは、いつも使う）。
    /// </summary>
    private CarrierHeightSaveResult ChangeHeight(PanelId panel, CarrierHeightChange change, Func<bool> isSuperseded)
    {
        lock (_writeLock)
        {
            if (_state.Map is not { } map)
            {
                return CarrierHeightSaveResult.NoMap;
            }

            if (!IsTransferPanel(map, panel))
            {
                return CarrierHeightSaveResult.NotTransferPanel;
            }

            if (isSuperseded())
            {
                return CarrierHeightSaveResult.Superseded;
            }

            Change(panel, change);
            return CarrierHeightSaveResult.Saved;
        }
    }

    // ---- 下書き ----

    public MapDraftState ReadDraft()
    {
        lock (_draftLock)
        {
            return repository.ReadDraft();
        }
    }

    /// <summary>
    /// 下書きを保存する（検証しない）。読んだときの番号が今の番号と違えば（ほかの人が保存したか消した）、上書きせずに断る。
    /// </summary>
    public MapDraftSave SaveDraft(int expectedRevision, MapDraft draft, DateTimeOffset savedAt)
    {
        ArgumentNullException.ThrowIfNull(draft);
        lock (_draftLock)
        {
            var current = repository.ReadDraft().Revision;
            if (current != expectedRevision)
            {
                return new MapDraftSave(MapDraftSaveResult.Stale, current);
            }

            var next = new MapDraftState(current + 1, new SavedMapDraft(draft, savedAt));
            repository.WriteDraft(next);
            return new MapDraftSave(MapDraftSaveResult.Saved, next.Revision);
        }
    }

    /// <summary>下書きを消す（公開したとき）。番号は進める（消す前に読んだ人の保存を断るため）。一度も保存していなければ、何もしない。</summary>
    public void DeleteDraft()
    {
        lock (_draftLock)
        {
            var current = repository.ReadDraft().Revision;
            if (current == 0)
            {
                return;
            }

            repository.WriteDraft(new MapDraftState(current + 1, DraftContent.None));
        }
    }

    /// <summary>残してある版の番号（小さい順）。</summary>
    internal Task<IReadOnlyList<int>> GetPublishedVersionsAsync(CancellationToken cancellationToken) =>
        repository.GetPublishedVersionsAsync(cancellationToken);

    /// <summary>キャリアの高さを残してから、手元の写しを差し替える（書き換えのロックの中で呼ぶ）。</summary>
    private void Change(PanelId panel, CarrierHeightChange change)
    {
        repository.SaveCarrierHeight(panel, change);
        var state = _state;
        _state = change switch
        {
            CarrierHeightSet set => state with { Heights = state.Heights.SetItem(panel, set.Setting), ClearedAt = state.ClearedAt.Remove(panel) },
            CarrierHeightCleared => state with { Heights = state.Heights.Remove(panel), ClearedAt = state.ClearedAt.Remove(panel) },
            CarrierHeightClearedAt cleared => state with { Heights = state.Heights.Remove(panel), ClearedAt = state.ClearedAt.SetItem(panel, cleared.At) },
            _ => throw new InvalidOperationException($"想定していないキャリアの高さの変え方です：{change}"),
        };
    }

    /// <summary>キャリアの高さを持てるパネル（受け渡しパネルと、特殊消耗品受け渡しパネル）か。</summary>
    private static bool IsTransferPanel(MapSnapshot map, PanelId panel) =>
        map.Panels.Any(p => p.Id == panel && p.Type is PanelType.Transfer or PanelType.SpecialTransfer);

    /// <summary>手元の写し。変えるときは作り直す（読む側がロックなしで読めるように）。</summary>
    /// <param name="Map">今の版（まだ公開していなければ null）。</param>
    /// <param name="Version">今の版の番号（まだなら 0）。</param>
    /// <param name="Problems">今の版が、今の検証の決まりに合わないところ（読み直した版だけ。公開した版は空）。</param>
    /// <param name="Heights">受け渡しパネルのキャリアの高さ。</param>
    /// <param name="ClearedAt">人が手入力の高さを空にした時刻（高さの設定がないパネルだけ）。それより古い AGV の測定を捨てる。</param>
    private sealed record MapState(
        MapSnapshot? Map,
        int Version,
        IReadOnlyList<MapValidationError> Problems,
        ImmutableDictionary<PanelId, CarrierHeightSetting> Heights,
        ImmutableDictionary<PanelId, DateTimeOffset> ClearedAt)
    {
        public static MapState Empty { get; } = new(null, 0, [], ImmutableDictionary<PanelId, CarrierHeightSetting>.Empty, ImmutableDictionary<PanelId, DateTimeOffset>.Empty);
    }
}
