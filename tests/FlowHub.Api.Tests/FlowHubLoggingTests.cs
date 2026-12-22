using FlowHub.Api.Observability;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace FlowHub.Api.Tests;

/// <summary>ログの組み立て（P3）のテスト。</summary>
public sealed class FlowHubLoggingTests : IDisposable
{
    private static readonly Action<ILogger, Exception?> Started =
        LoggerMessage.Define(LogLevel.Information, default, "動き始めた");

    private readonly string _root = Path.Combine(Path.GetTempPath(), "flowhub-root-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private static IConfiguration Section(Dictionary<string, string?> values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values).Build();

    [Fact]
    public void 設定がなければアプリのフォルダーのlogsに90日と100MBで残す()
    {
        var settings = FileLogSettings.Read(Section([]), _root);

        Assert.Equal(Path.Combine(_root, "logs"), settings.Directory);
        Assert.Equal(90, settings.RetentionDays);
        Assert.Equal(100L * 1024 * 1024, settings.MaxFileSizeBytes);
    }

    [Fact]
    public void 設定のフォルダーと日数と大きさを使う()
    {
        var settings = FileLogSettings.Read(
            Section(new() { ["Directory"] = "/var/log/flowhub", ["RetentionDays"] = "30", ["MaxFileSizeMegabytes"] = "5" }),
            _root);

        Assert.Equal("/var/log/flowhub", settings.Directory);
        Assert.Equal(30, settings.RetentionDays);
        Assert.Equal(5L * 1024 * 1024, settings.MaxFileSizeBytes);
    }

    [Fact]
    public void 組み立てた入れ物を止めるとファイルに書き終える()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 21, 9, 0, 0, TimeSpan.Zero));
        time.SetLocalTimeZone(TimeZoneInfo.Utc);
        var services = new ServiceCollection();
        services.AddLogging(logging => FlowHubLogging.Configure(logging, new FileLogSettings(_root, 90, 1024 * 1024), time));

        using (var provider = services.BuildServiceProvider())
        {
            Started(provider.GetRequiredService<ILoggerFactory>().CreateLogger("FlowHub.Test"), null);
        }

        Assert.Contains("動き始めた", File.ReadAllText(Path.Combine(_root, "flowhub-20261221.log")), StringComparison.Ordinal);
    }
}
