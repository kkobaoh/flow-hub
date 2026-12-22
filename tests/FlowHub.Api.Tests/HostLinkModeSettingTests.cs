using FlowHub.Api.Composition;
using FlowHub.HostLink.Contracts;
using Microsoft.Extensions.Configuration;

namespace FlowHub.Api.Tests;

/// <summary>
/// 上位システムとの連携のモードの設定を読む（docs/domain/host-link.md「上位システムとの連携のモード（スタンダード、コネクテッド、インテグレーテッド）」）。
/// 読めない値と、まだ作っていないモードは、既定で動かさない（起動を止めるのは <see cref="FlowHubSystemHostLinkTests"/>）。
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
    public void 書いていなければインテグレーテッド()
    {
        Assert.Equal(new HostLinkModeSetting.Accepted(HostLinkModeSetting.WorkKey, HostLinkMode.Integrated), HostLinkModeSetting.Work(null));
        Assert.Equal(new HostLinkModeSetting.Accepted(HostLinkModeSetting.ConsumableKey, HostLinkMode.Integrated), HostLinkModeSetting.Consumable(null));
    }

    [Theory]
    [InlineData("Integrated")]
    [InlineData("integrated")]
    public void インテグレーテッドと書いてあればインテグレーテッド(string written)
    {
        Assert.Equal(new HostLinkModeSetting.Accepted(HostLinkModeSetting.WorkKey, HostLinkMode.Integrated), HostLinkModeSetting.Work(written));
        Assert.Equal(new HostLinkModeSetting.Accepted(HostLinkModeSetting.ConsumableKey, HostLinkMode.Integrated), HostLinkModeSetting.Consumable(written));
    }

    [Theory]
    [InlineData("Connected", HostLinkMode.Connected)]
    [InlineData("connected", HostLinkMode.Connected)]
    public void まだ作っていないモードは選べない(string written, HostLinkMode mode)
    {
        // ワークの搬送は、コネクテッドまで作ってある（M2a、M2d-1）。消耗品の搬送は、スタンダードまで（M2c）。コネクテッドは、まだ作っていない
        Assert.Equal(new HostLinkModeSetting.NotBuilt(HostLinkModeSetting.ConsumableKey, written, mode), HostLinkModeSetting.Consumable(written));
    }

    [Theory]
    [InlineData("Standard")]
    [InlineData("standard")]
    public void 消耗品の搬送はスタンダードを選べる(string written)
    {
        Assert.Equal(new HostLinkModeSetting.Accepted(HostLinkModeSetting.ConsumableKey, HostLinkMode.Standard), HostLinkModeSetting.Consumable(written));
    }

    [Theory]
    [InlineData("Standard", HostLinkMode.Standard)]
    [InlineData("standard", HostLinkMode.Standard)]
    [InlineData("Connected", HostLinkMode.Connected)]
    [InlineData("connected", HostLinkMode.Connected)]
    public void ワークの搬送はスタンダードとコネクテッドを選べる(string written, HostLinkMode mode)
    {
        Assert.Equal(new HostLinkModeSetting.Accepted(HostLinkModeSetting.WorkKey, mode), HostLinkModeSetting.Work(written));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("Standard2")]
    [InlineData("Integrated ")]
    [InlineData("0")]
    [InlineData("1")]
    [InlineData("インテグレーテッド")]
    [InlineData("Integrated,Standard")]
    [InlineData("NotLinked")] // 古い値（2026-12-15 に名前を変えた）は、読み替えない
    [InlineData("notlinked")]
    [InlineData("Stage1")]
    [InlineData("Stage2")]
    [InlineData("stage2")]
    public void 読めない値はインテグレーテッドにしない(string written)
    {
        Assert.Equal(new HostLinkModeSetting.Unreadable(HostLinkModeSetting.WorkKey, written), HostLinkModeSetting.Work(written));
        Assert.Equal(new HostLinkModeSetting.Unreadable(HostLinkModeSetting.ConsumableKey, written), HostLinkModeSetting.Consumable(written));
    }

    [Fact]
    public void 設定のキーはワークと消耗品で別々()
    {
        var configuration = new ConfigurationManager();
        configuration["HostLink:WorkMode"] = "Standard";
        configuration["HostLink:ConsumableMode"] = "Integrated";

        var settings = FlowHubSettings.Read(configuration, Path.GetTempPath());

        Assert.Equal(new HostLinkModeSetting.Accepted("HostLink:WorkMode", HostLinkMode.Standard), settings.WorkHostLink);
        Assert.Equal(new HostLinkModeSetting.Accepted("HostLink:ConsumableMode", HostLinkMode.Integrated), settings.ConsumableHostLink);
    }

    [Fact]
    public void 設定に書いていなければどちらもインテグレーテッド()
    {
        var settings = FlowHubSettings.Read(new ConfigurationBuilder().Build(), Path.GetTempPath());

        Assert.Equal(new HostLinkModeSetting.Accepted("HostLink:WorkMode", HostLinkMode.Integrated), settings.WorkHostLink);
        Assert.Equal(new HostLinkModeSetting.Accepted("HostLink:ConsumableMode", HostLinkMode.Integrated), settings.ConsumableHostLink);
    }
}
