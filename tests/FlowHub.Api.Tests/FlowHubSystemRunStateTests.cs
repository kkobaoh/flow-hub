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
using FlowHub.Notifications.Contracts;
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
/// 組み立てのテスト。運転状態（停止とスタート）と、搬送の取りやめとやり直し。DB は一時フォルダーの SQLite。
/// </summary>
public sealed class FlowHubSystemRunStateTests : FlowHubSystemTestBase
{
    // ---- 運転状態 ----

    [Fact]
    public async Task 起動したときは停止から始め搬送を割り当てない()
    {
        await SeedAsync(trafficAgvs: [Agv1], dispatchingAgvs: [Agv1]);
        var system = await StartAsync();

        Assert.False(system.Dispatching.IsRunning);
    }

    [Fact]
    public async Task 設定で起動したらすぐスタートにできる()
    {
        await SeedAsync(trafficAgvs: [Agv1], dispatchingAgvs: [Agv1]);
        var system = await StartAsync(startOnLaunch: true);

        Assert.True(system.Dispatching.IsRunning);
    }

    [Fact]
    public async Task 起動したらスタートする設定でもマップを公開していなければ停止のままにしてログと画面で知らせる()
    {
        var system = await StartAsync(startOnLaunch: true); // マップを公開していない

        Assert.False(system.Dispatching.IsRunning);
        var notice = Assert.Single(system.Notices.Recent, n => n.Title.Japanese == "マップを公開してください");
        Assert.Equal("起動したときにスタートする設定ですが、マップがまだ公開されていないので、スタートしていません。マップの編集で公開してからスタートしてください。", notice.Detail.Japanese);
        Assert.Equal(NoticeAudience.WithPermission(PermissionName.ViewMap), notice.Audience); // 起きた物（マップ）の閲覧の人へ（2026-12-16）
        Assert.Contains(_logs.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("マップがまだ公開されていない", StringComparison.Ordinal));
    }

    [Fact]
    public async Task HTTPで運転状態を切り替えて読める()
    {
        await SeedAsync(trafficAgvs: [Agv1], dispatchingAgvs: [Agv1]);
        var system = await StartAsync();
        var client = await ServeSignedInScreenAsync(system);

        var initial = await StatusAsync(client);
        using var invalid = await Send("/system/start", "{}", "invalid");
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Equal("stopped", await StatusAsync(client));
        var token = await FormToken("/identity/user/session");
        using var started = await Send("/system/start", "{}", token);
        var afterStart = await StatusAsync(client);
        using var stopped = await Send("/system/stop", "{}", token);
        var afterStop = await StatusAsync(client);

        Assert.Equal("stopped", initial);
        Assert.Equal(HttpStatusCode.OK, started.StatusCode); // スタートは 200 と started（2026-12-21）
        Assert.Equal("started", (string?)JsonNode.Parse(await started.Content.ReadAsStringAsync(Token))!["result"]);
        Assert.Equal("started", afterStart);
        Assert.Equal(HttpStatusCode.NoContent, stopped.StatusCode);
        Assert.Equal("stopped", afterStop);
    }

    [Fact]
    public async Task マップを公開する前のスタートはHTTPで断りを返し停止のまま()
    {
        var system = await StartAsync(); // マップを公開していない
        var client = await ServeSignedInScreenAsync(system);

        using var started = await Send("/system/start", "{}", await FormToken("/identity/user/session"));

        Assert.Equal(HttpStatusCode.OK, started.StatusCode); // 業務の断りは 200 と result（2026-12-21）
        Assert.Equal("mapNotPublished", (string?)JsonNode.Parse(await started.Content.ReadAsStringAsync(Token))!["result"]);
        Assert.Equal("stopped", await StatusAsync(client));
    }

    [Fact]
    public async Task HTTPで搬送を取りやめられる()
    {
        await SeedAsync(trafficAgvs: [Agv1], dispatchingAgvs: [Agv1]);
        var system = await StartAsync();
        var client = await ServeSignedInScreenAsync(system);
        var id = await system.Dispatching.RequestTransportAsync(new TransportOrder("test", ["C-1"], S, "station-1", D, "device-1", CarrierX, TransportPriority.Unranked, DateTimeOffset.MaxValue), Token);

        var cancel = $"/transports/{id.Value}/cancel";
        using var anonymous = new HttpClient { BaseAddress = client.BaseAddress };
        using var denied = await anonymous.PostAsync(new Uri(cancel, UriKind.Relative), null, Token);
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        using var invalid = await Send(cancel, "{}", "invalid");
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        var csrf = await FormToken("/identity/user/session");
        using var canceled = await Send(cancel, "{}", csrf);
        using var unknown = await Send("/transports/999/cancel", "{}", csrf);

        Assert.Equal(HttpStatusCode.OK, canceled.StatusCode);
        Assert.Equal("canceled", (string?)JsonNode.Parse(await canceled.Content.ReadAsStringAsync(Token))!["result"]);
        Assert.Equal((HttpStatusCode.OK, "notFound"), (unknown.StatusCode, (string?)JsonNode.Parse(await unknown.Content.ReadAsStringAsync(Token))!["result"])); // 知らない搬送も 200 と result（2026-12-21）
    }

    [Fact]
    public async Task HTTPで中断した搬送のやり直しと取りやめを頼める()
    {
        await SeedAsync(trafficAgvs: [Agv1], dispatchingAgvs: [Agv1]);
        var system = await StartAsync();
        var client = await ServeSignedInScreenAsync(system);
        var id = await system.Dispatching.RequestTransportAsync(new TransportOrder("test", ["C-1"], S, "station-1", D, "device-1", CarrierX, TransportPriority.Unranked, DateTimeOffset.MaxValue), Token);

        using var anonymous = new HttpClient { BaseAddress = client.BaseAddress };
        using var denied = await anonymous.PostAsync(new Uri($"/transports/{id.Value}/retry", UriKind.Relative), null, Token);
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        var csrf = await FormToken("/identity/user/session");
        using var retry = await Send($"/transports/{id.Value}/retry", "{}", csrf);
        using var cancel = await Send($"/transports/{id.Value}/cancel-interrupted", "{}", csrf);
        using var unknown = await Send("/transports/999/retry", "{}", csrf);

        using var retryPermission = await Send($"/transports/{id.Value}/retry-permission", "{}", csrf);

        // 中断していない搬送なので、どちらも断る
        Assert.Equal("notRefused", (string?)JsonNode.Parse(await retryPermission.Content.ReadAsStringAsync(Token))!["result"]); // 許可を断っていない
        Assert.Equal("notInterrupted", (string?)JsonNode.Parse(await retry.Content.ReadAsStringAsync(Token))!["result"]);
        Assert.Equal("notInterrupted", (string?)JsonNode.Parse(await cancel.Content.ReadAsStringAsync(Token))!["result"]);
        Assert.Equal((HttpStatusCode.OK, "notFound"), (unknown.StatusCode, (string?)JsonNode.Parse(await unknown.Content.ReadAsStringAsync(Token))!["result"])); // 知らない搬送も 200 と result（2026-12-21）
    }
}
