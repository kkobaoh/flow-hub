namespace FlowHub.Api.Tests;

/// <summary>上位の代わりの、ローカルのサーバー（届いた報告の JSON を覚える。<see cref="Status"/> で、届かない上位の代わりもする）。</summary>
internal sealed class HostReceiver : IAsyncDisposable
{
    private readonly Microsoft.AspNetCore.Builder.WebApplication _app;
    private readonly System.Collections.Concurrent.ConcurrentQueue<System.Text.Json.Nodes.JsonNode> _received = new();

    private HostReceiver(Microsoft.AspNetCore.Builder.WebApplication app) => _app = app;

    public string Url { get; private set; } = string.Empty;

    public int Status { get; set; } = 204;

    public IReadOnlyList<System.Text.Json.Nodes.JsonNode> Received => [.. _received];

    /// <summary>届いた報告（中身のない確かめを除く。起動してすぐにも、確かめが1回届く）。</summary>
    public IReadOnlyList<System.Text.Json.Nodes.JsonNode> Reports => [.. _received.Where(r => r["type"]?.GetValue<string>() != "check")];

    public static async Task<HostReceiver> StartAsync()
    {
        var builder = Microsoft.AspNetCore.Builder.WebApplication.CreateSlimBuilder();
        Microsoft.AspNetCore.Hosting.HostingAbstractionsWebHostBuilderExtensions.UseUrls(builder.WebHost, "http://127.0.0.1:0");
        var app = builder.Build();
        var receiver = new HostReceiver(app);
        Microsoft.AspNetCore.Builder.EndpointRouteBuilderExtensions.MapPost(app, "/flowhub/reports", async (Microsoft.AspNetCore.Http.HttpRequest request, CancellationToken cancellationToken) =>
        {
            using var reader = new StreamReader(request.Body);
            var body = await reader.ReadToEndAsync(cancellationToken);
            if (receiver.Status is >= 200 and < 300)
            {
                receiver._received.Enqueue(System.Text.Json.Nodes.JsonNode.Parse(body)!);
            }

            return Microsoft.AspNetCore.Http.Results.StatusCode(receiver.Status);
        });
        await app.StartAsync(CancellationToken.None);
        var address = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions
            .GetRequiredService<Microsoft.AspNetCore.Hosting.Server.IServer>(app.Services)
            .Features.Get<Microsoft.AspNetCore.Hosting.Server.Features.IServerAddressesFeature>()!.Addresses.First();
        receiver.Url = address + "/flowhub/reports";
        return receiver;
    }

    public ValueTask DisposeAsync() => _app.DisposeAsync();
}
