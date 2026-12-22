using FlowHub.Api.Composition;
using FlowHub.HostLink.Contracts;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FlowHub.Api.Tests;

/// <summary>
/// インテグレーテッドで、上位とつなぐかの設定（<c>HostLink:WorkHost</c>。docs/domain/host-link.md「インテグレーテッドで上位と通信する（1台の装置として）」）。
/// 書いていなければ、つながない（スタンドアロン）。読めない値は、起動を止める。つなぐのに、上位の URL かキーがなければ、スタンダードと同じく、起動を止める。
/// </summary>
public sealed class WorkHostSettingTests
{
    private static readonly HostLinkModes BothIntegrated = new(HostLinkMode.Integrated, HostLinkMode.Integrated);
    private static readonly ILogger Logger = NullLogger.Instance;

    [Fact]
    public void 書いていなければ上位とつながない()
    {
        Assert.Equal(new WorkHostSetting.Accepted(WorkHostChoice.None), WorkHostSetting.Read(null));
        Assert.Equal(WorkHostChoice.None, WorkHostCheck.Require(BothIntegrated, WorkHostSetting.Read(null), Logger));
    }

    [Theory]
    [InlineData("None", false)]
    [InlineData("none", false)]
    [InlineData("Linked", true)]
    [InlineData("LINKED", true)]
    public void 書いた値を大文字と小文字を区別せずに読む(string written, bool linked)
    {
        Assert.Equal(linked ? WorkHostChoice.Linked : WorkHostChoice.None, WorkHostCheck.Require(BothIntegrated, WorkHostSetting.Read(written), Logger));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" Linked")]
    [InlineData("true")]
    [InlineData("1")]
    [InlineData("つなぐ")]
    public void インテグレーテッドで読めない値は起動を止める(string written)
    {
        var exception = Assert.Throws<InvalidOperationException>(() => WorkHostCheck.Require(BothIntegrated, WorkHostSetting.Read(written), Logger));

        Assert.StartsWith(WorkHostCheck.Stopped, exception.Message, StringComparison.Ordinal);
        Assert.Contains($"HostLink:WorkHost の「{written}」は読めません", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(HostLinkMode.Standard)]
    [InlineData(HostLinkMode.Connected)]
    public void スタンダードとコネクテッドではこの設定を読まない(HostLinkMode workMode)
    {
        var modes = new HostLinkModes(workMode, HostLinkMode.Integrated);

        Assert.Equal(WorkHostChoice.None, WorkHostCheck.Require(modes, WorkHostSetting.Read("Linked"), Logger));
        Assert.Equal(WorkHostChoice.None, WorkHostCheck.Require(modes, WorkHostSetting.Read("読めない"), Logger)); // 書いてあっても読まないので、起動を止めない
    }

    [Fact]
    public void 設定のキーを読む()
    {
        var configuration = new ConfigurationManager();
        configuration["HostLink:WorkHost"] = "Linked";

        Assert.Equal(new WorkHostSetting.Accepted(WorkHostChoice.Linked), FlowHubSettings.Read(configuration, ".").WorkHost);
        Assert.Equal(new WorkHostSetting.Accepted(WorkHostChoice.None), FlowHubSettings.Read(new ConfigurationManager(), ".").WorkHost);
    }

    [Fact]
    public void 上位とつなぐインテグレーテッドでURLとキーがあれば上位のURLへ報告を送る()
    {
        var connection = HostConnectionCheck.Require(BothIntegrated, WorkHostChoice.Linked, HostConnectionSetting.Read("http://mes.example/cell", "secret"), false, Logger);

        Assert.Equal(new HostReportRoute.Http(new Uri("http://mes.example/cell")), connection.Reports);
        Assert.True(connection.Key.Matches("secret"));
    }

    [Fact]
    public void 上位とつなぐインテグレーテッドでURLかキーがなければスタンダードと同じく起動を止める()
    {
        var noUrl = Assert.Throws<InvalidOperationException>(() => HostConnectionCheck.Require(BothIntegrated, WorkHostChoice.Linked, HostConnectionSetting.Read(null, "secret"), false, Logger));
        var noKey = Assert.Throws<InvalidOperationException>(() => HostConnectionCheck.Require(BothIntegrated, WorkHostChoice.Linked, HostConnectionSetting.Read("http://mes.example/cell", null), false, Logger));

        Assert.StartsWith(HostConnectionCheck.Stopped, noUrl.Message, StringComparison.Ordinal);
        Assert.Contains("HostLink:HostUrl がありません", noUrl.Message, StringComparison.Ordinal);
        Assert.Contains("HostLink:ApiKey がありません", noKey.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void 上位とつなぐインテグレーテッドでも仮の上位を使うならURLもキーもなくてよい()
    {
        var connection = HostConnectionCheck.Require(BothIntegrated, WorkHostChoice.Linked, HostConnectionSetting.None, true, Logger);

        Assert.IsType<HostReportRoute.Simulated>(connection.Reports);
    }

    [Fact]
    public void 上位とつながないインテグレーテッドではURLもキーも確かめず報告を送らない()
    {
        var connection = HostConnectionCheck.Require(BothIntegrated, WorkHostChoice.None, HostConnectionSetting.Read("読めない", null), false, Logger);

        Assert.IsType<HostReportRoute.NoReports>(connection.Reports);
    }
}
