using FlowHub.Traffic.Contracts;

namespace FlowHub.Traffic.Domain;

/// <summary>
/// 充電しているかを決める（docs/domain/dispatching.md「充電しているかの見分け方」）。副作用のない計算。
/// </summary>
internal static class ChargingJudge
{
    /// <param name="report">AGV が最後の充電残量の通知で知らせた、充電しているか。</param>
    /// <param name="batteryPercent">最後に届いた充電残量（届いていなければ null）。</param>
    /// <param name="parkedOnChargingPinFor">充電ピンのあるパネルに、走らずに止まっている時間（止まっていなければ null）。</param>
    /// <param name="grace">止まってから、充電していなければ「充電できていない」にするまでの時間。</param>
    public static AgvChargingStatus Judge(AgvChargingReport report, int? batteryPercent, TimeSpan? parkedOnChargingPinFor, TimeSpan grace) => report switch
    {
        AgvChargingReport.NotReported => AgvChargingStatus.Unknown,
        AgvChargingReport.Charging => AgvChargingStatus.Charging,
        AgvChargingReport.NotCharging when parkedOnChargingPinFor is { } parked && parked >= grace && batteryPercent is < 100 => AgvChargingStatus.Failed,
        AgvChargingReport.NotCharging => AgvChargingStatus.NotCharging,
        _ => throw new ArgumentOutOfRangeException(nameof(report), report, "知らない充電の知らせです。"),
    };
}
