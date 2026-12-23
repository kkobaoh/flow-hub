namespace FlowHub.Map.Contracts;

/// <summary>
/// マップを編集する側（組み立て。画面の窓口と初期データ）の窓口。今のマップとキャリアの高さの窓口に、公開、キャリアの高さの手入力、下書きを加える。
/// </summary>
public interface IMapEditor : IMapReader, ICarrierHeights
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
    MapDraftSaveOutcome SaveDraft(int expectedRevision, MapDraft draft, DateTimeOffset savedAt);

    /// <summary>下書きを消す（公開したとき）。番号は進める（消す前に読んだ人の保存を断るため）。</summary>
    void DeleteDraft();
}
