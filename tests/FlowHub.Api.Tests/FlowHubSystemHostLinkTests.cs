using FlowHub.Api.Composition;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace FlowHub.Api.Tests;

/// <summary>
/// 組み立てのテスト：上位システムとの連携のモード（docs/domain.md「上位システムとの連携のモード（MCS とスタンドアロン）」）。
/// 読めない値と、まだ作っていない段階は、既定で動かさずに、起動を止めて知らせる。
/// </summary>
public sealed class FlowHubSystemHostLinkTests : FlowHubSystemTestBase
{
    private FlowHubSettings Settings(string? work, string? consumable)
    {
        var configuration = new ConfigurationManager();
        configuration["Database:Provider"] = "Sqlite";
        configuration["Database:SqliteDirectory"] = _directory;
        configuration["Identity:SetupPassword"] = "test-only-setup-password";
        configuration["HostLink:WorkMode"] = work;
        configuration["HostLink:ConsumableMode"] = consumable;
        return FlowHubSettings.Read(configuration, _directory);
    }

    [Theory]
    [InlineData("HostLink:WorkMode", "Stage1", null)]
    [InlineData("HostLink:WorkMode", "Stage2", null)]
    [InlineData("HostLink:ConsumableMode", null, "Stage1")]
    [InlineData("HostLink:ConsumableMode", "NotLinked", "Stage2")]
    public async Task まだ作っていない段階を選ぶと起動を止めてわけを知らせる(string key, string? work, string? consumable)
    {
        var written = work is null or "NotLinked" ? consumable! : work;

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            FlowHubSystem.StartAsync(Settings(work, consumable), TimeProvider.System, _loggerFactory, Token));

        Assert.Contains(key, exception.Message, StringComparison.Ordinal);
        Assert.Contains($"「{written}」", exception.Message, StringComparison.Ordinal);
        Assert.Contains("まだ作っていない", exception.Message, StringComparison.Ordinal);
        Assert.Contains(_logs.Entries, entry => entry.Level == LogLevel.Error
            && entry.Message.Contains(key, StringComparison.Ordinal)
            && entry.Message.Contains($"「{written}」", StringComparison.Ordinal));
        Assert.False(Directory.Exists(_directory) && Directory.EnumerateFiles(_directory).Any()); // 何も始めない（DB も開かない）
    }

    [Theory]
    [InlineData("HostLink:WorkMode", "Stage", null)]
    [InlineData("HostLink:WorkMode", "", null)]
    [InlineData("HostLink:ConsumableMode", null, "MES")]
    [InlineData("HostLink:ConsumableMode", "NotLinked", "1")]
    public async Task 読めない値でも連携しないとして動かさずに起動を止めてわけを知らせる(string key, string? work, string? consumable)
    {
        var written = work is null or "NotLinked" ? consumable! : work;

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            FlowHubSystem.StartAsync(Settings(work, consumable), TimeProvider.System, _loggerFactory, Token));

        Assert.Contains(key, exception.Message, StringComparison.Ordinal);
        Assert.Contains($"「{written}」", exception.Message, StringComparison.Ordinal);
        Assert.Contains("読めません", exception.Message, StringComparison.Ordinal);
        Assert.Contains(_logs.Entries, entry => entry.Level == LogLevel.Error
            && entry.Message.Contains(key, StringComparison.Ordinal)
            && entry.Message.Contains($"「{written}」", StringComparison.Ordinal));
        Assert.False(Directory.Exists(_directory) && Directory.EnumerateFiles(_directory).Any());
    }

    [Fact]
    public async Task ワークと消耗品のどちらも誤っていればどちらのわけも知らせる()
    {
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            FlowHubSystem.StartAsync(Settings("Stage1", "auto"), TimeProvider.System, _loggerFactory, Token));

        Assert.Contains("HostLink:WorkMode", exception.Message, StringComparison.Ordinal);
        Assert.Contains("HostLink:ConsumableMode", exception.Message, StringComparison.Ordinal);
        Assert.Contains(_logs.Entries, entry => entry.Level == LogLevel.Error && entry.Message.Contains("HostLink:WorkMode", StringComparison.Ordinal));
        Assert.Contains(_logs.Entries, entry => entry.Level == LogLevel.Error && entry.Message.Contains("HostLink:ConsumableMode", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("NotLinked", "NotLinked")]
    [InlineData("notlinked", null)]
    public async Task 連携しないなら起動する(string? work, string? consumable)
    {
        _system = await FlowHubSystem.StartAsync(Settings(work, consumable), TimeProvider.System, _loggerFactory, Token);

        Assert.DoesNotContain(_logs.Entries, entry => entry.Message.Contains("HostLink:", StringComparison.Ordinal));
    }
}
