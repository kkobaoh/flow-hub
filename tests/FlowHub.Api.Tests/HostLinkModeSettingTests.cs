using FlowHub.Api.Composition;
using FlowHub.HostLink.Contracts;
using Microsoft.Extensions.Configuration;

namespace FlowHub.Api.Tests;

/// <summary>
/// 上位システムとの連携のモードの設定を読む（docs/domain.md「上位システムとの連携のモード（MCS とスタンドアロン）」）。
/// 読めない値と、まだ作っていない段階は、既定で動かさない（起動を止めるのは <see cref="FlowHubSystemHostLinkTests"/>）。
/// </summary>
public sealed class HostLinkModeSettingTests
{
    [Fact]
    public void 報告を送り直す間隔は書いていなければ10秒()
    {
        Assert.Equal(TimeSpan.FromSeconds(10), TimeoutSetting.HostReportRetry(null).Timeout);
        Assert.Equal(TimeSpan.FromSeconds(30), TimeoutSetting.HostReportRetry("00:00:30").Timeout);
    }

    [Fact]
    public void 書いていなければ連携しない()
    {
        Assert.Equal(new HostLinkModeSetting.Accepted(HostLinkModeSetting.WorkKey, HostLinkMode.NotLinked), HostLinkModeSetting.Work(null));
        Assert.Equal(new HostLinkModeSetting.Accepted(HostLinkModeSetting.ConsumableKey, HostLinkMode.NotLinked), HostLinkModeSetting.Consumable(null));
    }

    [Theory]
    [InlineData("NotLinked")]
    [InlineData("notlinked")]
    public void 連携しないと書いてあれば連携しない(string written)
    {
        Assert.Equal(new HostLinkModeSetting.Accepted(HostLinkModeSetting.WorkKey, HostLinkMode.NotLinked), HostLinkModeSetting.Work(written));
        Assert.Equal(new HostLinkModeSetting.Accepted(HostLinkModeSetting.ConsumableKey, HostLinkMode.NotLinked), HostLinkModeSetting.Consumable(written));
    }

    [Theory]
    [InlineData("Stage1", HostLinkMode.Stage1)]
    [InlineData("stage2", HostLinkMode.Stage2)]
    public void まだ作っていない段階は選べない(string written, HostLinkMode mode)
    {
        // ワークの搬送は、段階1まで作ってある（M2a）。消耗品の搬送は、まだどちらの段階も作っていない
        if (mode != HostLinkMode.Stage1)
        {
            Assert.Equal(new HostLinkModeSetting.NotBuilt(HostLinkModeSetting.WorkKey, written, mode), HostLinkModeSetting.Work(written));
        }

        Assert.Equal(new HostLinkModeSetting.NotBuilt(HostLinkModeSetting.ConsumableKey, written, mode), HostLinkModeSetting.Consumable(written));
    }

    [Theory]
    [InlineData("Stage1")]
    [InlineData("stage1")]
    public void ワークの搬送は段階1を選べる(string written)
    {
        Assert.Equal(new HostLinkModeSetting.Accepted(HostLinkModeSetting.WorkKey, HostLinkMode.Stage1), HostLinkModeSetting.Work(written));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("Stage3")]
    [InlineData("NotLinked ")]
    [InlineData("0")]
    [InlineData("1")]
    [InlineData("連携しない")]
    [InlineData("NotLinked,Stage1")]
    public void 読めない値は連携しないにしない(string written)
    {
        Assert.Equal(new HostLinkModeSetting.Unreadable(HostLinkModeSetting.WorkKey, written), HostLinkModeSetting.Work(written));
        Assert.Equal(new HostLinkModeSetting.Unreadable(HostLinkModeSetting.ConsumableKey, written), HostLinkModeSetting.Consumable(written));
    }

    [Fact]
    public void 設定のキーはワークと消耗品で別々()
    {
        var configuration = new ConfigurationManager();
        configuration["HostLink:WorkMode"] = "Stage1";
        configuration["HostLink:ConsumableMode"] = "NotLinked";

        var settings = FlowHubSettings.Read(configuration, Path.GetTempPath());

        Assert.Equal(new HostLinkModeSetting.Accepted("HostLink:WorkMode", HostLinkMode.Stage1), settings.WorkHostLink);
        Assert.Equal(new HostLinkModeSetting.Accepted("HostLink:ConsumableMode", HostLinkMode.NotLinked), settings.ConsumableHostLink);
    }

    [Fact]
    public void 設定に書いていなければどちらも連携しない()
    {
        var settings = FlowHubSettings.Read(new ConfigurationBuilder().Build(), Path.GetTempPath());

        Assert.Equal(new HostLinkModeSetting.Accepted("HostLink:WorkMode", HostLinkMode.NotLinked), settings.WorkHostLink);
        Assert.Equal(new HostLinkModeSetting.Accepted("HostLink:ConsumableMode", HostLinkMode.NotLinked), settings.ConsumableHostLink);
    }
}
