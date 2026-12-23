namespace FlowHub.Map.Contracts;

/// <summary>
/// 受け渡しパネルごとの、キャリアを下げる高さの窓口（交通整理）。高さを読み、AGV が測った高さを残す。
/// </summary>
/// <remarks>
/// キャリアの高さは、たびたび変わり、経路探索や予約に関係しないので、スナップショット（版）とは別に持つ。
/// </remarks>
public interface ICarrierHeights
{
    /// <summary>受け渡しパネルのキャリアを下げる高さの設定（高さ、出どころ、日時。設定されていないこともある）。</summary>
    CarrierHeightState CarrierHeightOf(PanelId panel);

    /// <summary>
    /// AGV が測ったキャリアの高さを設定する。新しく設定されたほうを使う（古ければ <see cref="CarrierHeightSaveResult.Superseded"/>）。
    /// マップを公開する前なら <see cref="CarrierHeightSaveResult.NoMap"/>、受け渡しパネル（特殊消耗品受け渡しパネルを含む）でなければ
    /// <see cref="CarrierHeightSaveResult.NotTransferPanel"/> を返し、保存しない。
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">高さが 1 未満のとき（頼みの誤り）。</exception>
    CarrierHeightSaveResult SetMeasuredCarrierHeight(PanelId panel, int heightMm, DateTimeOffset setAt);
}
