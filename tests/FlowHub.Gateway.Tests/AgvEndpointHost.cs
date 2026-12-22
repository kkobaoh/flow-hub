using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using FlowHub.Gateway.Agv;
using FlowHub.Traffic.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;

namespace FlowHub.Gateway.Tests;

/// <summary>
/// AGV との通信の窓口を載せた、ローカルのサーバー。テストは、ここへ HTTP で話しかける。
/// </summary>
internal sealed class AgvEndpointHost : IAsyncDisposable
{
    private static readonly CancellationToken None = CancellationToken.None;

    private readonly WebApplication _app;

    private AgvEndpointHost(WebApplication app, HttpClient client)
    {
        _app = app;
        Client = client;
    }

    public HttpClient Client { get; }

    /// <summary>
    /// サーバーを立てる。
    /// </summary>
    public static async Task<AgvEndpointHost> StartAsync(IAgvLink traffic, TimeSpan commandWait, TimeProvider timeProvider, IGatewayAlerts alerts)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var app = builder.Build();
        app.MapAgvEndpoints(traffic, new AgvEndpointOptions { CommandWait = commandWait }, timeProvider, alerts);
        await app.StartAsync(None);

        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        return new AgvEndpointHost(app, new HttpClient { BaseAddress = new Uri(address) });
    }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await _app.DisposeAsync();
    }

    /// <summary>コマンドを取りに行き、返ってきたコマンドの並びを読む。</summary>
    public async Task<JsonNode> CommandsAsync(long lastReceived, string agv = "AG0001")
    {
        using var response = await Client.GetAsync(new Uri($"/agv/{agv}/commands?lastReceived={lastReceived}", UriKind.Relative), None);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonNode.Parse(await response.Content.ReadAsStringAsync(None))!["commands"]!;
    }

    public Task<HttpResponseMessage> PositionAsync(string agv = "AG0001") =>
        Client.GetAsync(new Uri($"/agv/{agv}/position", UriKind.Relative), None);

    public Task<HttpResponseMessage> NotifyAsync(string json, string agv = "AG0001") =>
        Client.PostAsync(
            new Uri($"/agv/{agv}/notifications", UriKind.Relative),
            new StringContent(json, Encoding.UTF8, "application/json"),
            None);

    public static void AssertJson(string expected, JsonNode? actual) =>
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(expected), actual), $"期待：{expected}{Environment.NewLine}実際：{actual?.ToJsonString()}");
}
