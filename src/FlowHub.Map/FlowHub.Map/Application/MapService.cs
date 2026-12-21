using FlowHub.Map.Contracts;
using FlowHub.Map.Domain;

namespace FlowHub.Map.Application;

/// <summary>
/// マップのコンテキストの窓口。今の版とキャリアの高さを手元に持ち、公開、キャリアの高さの設定、下書きの保存を行う。
/// 残すのは <see cref="IMapRepository"/> に頼み、残してから手元を変える（残せなかったら、手元は変えない）。
/// </summary>
/// <remarks>
/// <para>キャリアの高さは、たびたび変わり、経路探索や予約に関係しないので、スナップショット（版）とは別に持つ。</para>
/// <para>
/// ロックは使わない（2026-12-21。Map で試す）。書き換え（公開、キャリアの高さ）は、版と高さのメールボックスが1件ずつ順に行い、
/// 残してから、作り直した今の状態（<see cref="MapState"/>）と差し替える。読む側は、今の状態をそのまま読む（差し替える前か後のどちらかを、まるごと読む）。
/// 下書きは、別のメールボックスで順に読み書きする（下書きを残しているあいだも、版や高さを変えられるように）。
/// </para>
/// </remarks>
/// <param name="initial">はじめの状態（DB を使わないマップを、公開した版つきで作るとき。残す先にも同じ版を残しておく）。</param>
internal sealed class MapService(IMapRepository repository, MapState? initial = null) : IMapEditor
{
    // 版と高さを書き換える処理役。残す先の版と高さの部分は、ここからだけ呼ぶ
    private readonly Mailbox _maps = new();

    // 下書きを読み書きする処理役。残す先の下書きの部分は、ここからだけ呼ぶ
    private readonly Mailbox _drafts = new();

    // 今の状態。書き換えるのは版と高さの処理役だけ
    private volatile MapState _state = initial ?? MapState.Empty;

    public CurrentMap Current => _state.Current;

    public int CurrentVersion => _state.Version;

    public IReadOnlyList<MapValidationError> CurrentProblems => _state.Problems;

    public CarrierHeightState CarrierHeightOf(PanelId panel) => _state.HeightOf(panel);

