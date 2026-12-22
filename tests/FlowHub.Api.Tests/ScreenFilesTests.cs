using System.Net;
using FlowHub.Api.Hosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace FlowHub.Api.Tests;

/// <summary>ビルドした画面のファイルを配る口（製品化の P6）のテスト。</summary>
public sealed class ScreenFilesTests : IAsyncDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("flowhub-screen-").FullName;
    private WebApplication? _app;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        if (_app is not null)
        {
            await _app.DisposeAsync();
        }
        Directory.Delete(_root, recursive: true);
    }

    private async Task<HttpClient> ServeAsync(bool withScreen = true)
    {
        if (withScreen)
        {
            Directory.CreateDirectory(Path.Combine(_root, "wwwroot", "assets"));
            await File.WriteAllTextAsync(Path.Combine(_root, "wwwroot", "index.html"), "<html>画面</html>", Token);
            await File.WriteAllTextAsync(Path.Combine(_root, "wwwroot", "assets", "index-abc.js"), "// js", Token);
        }
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { ContentRootPath = _root, EnvironmentName = "Production" });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        _app = builder.Build();
        ScreenFiles.Use(_app);
        _app.MapGet("/system", () => "api");
        await _app.StartAsync(Token);
        var address = _app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        return new HttpClient { BaseAddress = new Uri(address) };
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/login")]
    [InlineData("/setup")]
    public async Task 画面の道には画面を返し新しい版にすぐ替わるように覚えさせない(string path)
    {
        using var client = await ServeAsync();

        using var response = await client.GetAsync(new Uri(path, UriKind.Relative), Token);

        Assert.Equal("<html>画面</html>", await response.Content.ReadAsStringAsync(Token));
        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
        Assert.True(response.Headers.CacheControl?.NoCache);
    }

    [Fact]
    public async Task 名前に中身の印が付いた部品は長く覚えさせる()
    {
        using var client = await ServeAsync();

        using var response = await client.GetAsync(new Uri("/assets/index-abc.js", UriKind.Relative), Token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(TimeSpan.FromDays(365), response.Headers.CacheControl?.MaxAge);
    }

    [Fact]
    public async Task 知らない道は画面にせず404を返しAPIはそのまま動く()
    {
        using var client = await ServeAsync();

        using var unknown = await client.GetAsync(new Uri("/no-such-path", UriKind.Relative), Token);

        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal("api", await client.GetStringAsync(new Uri("/system", UriKind.Relative), Token));
    }

    [Fact]
    public async Task 画面のファイルがなければAPIだけで動く()
    {
        using var client = await ServeAsync(withScreen: false);

        using var root = await client.GetAsync(new Uri("/", UriKind.Relative), Token);

        Assert.Equal(HttpStatusCode.NotFound, root.StatusCode);
        Assert.Equal("api", await client.GetStringAsync(new Uri("/system", UriKind.Relative), Token));
    }
}
