using FlowHub.Traffic.Application;
using FlowHub.Traffic.Contracts;
using FlowHub.Traffic.Domain;

namespace FlowHub.Traffic.Tests;

/// <summary>テストを短く書くための呼び方（本番は、どれも元の口を使う）。</summary>
internal static class TrafficTestExtensions
{
    /// <summary>経路を決めて、すぐに次の区間を渡せるか試す。</summary>
    public static void SetRouteAndDispatch(this AgvTravel travel, IReadOnlyList<TravelSection> sections)
    {
        travel.SetRoute(sections);
        travel.TryDispatchNext();
    }

    /// <summary>AGV がコマンドを取りに来た。渡すコマンドだけを返す。</summary>
    public static IReadOnlyList<AgvCommand> OnCommandRequest(this AgvTravel travel, long lastReceived) => travel.HandleCommandRequest(lastReceived).Commands;

    /// <summary>連番のない、アラームクリアの完了の通知。</summary>
    public static Task<NotificationOutcome> HandleAlarmClearedAsync(this TrafficService traffic, AgvSerialNumber id, long number, CancellationToken cancellationToken) =>
        traffic.HandleAlarmClearedAsync(id, number, AgvReportSequence.NotNumbered, cancellationToken);

    /// <summary>連番のない、位置リセットの完了の通知。</summary>
    public static Task<NotificationOutcome> HandlePositionResetCompletedAsync(this TrafficService traffic, AgvSerialNumber id, long number, CancellationToken cancellationToken) =>
        traffic.HandlePositionResetCompletedAsync(id, number, AgvReportSequence.NotNumbered, cancellationToken);

    /// <summary>連番のない、エラーの通知。</summary>
    public static Task<NotificationOutcome> HandleAgvErrorAsync(this TrafficService traffic, AgvSerialNumber id, AgvReportedError kind, CancellationToken cancellationToken) =>
        traffic.HandleAgvErrorAsync(id, kind, AgvReportSequence.NotNumbered, cancellationToken);

    /// <summary>連番のない、充電残量の通知。</summary>
    public static Task HandleBatteryChangedAsync(this TrafficService traffic, AgvSerialNumber id, int percent, AgvChargingReport charging, CancellationToken cancellationToken) =>
        traffic.HandleBatteryChangedAsync(id, percent, charging, AgvReportSequence.NotNumbered, cancellationToken);
}
