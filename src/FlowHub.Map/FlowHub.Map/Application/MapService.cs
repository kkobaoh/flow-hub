using FlowHub.Map.Contracts;

namespace FlowHub.Map.Application;

/// <summary>
/// マップのコンテキストの窓口。今の版とキャリアの高さを手元に持ち、公開、キャリアの高さの設定、下書きの保存を行う。
/// 残すのは <see cref="IMapRepository"/> に頼み、残してから手元を変える（残せなかったら、手元は変えない）。
/// </summary>
/// <remarks>キャリアの高さは、たびたび変わり、経路探索や予約に関係しないので、スナップショット（版）とは別に持つ。</remarks>
internal sealed class MapService(IMapRepository repository) : IMapEditor
{
    private readonly Lock _lock = new();
    private readonly Dictionary<PanelId, CarrierHeightSetting> _heights = [];

    // 人が手入力の高さを空にした時刻（高さの設定がないパネルだけ）。それより古い AGV の測定を捨てる
    private readonly Dictionary<PanelId, DateTimeOffset> _clearedAt = [];
    private MapSnapshot? _current;
    private int _version;

    /// <summary>今の版が、今の検証の決まりに合わないところ（読み直した版だけ。公開した版は空）。</summary>
    private IReadOnlyList<MapValidationError> _problems = [];

    public CurrentMap Current
    {
        get
        {
            lock (_lock)
            {
                return _current is { } map ? new PublishedMap(map) : CurrentMap.NotPublished;
            }
        }
    }

    public int CurrentVersion
    {
        get
        {
            lock (_lock)
            {
                return _version;
            }
        }
    }

    public IReadOnlyList<MapValidationError> CurrentProblems
    {
        get
        {
            lock (_lock)
            {
                return _problems;
            }
        }
    }

    /// <summary>一番新しい版とキャリアの高さを読んで、手元に置く（開いたとき）。</summary>
    internal async Task LoadAsync(CancellationToken cancellationToken)
    {
        var stored = await repository.LoadAsync(cancellationToken).ConfigureAwait(false);
        lock (_lock)
        {
            switch (stored.Latest)
            {
                case PublishedVersion published:
                    _current = published.Snapshot;
                    _version = published.Version;
                    _problems = published.Problems;
                    break;
                case NoPublishedVersion:
                    break;
                default:
                    throw new InvalidOperationException($"想定していない版の読み方です：{stored.Latest}");
            }

            foreach (var (panel, setting) in stored.CarrierHeights)
            {
                if (_current is { } map && IsTransferPanel(map, panel))
                {
                    _heights[panel] = setting; // 残したときに確かめているので、もう一度は確かめない
                }
                else
                {
                    // 版を残してから高さを消すまでのあいだに落ちたときの残り。今の版の受け渡しパネルでないので消す
                    repository.SaveCarrierHeight(panel, new CarrierHeightCleared());
                }
            }

            foreach (var (panel, at) in stored.ClearedAt)
            {
                if (_current is { } map && IsTransferPanel(map, panel))
                {
                    _clearedAt[panel] = at;
                }
                else
                {
                    repository.SaveCarrierHeight(panel, new CarrierHeightCleared());
                }
            }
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
        lock (_lock)
        {
            // 受け渡しパネルでなくなるパネルの高さを、先に消す。消せなければ公開しない（版も番号も変えない）。
            // 消せたぶんの高さは戻さない（測り直せばよい。2026-12-10 に決定）
            foreach (var panel in _heights.Keys.Concat(_clearedAt.Keys).Where(panel => !IsTransferPanel(snapshot, panel)).ToArray())
            {
                Change(panel, new CarrierHeightCleared());
            }

            var version = _version + 1;
            repository.SaveVersion(version, snapshot);
            _current = snapshot;
            _version = version;
            _problems = []; // 公開する版は、検証を通っている
        }
    }

    public CarrierHeightState CarrierHeightOf(PanelId panel)
    {
        lock (_lock)
        {
            return _heights.TryGetValue(panel, out var height) ? height : CarrierHeightState.None;
        }
    }

    /// <summary>
    /// AGV が測ったキャリアの高さを設定する。新しく設定されたほうを使い、使うことにしたら残す。人が空にした時刻より古い測定は捨てる（同じ時刻なら使う）。
    /// </summary>
    public void SetCarrierHeight(PanelId panel, int heightMm, DateTimeOffset setAt)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(heightMm);
        lock (_lock)
        {
            var map = _current ?? throw new InvalidOperationException("マップを公開する前は、キャリアの高さを設定できません。");
            if (!IsTransferPanel(map, panel))
            {
                throw new ArgumentException($"{panel} は受け渡しパネルではありません。", nameof(panel));
            }

            if (_heights.TryGetValue(panel, out var existing) && existing.SetAt > setAt)
            {
                return; // すでに新しい設定がある
            }

            if (_clearedAt.TryGetValue(panel, out var clearedAt) && clearedAt > setAt)
            {
                return; // 人が空にする前に測ったもの（遅れて届いた）
            }

            Change(panel, new CarrierHeightSet(new CarrierHeightSetting(heightMm, CarrierHeightSource.Measured, setAt)));
        }
    }

    public CarrierHeightSaveResult SetManualCarrierHeight(PanelId panel, int heightMm, DateTimeOffset setAt)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(heightMm);
        return ChangeManually(panel, new CarrierHeightSet(new CarrierHeightSetting(heightMm, CarrierHeightSource.Manual, setAt)));
    }

    public CarrierHeightSaveResult ClearManualCarrierHeight(PanelId panel, DateTimeOffset setAt) =>
        ChangeManually(panel, new CarrierHeightClearedAt(setAt));

    /// <summary>人が画面から入れた高さを、公開中の版の受け渡しパネルなら残して使う。</summary>
    private CarrierHeightSaveResult ChangeManually(PanelId panel, CarrierHeightChange change)
    {
        lock (_lock)
        {
            if (_current is not { } map)
            {
                return CarrierHeightSaveResult.NoMap;
            }

            if (!IsTransferPanel(map, panel))
            {
                return CarrierHeightSaveResult.NotTransferPanel;
            }

            Change(panel, change);
            return CarrierHeightSaveResult.Saved;
        }
    }

    // ---- 下書き ----

    public MapDraftState ReadDraft()
    {
        lock (_lock)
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
        lock (_lock)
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
        lock (_lock)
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

    /// <summary>キャリアの高さを残してから、手元を変える（ロックの中で呼ぶ）。</summary>
    private void Change(PanelId panel, CarrierHeightChange change)
    {
        repository.SaveCarrierHeight(panel, change);
        switch (change)
        {
            case CarrierHeightSet set:
                _heights[panel] = set.Setting;
                _clearedAt.Remove(panel);
                break;
            case CarrierHeightCleared:
                _heights.Remove(panel);
                _clearedAt.Remove(panel);
                break;
            case CarrierHeightClearedAt cleared:
                _heights.Remove(panel);
                _clearedAt[panel] = cleared.At;
                break;
            default:
                throw new InvalidOperationException($"想定していないキャリアの高さの変え方です：{change}");
        }
    }

    /// <summary>キャリアの高さを持てるパネル（受け渡しパネルと、特殊消耗品受け渡しパネル）か。</summary>
    private static bool IsTransferPanel(MapSnapshot map, PanelId panel) =>
        map.Panels.Any(p => p.Id == panel && p.Type is PanelType.Transfer or PanelType.SpecialTransfer);
}
