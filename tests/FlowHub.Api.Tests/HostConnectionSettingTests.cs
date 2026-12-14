using FlowHub.Api.Composition;
using FlowHub.HostLink.Contracts;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FlowHub.Api.Tests;

/// <summary>
/// 上位システムとの通信の設定を確かめる（docs/domain.md「ワークの段階1で作ったもの」の「上位との通信の形について決まったこと」）。
/// 段階1を選んだのに、上位の URL がないか読めないとき、キーがないときは、起動を止める。
/// </summary>
public sealed class HostConnectionSettingTests
{
    private static readonly HostLinkModes NotLinked = new(HostLinkMode.NotLinked, HostLinkMode.NotLinked);
    private static readonly HostLinkModes WorkStage1 = new(HostLinkMode.Stage1, HostLinkMode.NotLinked);

    private static readonly ILogger Logger = NullLogger.Instance;

    [Fact]
    public void 段階1でURLとキーがあれば上位のURLへ報告を送る()
    {
        var connection = HostConnectionCheck.Require(WorkStage1, HostConnectionSetting.Read(" http://mes.example:8080/flowhub/reports ", "secret"), false, Logger);

        Assert.Equal(new HostReportRoute.Http(new Uri("http://mes.example:8080/flowhub/reports")), connection.Reports);
        Assert.True(connection.Key.Matches("secret"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void 段階1でURLがなければ起動を止める(string? url)
    {
        var exception = Assert.Throws<InvalidOperationException>(() => HostConnectionCheck.Require(WorkStage1, HostConnectionSetting.Read(url, "secret"), false, Logger));

        Assert.StartsWith(HostConnectionCheck.Stopped, exception.Message, StringComparison.Ordinal);
        Assert.Contains("HostLink:HostUrl がありません", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("mes.example/flowhub")]
    [InlineData("/flowhub")]
    [InlineData("ftp://mes.example/flowhub")]
    [InlineData("http://")]
    public void 段階1でURLが読めなければ起動を止める(string url)
    {
        var exception = Assert.Throws<InvalidOperationException>(() => HostConnectionCheck.Require(WorkStage1, HostConnectionSetting.Read(url, "secret"), false, Logger));

        Assert.Contains($"HostLink:HostUrl の「{url}」は読めません", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void 段階1でキーがなければ起動を止める(string? key)
    {
        var exception = Assert.Throws<InvalidOperationException>(() => HostConnectionCheck.Require(WorkStage1, HostConnectionSetting.Read("http://mes.example/flowhub", key), false, Logger));

        Assert.Contains("HostLink:ApiKey がありません", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void URLもキーも誤っていればどちらのわけも知らせキーの中身は出さない()
    {
        var exception = Assert.Throws<InvalidOperationException>(() => HostConnectionCheck.Require(WorkStage1, HostConnectionSetting.Read("mes", null), false, Logger));

        Assert.Contains("HostLink:HostUrl", exception.Message, StringComparison.Ordinal);
        Assert.Contains("HostLink:ApiKey", exception.Message, StringComparison.Ordinal);

        var withKey = Assert.Throws<InvalidOperationException>(() => HostConnectionCheck.Require(WorkStage1, HostConnectionSetting.Read("mes", "very-secret"), false, Logger));
        Assert.DoesNotContain("very-secret", withKey.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("very-secret", HostConnectionSetting.Read("mes", "very-secret").ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void 仮の上位を使うならURLもキーもなくてよい()
    {
        var connection = HostConnectionCheck.Require(WorkStage1, HostConnectionSetting.Read(null, null), true, Logger);

        Assert.IsType<HostReportRoute.Simulated>(connection.Reports);
        Assert.False(connection.Key.IsConfigured); // キーがなければ、HTTP の窓口はすべて断る
    }

    [Fact]
    public void 仮の上位を使うときもキーがあれば窓口はそのキーで守る()
    {
        var connection = HostConnectionCheck.Require(WorkStage1, HostConnectionSetting.Read("http://mes.example/", "secret"), true, Logger);

        Assert.IsType<HostReportRoute.Simulated>(connection.Reports); // URL は使わない
        Assert.True(connection.Key.Matches("secret"));
    }

    [Fact]
    public void 連携しないならURLもキーも確かめず報告を送らない()
    {
        var none = HostConnectionCheck.Require(NotLinked, HostConnectionSetting.None, false, Logger);
        var written = HostConnectionCheck.Require(NotLinked, HostConnectionSetting.Read("読めない", "secret"), false, Logger);

        Assert.IsType<HostReportRoute.NoReports>(none.Reports);
        Assert.False(none.Key.IsConfigured);
        Assert.IsType<HostReportRoute.NoReports>(written.Reports);
        Assert.True(written.Key.Matches("secret")); // キーがあれば、窓口は開く（頼みには「連携していない」と答える）
    }

    [Fact]
    public void 確かめの間隔は書いていなければ30秒で誤っていれば既定で動く()
    {
        Assert.Equal(TimeSpan.FromSeconds(30), TimeoutSetting.HostCheck(null).Timeout);
        Assert.Equal(TimeSpan.FromMinutes(1), TimeoutSetting.HostCheck("00:01:00").Timeout);
        Assert.IsType<TimeoutSetting.Rejected>(TimeoutSetting.HostCheck("00:00:00"));
        Assert.IsType<TimeoutSetting.Rejected>(TimeoutSetting.HostCheck("-00:00:30"));
        Assert.IsType<TimeoutSetting.Rejected>(TimeoutSetting.HostCheck("三十秒"));
        Assert.Equal(TimeSpan.FromSeconds(30), TimeoutSetting.HostCheck("0").Timeout);
        Assert.Equal("HostLink:CheckInterval", TimeoutSetting.HostCheckKey);
    }
}
