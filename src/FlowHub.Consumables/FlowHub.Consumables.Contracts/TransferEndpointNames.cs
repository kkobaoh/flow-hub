using FlowHub.Equipment.Contracts;

namespace FlowHub.Consumables.Contracts;

/// <summary>
/// 配車に渡した「受け渡しの相手」の参照を、画面に出す名前にする。参照の書き方は、Equipment の <see cref="TransferPartnerReference"/> にある。
/// </summary>
public static class TransferEndpointNames
{
    /// <summary>
    /// 装置、ステーション、ローダーの参照なら、その番号（AA0001、ST0001、LD0001 など）。読めない参照は、そのまま返す。
    /// </summary>
    public static string DisplayName(string endpoint) => TransferPartnerReference.DisplayName(endpoint);
}
