
using FlowHub.Equipment.Contracts;

namespace FlowHub.Consumables.Contracts;

/// <summary>
/// 配車に渡す「受け渡しの相手」の参照の書き方。配車にとっては中身のわからない文字列。
/// </summary>
internal static class Endpoints
{
    private const string DevicePrefix = "device:";
    private const string StationPrefix = "station:";

    public static string Device(DeviceSerialNumber id) => DevicePrefix + id.Value;

    public static string Station(StationSerialNumber id) => StationPrefix + id.Value;

    /// <summary>
    /// 参照を読み取る。装置なら Device、ステーションなら Station に値が入る。
    /// </summary>
    /// <exception cref="ArgumentException">どちらの書き方でもないとき。</exception>
    public static (DeviceSerialNumber? Device, StationSerialNumber? Station) Parse(string endpoint)
    {
        ArgumentNullException.ThrowIfNull(endpoint);

        if (endpoint.StartsWith(DevicePrefix, StringComparison.Ordinal))
        {
            return (new DeviceSerialNumber(endpoint[DevicePrefix.Length..]), null);
        }

        if (endpoint.StartsWith(StationPrefix, StringComparison.Ordinal))
        {
            return (null, new StationSerialNumber(endpoint[StationPrefix.Length..]));
        }

        throw new ArgumentException($"受け渡しの相手の参照として読めません：{endpoint}", nameof(endpoint));
    }
}
