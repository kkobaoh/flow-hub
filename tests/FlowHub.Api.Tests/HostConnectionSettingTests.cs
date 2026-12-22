using FlowHub.Api.Composition;
using FlowHub.HostLink.Contracts;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FlowHub.Api.Tests;

/// <summary>
/// 上位システムとの通信の設定を確かめる（docs/domain/host-link.md「上位との通信の方式」）。
/// スタンダードを選んだのに、上位の URL がないか読めないとき、キーがないときは、起動を止める。
/// </summary>
public sealed class HostConnectionSettingTests
{
    private static readonly HostLinkModes BothIntegrated = new(HostLinkMode.Integrated, HostLinkMode.Integrated);
    private static readonly HostLinkModes WorkStandard = new(HostLinkMode.Standard, HostLinkMode.Integrated);

    private static readonly ILogger Logger = NullLogger.Instance;

    [Fact]
    public void スタンダードでURLとキーがあれば上位のURLへ報告を送る()
    {
        var connection = HostConnectionCheck.Require(WorkStandard, HostConnectionSetting.Read(" http://mes.example:8080/flowhub/reports ", "secret"), false, Logger);

        Assert.Equal(new HostReportRoute.Http(new Uri("http://mes.example:8080/flowhub/reports")), connection.Reports);
        Assert.True(connection.Key.Matches("secret"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void スタンダードでURLがなければ起動を止める(string? url)
    {
        var exception = Assert.Throws<InvalidOperationException>(() => HostConnectionCheck.Require(WorkStandard, HostConnectionSetting.Read(url, "secret"), false, Logger));

        Assert.StartsWith(HostConnectionCheck.Stopped, exception.Message, StringComparison.Ordinal);
        Assert.Contains("HostLink:HostUrl がありません", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("mes.example/flowhub")]
    [InlineData("/flowhub")]
    [InlineData("ftp://mes.example/flowhub")]
    [InlineData("http://")]
    public void スタンダードでURLが読めなければ起動を止める(string url)
    {
        var exception = Assert.Throws<InvalidOperationException>(() => HostConnectionCheck.Require(WorkStandard, HostConnectionSetting.Read(url, "secret"), false, Logger));

        Assert.Contains($"HostLink:HostUrl の「{url}」は読めません", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void スタンダードでキーがなければ起動を止める(string? key)
    {
        var exception = Assert.Throws<InvalidOperationException>(() => HostConnectionCheck.Require(WorkStandard, HostConnectionSetting.Read("http://mes.example/flowhub", key), false, Logger));

        Assert.Contains("HostLink:ApiKey がありません", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void 前のキーを書けば入れ替えのあいだはどちらも受け付け前のキーだけでは起動を止める()
    {
        const string Url = "http://mes.example/flowhub";
        var rotating = HostConnectionCheck.Require(WorkStandard, HostConnectionSetting.Read(Url, "new", "old"), false, Logger);
        Assert.True(rotating.Key.Matches("new") && rotating.Key.Matches("old"));

        var blank = HostConnectionCheck.Require(WorkStandard, HostConnectionSetting.Read(Url, "new", " "), false, Logger);
        Assert.False(blank.Key.Matches(" "));

        Assert.Throws<InvalidOperationException>(() => HostConnectionCheck.Require(WorkStandard, HostConnectionSetting.Read(Url, null, "old"), false, Logger));
    }

    [Fact]
    public void URLもキーも誤っていればどちらのわけも知らせキーの中身は出さない()
    {
        var exception = Assert.Throws<InvalidOperationException>(() => HostConnectionCheck.Require(WorkStandard, HostConnectionSetting.Read("mes", null), false, Logger));

        Assert.Contains("HostLink:HostUrl", exception.Message, StringComparison.Ordinal);
        Assert.Contains("HostLink:ApiKey", exception.Message, StringComparison.Ordinal);

        var withKey = Assert.Throws<InvalidOperationException>(() => HostConnectionCheck.Require(WorkStandard, HostConnectionSetting.Read("mes", "very-secret"), false, Logger));
        Assert.DoesNotContain("very-secret", withKey.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("very-secret", HostConnectionSetting.Read("mes", "very-secret").ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void 仮の上位を使うならURLもキーもなくてよい()
    {
        var connection = HostConnectionCheck.Require(WorkStandard, HostConnectionSetting.Read(null, null), true, Logger);

        Assert.IsType<HostReportRoute.Simulated>(connection.Reports);
        Assert.False(connection.Key.IsConfigured); // キーがなければ、HTTP の窓口はすべて断る
    }

    [Fact]
    public void 仮の上位を使うときもキーがあれば窓口はそのキーで守る()
    {
        var connection = HostConnectionCheck.Require(WorkStandard, HostConnectionSetting.Read("http://mes.example/", "secret"), true, Logger);

        Assert.IsType<HostReportRoute.Simulated>(connection.Reports); // URL は使わない
        Assert.True(connection.Key.Matches("secret"));
    }

    [Fact]
    public void インテグレーテッドならURLもキーも確かめず報告を送らない()
    {
        var none = HostConnectionCheck.Require(BothIntegrated, HostConnectionSetting.None, false, Logger);
        var written = HostConnectionCheck.Require(BothIntegrated, HostConnectionSetting.Read("読めない", "secret"), false, Logger);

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

    [Fact]
    public void 先回りをやめるまでの時間は書いていなければ5分で誤っていれば既定で動く()
    {
        Assert.Equal(TimeSpan.FromMinutes(5), TimeoutSetting.HostPrepositionGiveUp(null).Timeout);
        Assert.Equal(TimeSpan.FromSeconds(90), TimeoutSetting.HostPrepositionGiveUp("00:01:30").Timeout);
        Assert.IsType<TimeoutSetting.Rejected>(TimeoutSetting.HostPrepositionGiveUp("00:00:00"));
        Assert.IsType<TimeoutSetting.Rejected>(TimeoutSetting.HostPrepositionGiveUp("-00:05:00"));
        Assert.IsType<TimeoutSetting.Rejected>(TimeoutSetting.HostPrepositionGiveUp("五分"));
        Assert.Equal(TimeSpan.FromMinutes(5), TimeoutSetting.HostPrepositionGiveUp("0").Timeout);
        Assert.Equal("HostLink:PrepositionGiveUpAfter", TimeoutSetting.HostPrepositionGiveUpKey);
    }

    [Fact]
    public void 待たせる期限は書いていなければ30分で誤っていれば既定で動く()
    {
        Assert.Equal(TimeSpan.FromMinutes(30), TimeoutSetting.HostHoldLimit(null).Timeout);
        Assert.Equal(TimeSpan.FromMinutes(10), TimeoutSetting.HostHoldLimit("00:10:00").Timeout);
        Assert.IsType<TimeoutSetting.Rejected>(TimeoutSetting.HostHoldLimit("00:00:00"));
        Assert.IsType<TimeoutSetting.Rejected>(TimeoutSetting.HostHoldLimit("-00:30:00"));
        Assert.IsType<TimeoutSetting.Rejected>(TimeoutSetting.HostHoldLimit("三十分"));
        Assert.Equal(TimeSpan.FromMinutes(30), TimeoutSetting.HostHoldLimit("0").Timeout);
        Assert.Equal("HostLink:HoldLimit", TimeoutSetting.HostHoldLimitKey);
        Assert.Contains("1800 秒", TimeoutSetting.HostHoldLimit("0").EffectText(), StringComparison.Ordinal);
    }

    [Fact]
    public void 頼みを待たせる決めごとを設定から読む()
    {
        var configuration = new Microsoft.Extensions.Configuration.ConfigurationManager();
        var defaults = FlowHubSettings.Read(configuration, ".").HostHold;
        configuration["HostLink:HoldLimit"] = "00:05:00";
        var written = FlowHubSettings.Read(configuration, ".").HostHold;
        configuration["HostLink:HoldLimit"] = "なし";
        var rejected = FlowHubSettings.Read(configuration, ".");

        Assert.Equal(TimeSpan.FromMinutes(30), defaults.HoldLimit);
        Assert.Equal(TimeSpan.FromMinutes(5), written.HoldLimit);
        Assert.Equal(TimeSpan.FromMinutes(30), rejected.HostHold.HoldLimit);
        Assert.IsType<TimeoutSetting.Rejected>(rejected.HostHoldLimit);
    }

    [Fact]
    public void 先回りの決めごとを設定から読み待った時間の記録を残す日数は1以上でなければ設定の誤りにする()
    {
        var configuration = new Microsoft.Extensions.Configuration.ConfigurationManager();
        var defaults = FlowHubSettings.Read(configuration, ".").HostPreposition;
        configuration["HostLink:PrepositionGiveUpAfter"] = "00:02:00";
        configuration["HostLink:PickupWaitRetentionDays"] = "30";
        var written = FlowHubSettings.Read(configuration, ".").HostPreposition;
        configuration["HostLink:PickupWaitRetentionDays"] = "0";

        Assert.Equal((TimeSpan.FromMinutes(5), TimeSpan.FromSeconds(10), TimeSpan.FromDays(365)), (defaults.GiveUpAfter, defaults.RetryInterval, defaults.PickupWaitRetention));
        Assert.Equal((TimeSpan.FromMinutes(2), TimeSpan.FromSeconds(10), TimeSpan.FromDays(30)), (written.GiveUpAfter, written.RetryInterval, written.PickupWaitRetention));
        var exception = Assert.Throws<ArgumentOutOfRangeException>(() => FlowHubSettings.Read(configuration, ".").HostPreposition);
        Assert.Contains("HostLink:PickupWaitRetentionDays", exception.Message, StringComparison.Ordinal);
    }
}
