namespace FlowHub.Map.Contracts;

/// <summary>
/// マップを読む側（交通整理、配車）の窓口。今の版のスナップショットと、受け渡しパネルごとのキャリアの高さを持つ。
/// </summary>
/// <remarks>
/// キャリアの高さは、たびたび変わり、経路探索や予約に関係しないので、スナップショット（版）とは別に持つ。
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
    CarrierHeightSaveResult SetCarrierHeight(PanelId panel, int heightMm, DateTimeOffset setAt);

}

/// <summary>
/// マップを編集する側（組み立て。画面の窓口と初期データ）の窓口。読む側の窓口に、公開、キャリアの高さの手入力、下書きを加える。
/// </summary>
public interface IMapEditor : IMapStore
{
    /// <summary>マップを公開して、次の番号の今の版にする。</summary>
    void Publish(MapSnapshot snapshot);

    /// <summary>
    /// 人が画面から入れたキャリアの高さを設定する。すぐ使う。
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">高さが 1 未満のとき（頼みの誤り）。</exception>
    CarrierHeightSaveResult SetManualCarrierHeight(PanelId panel, int heightMm, DateTimeOffset setAt);

    /// <summary>人が画面からキャリアの高さを空にした。設定なしにする（次に下げるときに AGV が測る）。空にした時刻を残し、それより古い AGV の測定は捨てる。</summary>
    CarrierHeightSaveResult ClearManualCarrierHeight(PanelId panel, DateTimeOffset setAt);

    /// <summary>今の下書き。</summary>
    MapDraftState ReadDraft();

    /// <summary>
    /// 下書きを保存する（検証しない）。読んだときの番号が今の番号と違えば（ほかの人が保存したか消した）、上書きせずに断る。
    /// </summary>
    MapDraftSave SaveDraft(int expectedRevision, MapDraft draft, DateTimeOffset savedAt);

    /// <summary>下書きを消す（公開したとき）。番号は進める（消す前に読んだ人の保存を断るため）。</summary>
    void DeleteDraft();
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
