using FlowHub.Map.Contracts;
using FlowHub.Traffic.Contracts;
using FlowHub.Traffic.Domain;

namespace FlowHub.Traffic.Application;

/// <summary>
/// 充電の見張り（docs/domain/dispatching.md「充電」）。充電ピンのあるパネルに止まっている時間を測り、充電しているかを決め、
/// 「充電できていない」になったら知らせる。
/// </summary>
/// <remarks>
/// 交通整理の窓口（<see cref="TrafficService"/>）の協力者で、窓口のロックの中でだけ呼ぶ。充電しているかの判断は、Domain の
/// <see cref="ChargingJudge"/> が受け持つ。知らせは、AGV ごとの公開するイベントの覚え（<see cref="AgvEntry.PendingEvents"/>）に足し、
/// 窓口の後始末で公開する。
/// </remarks>
internal sealed class ChargingWatch(
    IReadOnlyDictionary<AgvSerialNumber, AgvEntry> agvs,
    TrafficMap map,
    TimeProvider timeProvider,
    TrafficPlanningOptions options,
    TrafficTimers timers)
{
    /// <summary>
    /// 充電ピンのあるパネルに止まっている時間を測り、「充電できていない」になったら知らせる（なったときに1回。解けたら、また知らせられる）。
    /// 止まり始めたら、決まった時間のあとにもう一度確かめるタイマーをかける（後始末のたびに、ロックの中で呼ぶ）。
    /// </summary>
    public void Watch()
    {
        var now = timeProvider.GetUtcNow();
        foreach (var (id, entry) in agvs)
        {
            if (ChargingPinUnder(entry) is not null)
            {
                if (entry.ParkedOnChargingPinSince is null)
                {
                    entry.ParkedOnChargingPinSince = now;
                    entry.ChargeTimer?.Dispose();
                    entry.ChargeTimer = timers.Start($"充電ピンに止まって決まった時間がたったときの確かめ（{id}）", options.ChargeStartGrace, OnChargeTimer);
                }
            }
            else
            {
                entry.ParkedOnChargingPinSince = null;
                entry.ChargeTimer?.Dispose();
                entry.ChargeTimer = null;
            }

            var failed = ChargingOf(entry) == AgvChargingStatus.Failed;
            if (failed && !entry.ChargeFailedNotified && ChargingPinUnder(entry) is { } panel)
            {
                entry.PendingEvents.Add(metadata => new AgvChargingFailed(metadata, id, panel));
            }

            entry.ChargeFailedNotified = failed;
        }
    }

    /// <summary>充電しているか（AGV の知らせと、充電ピンのあるパネルに止まっている時間から決める）。</summary>
    public AgvChargingStatus ChargingOf(AgvEntry entry)
    {
        var parkedFor = ChargingPinUnder(entry) is null ? (TimeSpan?)null
            : timeProvider.GetUtcNow() - (entry.ParkedOnChargingPinSince ?? timeProvider.GetUtcNow());
        return ChargingJudge.Judge(entry.ChargingReport, entry.BatteryPercent, parkedFor, options.ChargeStartGrace);
    }

    /// <summary>走らずに止まっている（キャリアの上げ下げ中も含む）、充電ピンのあるパネル。止まっていないか、充電ピンがなければ null。</summary>
    private PanelId? ChargingPinUnder(AgvEntry entry) =>
        entry.Travel.Status == AgvTravelStatus.Idle
        && entry.Travel.Position is { } position
        && map.HasChargingPin(position.NodeId)
            ? new PanelId(position.NodeId)
            : null;

    /// <summary>充電ピンのあるパネルに止まって決まった時間がたった（タイマーから、ロックの中で）。確かめ直すのは後始末の中なので、後始末だけをする。</summary>
    private static TimerFollowUp OnChargeTimer() => TimerFollowUp.Complete;
}