    /// <summary>一番新しい版とキャリアの高さを読んで、手元に置く（開いたとき）。</summary>
    internal async Task LoadAsync(CancellationToken cancellationToken)
    {
        var stored = await repository.LoadAsync(cancellationToken).ConfigureAwait(false);
        await _maps.PostAsync(
            () =>
            {
                var state = stored.Latest switch
                {
                    PublishedVersion published => MapState.Empty.Restore(published.Version, published.Snapshot, published.Problems),
                    NoPublishedVersion => MapState.Empty,
                    _ => throw new InvalidOperationException($"想定していない版の読み方です：{stored.Latest}"),
                };

                bool Kept(PanelId panel) => state is PublishedState { Snapshot: var map } && MapState.IsTransferPanel(map, panel);

                foreach (var (panel, setting) in stored.CarrierHeights)
                {
                    if (Kept(panel))
                    {
                        state = state.Apply(panel, new CarrierHeightSet(setting)); // 残したときに確かめているので、もう一度は確かめない
                    }
                    else
                    {
                        // 版を残してから高さを消すまでのあいだに落ちたときの残り。今の版の受け渡しパネルでないので消す
                        repository.SaveCarrierHeight(panel, new CarrierHeightCleared());
                    }
                }

                foreach (var (panel, at) in stored.ClearedAt)
                {
                    if (Kept(panel))
                    {
                        state = state.Apply(panel, new CarrierHeightClearedAt(at));
                    }
                    else
                    {
                        repository.SaveCarrierHeight(panel, new CarrierHeightCleared());
                    }
                }

                _state = state;
                return true;
            },
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// マップを公開する。次の番号の版として残してから、今の版にする。
    /// 新しい版で受け渡しパネル（特殊消耗品受け渡しパネルを含む）でなくなったパネルのキャリアの高さは消す
    /// （同じ ID の受け渡しパネルをあとで置き直したときに、前の高さを使わないため）。
    /// </summary>
    public Task PublishAsync(MapSnapshot snapshot, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return _maps.PostAsync(
            () =>
            {
                // 受け渡しパネルでなくなるパネルの高さを、先に消す。消せなければ公開しない（版も番号も変えない）。
                // 消せたぶんの高さは戻さない（測り直せばよい。2026-12-10 に決定）
                foreach (var panel in _state.HeightsLostBy(snapshot))
                {
                    Change(panel, new CarrierHeightCleared());
                }

                var published = _state.Publish(snapshot);
                repository.SaveVersion(published.Version, snapshot);
                _state = published;
                return true;
            },
            cancellationToken);
    }

    /// <summary>
    /// AGV が測ったキャリアの高さを設定する。新しく設定されたほうを使い、使うことにしたら残す。人が空にした時刻より古い測定は捨てる（同じ時刻なら使う）。
    /// </summary>
    public Task<CarrierHeightSaveResult> SetCarrierHeightAsync(PanelId panel, int heightMm, DateTimeOffset setAt, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(heightMm);
        return ChangeHeightAsync(panel, new CarrierHeightSet(new CarrierHeightSetting(heightMm, CarrierHeightSource.Measured, setAt)), cancellationToken);
    }

    public Task<CarrierHeightSaveResult> SetManualCarrierHeightAsync(PanelId panel, int heightMm, DateTimeOffset setAt, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(heightMm);
        return ChangeHeightAsync(panel, new CarrierHeightSet(new CarrierHeightSetting(heightMm, CarrierHeightSource.Manual, setAt)), cancellationToken);
    }

    public Task<CarrierHeightSaveResult> ClearManualCarrierHeightAsync(PanelId panel, DateTimeOffset setAt, CancellationToken cancellationToken) =>
        ChangeHeightAsync(panel, new CarrierHeightClearedAt(setAt), cancellationToken);

    /// <summary>高さを、今の状態が使うと決めたら（<see cref="MapState.Check"/>）残して使う。人が入れたときも AGV が測ったときも、ここを通す。</summary>
    private Task<CarrierHeightSaveResult> ChangeHeightAsync(PanelId panel, CarrierHeightChange change, CancellationToken cancellationToken) =>
        _maps.PostAsync(
            () =>
            {
                var result = _state.Check(panel, change);
                if (result == CarrierHeightSaveResult.Saved)
                {
                    Change(panel, change);
                }

                return result;
            },
            cancellationToken);

    // ---- 下書き ----

    public Task<MapDraftState> ReadDraftAsync(CancellationToken cancellationToken) =>
        _drafts.PostAsync(repository.ReadDraft, cancellationToken);

    /// <summary>
    /// 下書きを保存する（検証しない）。読んだときの番号が今の番号と違えば（ほかの人が保存したか消した）、上書きせずに断る。
    /// </summary>
    public Task<MapDraftSave> SaveDraftAsync(int expectedRevision, MapDraft draft, DateTimeOffset savedAt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(draft);
        return _drafts.PostAsync(
            () =>
            {
                var current = repository.ReadDraft().Revision;
                if (current != expectedRevision)
                {
                    return new MapDraftSave(MapDraftSaveResult.Stale, current);
                }

                var next = new MapDraftState(current + 1, new SavedMapDraft(draft, savedAt));
                repository.WriteDraft(next);
                return new MapDraftSave(MapDraftSaveResult.Saved, next.Revision);
            },
            cancellationToken);
    }

    /// <summary>下書きを消す（公開したとき）。番号は進める（消す前に読んだ人の保存を断るため）。一度も保存していなければ、何もしない。</summary>
    public Task DeleteDraftAsync(CancellationToken cancellationToken) =>
        _drafts.PostAsync(
            () =>
            {
                var current = repository.ReadDraft().Revision;
                if (current != 0)
                {
                    repository.WriteDraft(new MapDraftState(current + 1, DraftContent.None));
                }

                return true;
            },
            cancellationToken);

    /// <summary>残してある版の番号（小さい順）。版を残すのと重ならないように、版と高さの処理役が読む。</summary>
    internal Task<IReadOnlyList<int>> GetPublishedVersionsAsync(CancellationToken cancellationToken) =>
        _maps.PostAsync(() => repository.GetPublishedVersionsAsync(cancellationToken), cancellationToken).Unwrap();

    /// <summary>キャリアの高さを残してから、今の状態を差し替える（版と高さの処理役の中で呼ぶ）。</summary>
    private void Change(PanelId panel, CarrierHeightChange change)
    {
        repository.SaveCarrierHeight(panel, change);
        _state = _state.Apply(panel, change);
    }
}
