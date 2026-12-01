using FlowHub.Map.Application;
using FlowHub.Map.Infrastructure;

namespace FlowHub.Map;

/// <summary>
/// マップを読む側（交通整理、配車）の窓口。今の版のスナップショットと、受け渡しパネルごとのキャリアの高さを持つ。
/// </summary>
/// <remarks>
/// キャリアの高さは、たびたび変わり、経路探索や予約に関係しないので、スナップショット（版）とは別に持つ。
/// </remarks>
public interface IMapStore
{
    /// <summary>今の版のマップ。まだ公開していなければ null。</summary>
    MapSnapshot? Current { get; }

    /// <summary>今の版の番号（公開した順に 1 から）。まだ公開していなければ 0。</summary>
    int CurrentVersion { get; }

    /// <summary>受け渡しパネルのキャリアを下げる高さ（mm）。設定されていなければ null。</summary>
    int? CarrierHeightOf(PanelId panel);

    /// <summary>
    /// AGV が測ったキャリアの高さを設定する。新しく設定されたほうを使う。
    /// </summary>
    /// <exception cref="InvalidOperationException">マップを公開する前のとき。</exception>
    /// <exception cref="ArgumentException">受け渡しパネルでないとき。</exception>
    void SetCarrierHeight(PanelId panel, int heightMm, DateTimeOffset setAt);

    /// <summary>受け渡しパネルのキャリアの高さの設定（高さ、出どころ、日時）。設定されていなければ null。</summary>
    CarrierHeightSetting? CarrierHeightSettingOf(PanelId panel);
}

/// <summary>
/// マップを編集する側（組み立て。画面の窓口と初期データ）の窓口。読む側の窓口に、公開、キャリアの高さの手入力、下書きを加える。
/// </summary>
public interface IMapEditor : IMapStore
{
    /// <summary>マップを公開して、次の番号の今の版にする。</summary>
    void Publish(MapSnapshot snapshot);

    /// <summary>
    /// 人が画面から入れたキャリアの高さを設定する。すぐ使う。null なら設定なしにする（AGV が測る）。
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">高さが 1 未満のとき（頼みの誤り）。</exception>
    CarrierHeightSaveResult SetManualCarrierHeight(PanelId panel, int? heightMm, DateTimeOffset setAt);

    /// <summary>今の下書き。</summary>
    MapDraftState ReadDraft();

    /// <summary>
    /// 下書きを保存する（検証しない）。読んだときの番号が今の番号と違えば（ほかの人が保存したか消した）、上書きせずに断る。
    /// </summary>
    MapDraftSave SaveDraft(int expectedRevision, MapDraft draft, DateTimeOffset savedAt);

    /// <summary>下書きを消す（公開したとき）。番号は進める（消す前に読んだ人の保存を断るため）。</summary>
    void DeleteDraft();
}

/// <summary>
/// DB に残さないマップの窓口を作る（テストと、DB を使わない組み立てのため）。DB に残すものは <see cref="MapDatabase.OpenAsync"/> で開く。
/// </summary>
public static class InMemoryMap
{
    /// <summary>まだ何も公開していない、DB に残さないマップの窓口。</summary>
    public static IMapEditor Create() => new MapService(new InMemoryMapRepository());
}
