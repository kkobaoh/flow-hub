using System.Diagnostics;
using System.Text.Json;
using FlowHub.Api.Observability;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace FlowHub.Api.Tests;

/// <summary>ログをファイルに書く口（P3）のテスト。</summary>
public sealed class JsonFileLoggerProviderTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "flowhub-logs-" + Guid.NewGuid().ToString("N"));
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 21, 9, 0, 0, TimeSpan.Zero));

    private static readonly Action<ILogger, int, Exception?> Numbered =
        LoggerMessage.Define<int>(LogLevel.Information, new EventId(1, "Numbered"), "{Number} 件目");

    private static readonly Action<ILogger, Exception?> Warned =
        LoggerMessage.Define(LogLevel.Warning, default, "m");

    private static readonly Action<ILogger, Exception?> Assigned =
        LoggerMessage.Define(LogLevel.Information, default, "割り当てた");

    private static readonly Action<ILogger, Exception?> Failed =
        LoggerMessage.Define(LogLevel.Error, default, "e");

    public JsonFileLoggerProviderTests() => _time.SetLocalTimeZone(TimeZoneInfo.Utc);

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    private JsonFileLoggerProvider CreateProvider() =>
        new(new FileLogSettings(_directory, 90, 1024 * 1024), _time);

    private JsonElement[] ReadLines() =>
        [.. File.ReadAllLines(Path.Combine(_directory, "flowhub-20261221.log")).Select(line => JsonDocument.Parse(line).RootElement)];

    [Fact]
    public void 止めるときに書きためたログをすべてファイルに書く()
    {
        using (var provider = CreateProvider())
        {
            var logger = provider.CreateLogger("FlowHub.Test");
            for (var i = 0; i < 100; i++)
            {
                Numbered(logger, i, null);
            }
        }

        var lines = ReadLines();
        Assert.Equal(100, lines.Length);
        Assert.Equal("99 件目", lines[^1].GetProperty("message").GetString());
        Assert.Equal(99, lines[^1].GetProperty("properties").GetProperty("Number").GetInt32());
        Assert.Equal("FlowHub.Test", lines[0].GetProperty("category").GetString());
    }

    [Fact]
    public void 時刻は書いたときではなくログを出したときのもの()
    {
        using (var provider = CreateProvider())
        {
            Warned(provider.CreateLogger("c"), null);
            _time.Advance(TimeSpan.FromMinutes(5));
        }

        Assert.Equal(new DateTimeOffset(2026, 12, 21, 9, 0, 0, TimeSpan.Zero), ReadLines()[0].GetProperty("timestamp").GetDateTimeOffset());
    }

    [Fact]
    public void スコープの値とトレースの相関IDを書く()
    {
        using (var provider = CreateProvider())
        using (var factory = LoggerFactory.Create(builder =>
        {
            builder.Configure(options => options.ActivityTrackingOptions = FlowHubLogging.ActivityTracking);
            builder.AddProvider(provider);
        }))
        using (FlowHubLogging.ListenToTraces())
        using (var source = new ActivitySource(BuildingBlocks.InProcessEvents.ActivitySourceName))
        {
            var logger = factory.CreateLogger("FlowHub.Test");
            using var activity = source.StartActivity("TransportAssigned -> handler");
            Assert.NotNull(activity);
            activity.SetTag("flowhub.correlation_id", "transport:T-1");
            using (logger.BeginScope(new Dictionary<string, object?> { ["AgvId"] = "AGV-1" }))
            {
                Assigned(logger, null);
            }
        }

        var line = Assert.Single(ReadLines());
        Assert.Equal("transport:T-1", line.GetProperty("correlationId").GetString());
        Assert.Equal(32, line.GetProperty("traceId").GetString()!.Length);
        Assert.Equal("AGV-1", line.GetProperty("properties").GetProperty("AgvId").GetString());
    }

    [Fact]
    public void なしの重さは書かない()
    {
        using (var provider = CreateProvider())
        {
            var logger = provider.CreateLogger("c");
            Assert.False(logger.IsEnabled(LogLevel.None));
            logger.Log(LogLevel.None, default, "m", null, (state, _) => state);
            Failed(logger, null);
        }

        Assert.Equal("Error", Assert.Single(ReadLines()).GetProperty("level").GetString());
    }
}
