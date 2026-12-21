namespace FlowHub.Map.Contracts;

/// <summary>
/// マップを読む側（交通整理、配車）の窓口。今の版のスナップショットと、受け渡しパネルごとのキャリアの高さを持つ。
/// </summary>
/// <remarks>
/// <para>キャリアの高さは、たびたび変わり、経路探索や予約に関係しないので、スナップショット（版）とは別に持つ。</para>
/// <para>
/// 読むもの（今の版、番号、高さ）は、待たずにすぐ返す。書くものは、1つずつ順に行うので非同期で返す（2026-12-21。ロックを使わない形）。
/// 書く口に渡す <see cref="CancellationToken"/> は、始める前に取り消せば行わない。始めたあとは、最後まで行う。
/// </para>
/// </remarks>
public interface IMapStore
{
    /// <summary>今の版のマップ（まだ公開していないこともある）。</summary>
    CurrentMap Current { get; }

    /// <summary>今の版の番号（公開した順に 1 から）。まだ公開していなければ 0。</summary>
    int CurrentVersion { get; }

    /// <summary>
    /// 今の版が、今の検証の決まりに合わないところ（起動のときに読み直した版が、あとから足した決まりに合わないとき）。
    /// 空でなければ、直して公開し直すまで、運転をスタートさせない（docs/domain/traffic.md「パネルとマップ」）。公開した版は、いつも空。
    /// </summary>
    IReadOnlyList<MapValidationError> CurrentProblems { get; }

    /// <summary>受け渡しパネルのキャリアを下げる高さの設定（高さ、出どころ、日時。設定されていないこともある）。</summary>
    CarrierHeightState CarrierHeightOf(PanelId panel);

    /// <summary>
    /// AGV が測ったキャリアの高さを設定する。新しく設定されたほうを使う（古ければ <see cref="CarrierHeightSaveResult.Superseded"/>）。
    /// マップを公開する前なら <see cref="CarrierHeightSaveResult.NoMap"/>、受け渡しパネル（特殊消耗品受け渡しパネルを含む）でなければ
    /// <see cref="CarrierHeightSaveResult.NotTransferPanel"/> を返し、保存しない。
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">高さが 1 未満のとき（頼みの誤り）。</exception>
    Task<CarrierHeightSaveResult> SetCarrierHeightAsync(PanelId panel, int heightMm, DateTimeOffset setAt, CancellationToken cancellationToken);
}

/// <summary>
/// マップを編集する側（組み立て。画面の窓口と初期データ）の窓口。読む側の窓口に、公開、キャリアの高さの手入力、下書きを加える。
/// </summary>
public interface IMapEditor : IMapStore
{
    /// <summary>マップを公開して、次の番号の今の版にする。</summary>
    Task PublishAsync(MapSnapshot snapshot, CancellationToken cancellationToken);

    /// <summary>
    /// 人が画面から入れたキャリアの高さを設定する。すぐ使う。
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">高さが 1 未満のとき（頼みの誤り）。</exception>
    Task<CarrierHeightSaveResult> SetManualCarrierHeightAsync(PanelId panel, int heightMm, DateTimeOffset setAt, CancellationToken cancellationToken);

    /// <summary>人が画面からキャリアの高さを空にした。設定なしにする（次に下げるときに AGV が測る）。空にした時刻を残し、それより古い AGV の測定は捨てる。</summary>
    Task<CarrierHeightSaveResult> ClearManualCarrierHeightAsync(PanelId panel, DateTimeOffset setAt, CancellationToken cancellationToken);

    /// <summary>今の下書き。</summary>
    Task<MapDraftState> ReadDraftAsync(CancellationToken cancellationToken);

    /// <summary>
    /// 下書きを保存する（検証しない）。読んだときの番号が今の番号と違えば（ほかの人が保存したか消した）、上書きせずに断る。
    /// </summary>
    Task<MapDraftSave> SaveDraftAsync(int expectedRevision, MapDraft draft, DateTimeOffset savedAt, CancellationToken cancellationToken);

    /// <summary>下書きを消す（公開したとき）。番号は進める（消す前に読んだ人の保存を断るため）。</summary>
    Task DeleteDraftAsync(CancellationToken cancellationToken);
}

/// <summary>今の版のマップ。</summary>
public abstract record CurrentMap
{
    /// <summary>まだ公開していない。</summary>
    public static CurrentMap NotPublished { get; } = new NoPublishedMap();
}

/// <summary>まだ公開していない。</summary>
public sealed record NoPublishedMap : CurrentMap;

/// <summary>公開中の版のマップ。</summary>
public sealed record PublishedMap(MapSnapshot Snapshot) : CurrentMap;
