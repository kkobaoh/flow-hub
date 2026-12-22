using System.Diagnostics;
using FlowHub.BuildingBlocks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.EventLog;

namespace FlowHub.Api.Observability;

/// <summary>
/// ログの組み立て（P3。2026-12-21）。
/// すべてのログを JSON の1行ずつファイルに書き、Windows ではエラー以上を Windows のイベントログにも書く。
/// ログには、そのときのトレース（イベントを届ける流れ、HTTP の要求）の ID と相関 ID を添える。
/// </summary>
internal static class FlowHubLogging
{
    /// <summary>ログに添えるトレースの情報。トレースのタグ（相関 ID）も含める。</summary>
    public const ActivityTrackingOptions ActivityTracking =
        ActivityTrackingOptions.TraceId | ActivityTrackingOptions.SpanId | ActivityTrackingOptions.ParentId | ActivityTrackingOptions.Tags;

    /// <summary>トレースを作らせる発生元。イベントを届ける流れと、HTTP の要求。</summary>
    private static readonly string[] TracedSources = [InProcessEvents.ActivitySourceName, "Microsoft.AspNetCore"];

    public static void Configure(ILoggingBuilder logging, FileLogSettings settings, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(logging);
        logging.Configure(options => options.ActivityTrackingOptions = ActivityTracking);
        // 組み立ての入れ物が作り、止めるときに Dispose する（ためた行を書き終える）
        logging.Services.AddSingleton<ILoggerProvider>(_ => new JsonFileLoggerProvider(settings, timeProvider));
        if (OperatingSystem.IsWindows())
        {
            // 既定の組み立て（WebApplication.CreateBuilder）が足すイベントログの口を、エラー以上に絞る
            logging.AddFilter<EventLogLoggerProvider>(level => level >= LogLevel.Error);
        }
    }

    /// <summary>
    /// トレースを作らせる（聞き手がいないと、トレースは作られず、ログに ID が付かない）。止めるときに Dispose する。
    /// </summary>
    public static IDisposable ListenToTraces()
    {
        var listener = new ActivityListener
        {
            ShouldListenTo = source => TracedSources.Contains(source.Name, StringComparer.Ordinal),
            Sample = static (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
        };
        ActivitySource.AddActivityListener(listener);
        return listener;
    }
}
