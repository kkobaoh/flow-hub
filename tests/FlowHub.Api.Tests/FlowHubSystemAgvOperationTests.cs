using System.Text.Json;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using FlowHub.Gateway.Agv;
using FlowHub.Api.Composition;
using FlowHub.Api.Composition.Screens;
using FlowHub.Api.Database;
using FlowHub.Simulator;
using FlowHub.Consumables;
using FlowHub.Consumables.Contracts;
using FlowHub.Consumables.Infrastructure;
using FlowHub.Dispatching.Contracts;
using FlowHub.Dispatching.Infrastructure;
using FlowHub.Identity.Contracts;
using FlowHub.Identity.Infrastructure;
using FlowHub.Map;
using FlowHub.Map.Contracts;
using FlowHub.Map.Infrastructure;
using FlowHub.Routing;
using FlowHub.Routing.Contracts;
using FlowHub.Traffic;
using FlowHub.Traffic.Contracts;
using FlowHub.Traffic.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using FlowHub.Equipment.Contracts;
using FlowHub.Equipment.Infrastructure;
using FlowHub.Works.Contracts;

namespace FlowHub.Api.Tests;

/// <summary>
/// 組み立てのテスト。画面からの AGV の操作。DB は一時フォルダーの SQLite。
/// </summary>
public sealed class FlowHubSystemAgvOperationTests : FlowHubSystemTestBase
{
    // ---- 画面からの AGV の操作 ----

    [Fact]
    public async Task 切り離しから位置を指定してオートに戻しAGVへ位置リセットを送る()
    {
        await SeedAsync(trafficAgvs: [Agv1], dispatchingAgvs: [Agv1]);
        var system = await StartAsync();
        var client = await ServeSignedInScreenAsync(system);
        using var anonymous = new HttpClient { BaseAddress = client.BaseAddress };
        Assert.Equal(HttpStatusCode.Unauthorized, (await OperateAsync(anonymous, "/agvs/AG0001/control", """{"status":"auto"}""")).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await OperateAsync(client, "/agvs/AG0001/control", """{"status":"auto","panel":"A","heading":90}""")).Status);
        client.DefaultRequestHeaders.Add("X-FlowHub-CSRF", await FormToken("/identity/user/session"));

        var (status, result) = await OperateAsync(client, "/agvs/AG0001/control", """{ "status": "auto", "panel": "A", "heading": 90 }""");
        var commands = await CommandsAsync(client, -1);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("accepted", result);
        Assert.Equal("positionReset", (string?)commands.Single()!["type"]);
    }

    [Fact]
    public async Task 受け付けられない操作は理由の種類を返し形の正しくない頼みと知らないAGVは断る()
    {
        await SeedAsync(trafficAgvs: [Agv1], dispatchingAgvs: [Agv1]);
        var system = await StartAsync();
        var client = await ServeSignedInScreenAsync(system);
        const string stop = "/agvs/AG0001/emergency-stop";
        using var anonymous = new HttpClient { BaseAddress = client.BaseAddress };
        Assert.Equal(HttpStatusCode.Unauthorized, (await OperateAsync(anonymous, stop, "{}")).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await OperateAsync(client, stop, "{}")).Status);
        client.DefaultRequestHeaders.Add("X-FlowHub-CSRF", await FormToken("/identity/user/session"));

        var notManual = await OperateAsync(client, "/agvs/AG0001/manual/move", """{ "destination": "S" }"""); // 切り離し中
        var noPosition = await OperateAsync(client, "/agvs/AG0001/control", """{ "status": "auto" }""");
        var offMap = await OperateAsync(client, "/agvs/AG0001/control", """{ "status": "auto", "panel": "NOWHERE", "heading": 0 }""");
        var unknownStatus = await OperateAsync(client, "/agvs/AG0001/control", """{ "status": "sleep" }""");
        var unknownAgv = await OperateAsync(client, "/agvs/AG0009/emergency-stop", "{}");

        Assert.Equal((HttpStatusCode.OK, "notAllowed"), notManual); // 業務の断りは 200 と result（上位の窓口と同じ形。2026-12-21）
        Assert.Equal(HttpStatusCode.BadRequest, noPosition.Status);
        Assert.Equal(HttpStatusCode.BadRequest, offMap.Status);
        Assert.Equal(HttpStatusCode.BadRequest, unknownStatus.Status);
        Assert.Equal((HttpStatusCode.OK, "notFound"), unknownAgv);
        Assert.Equal((HttpStatusCode.OK, "notAllowed"), await OperateAsync(client, stop, "{}"));
        await system.Dispatching.ChangeControlStatusAsync(Agv1, ControlStatus.AssignmentPaused, PositionReset.To(new PanelId("A"), new Heading(0)), Token);
        var reset = (await CommandsAsync(client, -1)).Single()!;
        using var resetCompleted = await client.PostAsync(new Uri("/agv/AG0001/notifications", UriKind.Relative),
            new StringContent($$"""{ "type": "positionResetCompleted", "number": {{reset["number"]}} }""", Encoding.UTF8, "application/json"), Token);
        resetCompleted.EnsureSuccessStatusCode();
        Assert.Equal((HttpStatusCode.OK, "accepted"), await OperateAsync(client, stop, "{}"));
        Assert.Equal((HttpStatusCode.OK, "accepted"), await OperateAsync(client, "/agvs/AG0001/alarm-clear", "{}"));
        Assert.Equal((HttpStatusCode.OK, "accepted"), await OperateAsync(client, "/agvs/AG0001/position-reset", """{"panel":"A","heading":90}"""));
    }

    [Fact]
    public async Task マニュアルのAGVへ行き先と着いたときの向きを送る()
    {
        await SeedAsync(trafficAgvs: [Agv1], dispatchingAgvs: [Agv1]);
        var system = await StartAsync();
        var client = await ServeSignedInScreenAsync(system);
        client.DefaultRequestHeaders.Add("X-FlowHub-CSRF", await FormToken("/identity/user/session"));
        await system.Dispatching.ChangeControlStatusAsync(Agv1, ControlStatus.Manual, PositionReset.To(new PanelId("A"), new Heading(0)), Token);
        var reset = (await CommandsAsync(client, -1)).Single()!;
        using var completed = await client.PostAsync(
            new Uri("/agv/AG0001/notifications", UriKind.Relative),
            new StringContent($$"""{ "type": "positionResetCompleted", "number": {{reset["number"]}} }""", Encoding.UTF8, "application/json"),
            Token);

        var already = await OperateAsync(client, "/agvs/AG0001/manual/move", """{ "destination": "A", "arrival": 0 }""");
        var turn = await OperateAsync(client, "/agvs/AG0001/manual/move", """{ "destination": "A", "arrival": 90 }""");

        Assert.Equal((HttpStatusCode.OK, "alreadyThere"), already);
        Assert.Equal((HttpStatusCode.OK, "accepted"), turn);
    }
}
