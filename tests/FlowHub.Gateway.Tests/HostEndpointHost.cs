using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using FlowHub.Gateway.HostSystem;
using FlowHub.HostLink.Contracts;
using FlowHub.Works.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace FlowHub.Gateway.Tests;

/// <summary>
/// 上位との通信の窓口を載せた、ローカルのサーバー。テストは、ここへ HTTP で話しかける。
/// </summary>
internal sealed class HostEndpointHost : IAsyncDisposable
{
    /// <summary>テストで窓口に設定するキー。</summary>
    public const string Key = "test-host-key";

    private static readonly CancellationToken None = CancellationToken.None;

    private readonly WebApplication _app;

    private HostEndpointHost(WebApplication app, HttpClient client)
    {
        _app = app;
        Client = client;
    }

    public HttpClient Client { get; }

    /// <summary>搬送の頼みの窓口だけを渡して始める（セルとしての窓口は、ない）。</summary>
    public static Task<HostEndpointHost> StartAsync(HostWindow<IHostWorkLink> works, HostAccessKey key, IGatewayAlerts alerts) =>
        StartAsync(works, HostWindow.NotLinked<IHostCellLink>(), key, alerts);

    /// <summary>搬送の頼みの窓口とセルとしての窓口を渡して始める（消耗品の搬送の頼みの窓口は、ない）。</summary>
    public static Task<HostEndpointHost> StartAsync(HostWindow<IHostWorkLink> works, HostWindow<IHostCellLink> cell, HostAccessKey key, IGatewayAlerts alerts) =>
        StartAsync(works, cell, HostWindow.NotLinked<IHostConsumableLink>(), key, alerts);

    public static async Task<HostEndpointHost> StartAsync(HostWindow<IHostWorkLink> works, HostWindow<IHostCellLink> cell, HostWindow<IHostConsumableLink> consumables, HostAccessKey key, IGatewayAlerts alerts)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var app = builder.Build();
        app.MapHostEndpoints(works, cell, consumables, key, alerts);
        await app.StartAsync(None);

        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        return new HostEndpointHost(app, new HttpClient { BaseAddress = new Uri(address) });
    }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await _app.DisposeAsync();
    }

    /// <summary>キーを付けて POST する（<paramref name="key"/> が null なら、ヘッダーを付けない）。</summary>
    public async Task<HttpResponseMessage> PostAsync(string path, string json, string? key = Key)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(path, UriKind.Relative)) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        if (key is not null)
        {
            request.Headers.Add(HostEndpoints.KeyHeader, key);
        }

        return await Client.SendAsync(request, None);
    }

    /// <summary>キーを付けて GET する（<paramref name="key"/> が null なら、ヘッダーを付けない）。</summary>
    public async Task<HttpResponseMessage> GetAsync(string path, string? key = Key)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(path, UriKind.Relative));
        if (key is not null)
        {
            request.Headers.Add(HostEndpoints.KeyHeader, key);
        }

        return await Client.SendAsync(request, None);
    }

    public static async Task AssertJsonAsync(HttpStatusCode status, string expected, HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync(None);
        Assert.Equal(status, response.StatusCode);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(expected), JsonNode.Parse(body)), $"期待：{expected}{Environment.NewLine}実際：{body}");
    }
}

/// <summary>
/// 上位との連携の窓口の偽物。返す答えをテストで決められ、窓口が渡してきた頼みを覚えておく。
/// </summary>
internal sealed class FakeHostWorkLink : IHostWorkLink
{
    public HostRequestAnswer Answer { get; set; } = new HostRequestAccepted(HostWaitingReason.NotWaiting);

    public HostCancelResult CancelResult { get; set; } = HostCancelResult.Canceled;

    public HostTakenOutResult TakenOutResult { get; set; } = HostTakenOutResult.Removed;

    public IReadOnlyList<HostTransportStatus> TransportList { get; set; } = [];

    public IReadOnlyList<HostWorkLocation> Locations { get; set; } = [];

    public IReadOnlyList<HostAgvStatus> AgvList { get; set; } = [];

    public HostOperationState Operation { get; set; } = HostOperationState.Stopped;

    public List<HostWorkTransportRequest> Requests { get; } = [];

    public List<HostCommandId> Cancels { get; } = [];

    public List<WorkId> TakenOut { get; } = [];

    public Task<HostRequestAnswer> RequestTransportAsync(HostWorkTransportRequest request, CancellationToken cancellationToken)
    {
        Requests.Add(request);
        return Task.FromResult(Answer);
    }

    public Task<HostCancelResult> CancelAsync(HostCommandId command, CancellationToken cancellationToken)
    {
        Cancels.Add(command);
        return Task.FromResult(CancelResult);
    }

    public Task<HostTakenOutResult> ReportTakenOutAsync(WorkId work, CancellationToken cancellationToken)
    {
        TakenOut.Add(work);
        return Task.FromResult(TakenOutResult);
    }

    public IReadOnlyList<HostTransportStatus> Transports() => TransportList;

    public IReadOnlyList<HostWorkLocation> WorkLocations() => Locations;

    public IReadOnlyList<HostAgvStatus> Agvs() => AgvList;

    public HostSystemStatus SystemStatus() => new(Operation);
}

/// <summary>
/// 上位の代わりの、ローカルのサーバー。届いた POST の中身を覚え、決めた状態コードを返す（報告を送る側のテスト）。
/// </summary>
internal sealed class ReportReceiverHost : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly Lock _lock = new();
    private readonly List<(string Body, string? Key)> _received = [];

    private ReportReceiverHost(WebApplication app)
    {
        _app = app;
    }

    /// <summary>報告を受ける URL。</summary>
    public Uri Url { get; private set; } = new("http://127.0.0.1/");

    /// <summary>返す状態コード。</summary>
    public int Status { get; set; } = StatusCodes.Status204NoContent;

    /// <summary>返事をしないか（送った側が時間切れで取りやめるまで、終わらない）。</summary>
    public bool Silent { get; set; }

    /// <summary>届いた POST（届いた順）。中身と、キーのヘッダー（なければ null）。</summary>
    public IReadOnlyList<(string Body, string? Key)> Received
    {
        get
        {
            lock (_lock)
            {
                return [.. _received];
            }
        }
    }

    public static async Task<ReportReceiverHost> StartAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var app = builder.Build();
        var host = new ReportReceiverHost(app);
        app.MapPost("/mes/flowhub", async (HttpRequest request, CancellationToken cancellationToken) =>
        {
            using var reader = new StreamReader(request.Body);
            var body = await reader.ReadToEndAsync(cancellationToken);
            lock (host._lock)
            {
                host._received.Add((body, request.Headers.TryGetValue(HostEndpoints.KeyHeader, out var key) ? key.ToString() : null));
            }

            if (host.Silent)
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }

            return Results.StatusCode(host.Status);
        });
        await app.StartAsync(CancellationToken.None);
        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        host.Url = new Uri(new Uri(address), "/mes/flowhub");
        return host;
    }

    public async ValueTask DisposeAsync() => await _app.DisposeAsync();
}
