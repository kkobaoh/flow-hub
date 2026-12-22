using FlowHub.Api.Composition;
using FlowHub.Gateway.Agv;
using FlowHub.HostLink.Contracts;
using FlowHub.Simulator;
using FlowHub.ToolPlanning.Application;
using FlowHub.Traffic;
using FlowHub.Traffic.Contracts;
using FlowHub.WorkPlanning.Application;
using Microsoft.Extensions.Configuration;

namespace FlowHub.Api.Tests;

/// <summary>
/// 組み立てのテスト：搬送計画（ワーク、消耗品）は、その種類の上位システムとの連携のモードが「インテグレーテッド」のときだけ組み込む
/// （docs/domain/host-link.md「上位システムとの連携のモード（スタンダード、コネクテッド、インテグレーテッド）」）。
/// </summary>
public sealed class PlanningPartTests : FlowHubSystemTestBase
{
    [Theory]
    [InlineData(null, null)]
    [InlineData("Integrated", "Integrated")]
    public async Task インテグレーテッドなら今と同じにワークと消耗品の搬送計画を組み込んで起動する(string? work, string? consumable)
    {
        var configuration = new ConfigurationManager();
        configuration["Database:Provider"] = "Sqlite";
        configuration["Database:SqliteDirectory"] = _directory;
        configuration["Identity:SetupPassword"] = "test-only-setup-password";
        configuration["HostLink:WorkMode"] = work;
        configuration["HostLink:ConsumableMode"] = consumable;

        _system = await FlowHubSystem.StartAsync(FlowHubSettings.Read(configuration, _directory), TimeProvider.System, _loggerFactory, Token);

        Assert.IsType<WorkPlanningPart.BuiltIn>(_system.WorkPlanning);
        Assert.IsType<ToolPlanningPart.BuiltIn>(_system.ToolPlanning);
    }

    [Fact]
    public async Task 設定を手で組んでも既定はインテグレーテッドで搬送計画を組み込む()
    {
        var settings = new FlowHubSettings(Database, new TrafficPlanningOptions(), new AgvEndpointOptions(), new SimulatorOptions(), HasSetupPassword: true);

        _system = await FlowHubSystem.StartAsync(settings, TimeProvider.System, _loggerFactory, Token);

        Assert.IsType<WorkPlanningPart.BuiltIn>(_system.WorkPlanning);
        Assert.IsType<ToolPlanningPart.BuiltIn>(_system.ToolPlanning);
    }

    [Theory]
    [InlineData(HostLinkMode.Standard)]
    [InlineData(HostLinkMode.Connected)]
    public void 上位と連携する種類では搬送計画を作らず画面に出す中身は空(HostLinkMode mode)
    {
        using var tools = ToolPlanningPart.For(mode, NeverCreated<ToolPlanningService>);
        using var works = WorkPlanningPart.For(mode, NeverCreated<WorkPlanningService>);

        Assert.IsType<ToolPlanningPart.LeftToHost>(tools);
        Assert.Empty(tools.DescribeTransports());
        Assert.IsType<WorkPlanningPart.LeftToHost>(works);
        Assert.Empty(works.ActiveTrips());
    }

    [Fact]
    public void 決めていない値のモードでは組み立てない()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => ToolPlanningPart.For((HostLinkMode)3, NeverCreated<ToolPlanningService>));
        Assert.Throws<ArgumentOutOfRangeException>(() => WorkPlanningPart.For((HostLinkMode)3, NeverCreated<WorkPlanningService>));
    }

    private static T NeverCreated<T>() => throw new InvalidOperationException("上位と連携する種類では、搬送計画を作らない。");
}
