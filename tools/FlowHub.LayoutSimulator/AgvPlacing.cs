using FlowHub.Map.Contracts;
using FlowHub.Traffic.Contracts;

namespace FlowHub.LayoutSimulator;

/// <summary>コントロールステータスの切り替え（配車の <c>ChangeControlStatusAsync</c>）。位置リセットを受け付けられなければ false。</summary>
internal delegate Task<bool> ChangeControlStatus(AgvSerialNumber id, ControlStatus target, PositionReset position, CancellationToken cancellationToken);

/// <summary>案のはじめに、AGV をマップに置く。</summary>
internal static class AgvPlacing
{
    /// <summary>
    /// 切り離しの AGV を、決めた場所に置いてオートに戻す（位置リセットのコマンドが AGV に届き、終えると充電残量も知らせる）。
    /// </summary>
    /// <exception cref="ScenarioMismatchException">断られたとき（AGV が置かれないまま、数字を出さないため。その案を失敗にする）。</exception>
    public static async Task PlaceAsync(ChangeControlStatus change, AgvPlacement placement, CancellationToken cancellationToken)
    {
        var position = PositionReset.To(new PanelId(placement.Panel), new Heading(placement.Heading));
        if (!await change(new AgvSerialNumber(placement.SerialNumber), ControlStatus.Auto, position, cancellationToken).ConfigureAwait(false))
        {
            throw new ScenarioMismatchException($"AGV {placement.SerialNumber} をパネル {placement.Panel}（{placement.Heading}度）に置けませんでした（オートへの切り替えを断られました）。");
        }
    }
}
