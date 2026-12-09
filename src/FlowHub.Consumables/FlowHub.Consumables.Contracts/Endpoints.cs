using FlowHub.Equipment.Contracts;

namespace FlowHub.Consumables.Contracts;

/// <summary>
/// 配車に渡す「受け渡しの相手」の参照（装置とステーション）。書き方は Equipment の <see cref="TransferPartnerReference"/> に置く。
/// </summary>
internal static class Endpoints
{
    public static string Device(DeviceSerialNumber id) => TransferPartnerReference.Of(id);

    public static string Station(StationSerialNumber id) => TransferPartnerReference.Of(id);

    /// <summary>
    /// 参照を読み取る。装置なら Device、ステーションなら Station に値が入る。
    /// </summary>
    /// <exception cref="ArgumentException">どちらの書き方でもないとき（ローダーなど、消耗品の管理が渡さない相手も）。</exception>
    public static (DeviceSerialNumber? Device, StationSerialNumber? Station) Parse(string endpoint)
    {
        ArgumentNullException.ThrowIfNull(endpoint);

        if (TransferPartnerReference.TryParseDevice(endpoint, out var device))
        {
            return (device, null);
        }

        if (TransferPartnerReference.TryParseStation(endpoint, out var station))
        {
            return (null, station);
        }

        throw new ArgumentException($"受け渡しの相手の参照として読めません：{endpoint}", nameof(endpoint));
    }
}
