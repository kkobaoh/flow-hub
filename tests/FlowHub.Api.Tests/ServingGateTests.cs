using FlowHub.Api.Redundancy;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace FlowHub.Api.Tests;

/// <summary>控えのあいだと、主であることを確かめられないあいだの断り方（docs/domain/system.md「2台が同時に主にならない守り」）のテスト。</summary>
public sealed class ServingGateTests
{
    private static async Task<(int Status, string Body)> AskAsync(string path, bool serving)
    {
        using var services = new ServiceCollection().BuildServiceProvider();
        var app = new ApplicationBuilder(services);
        ServingGate.Use(app, () => serving);
        app.Run(context => context.Response.WriteAsync("本体"));
        using var body = new MemoryStream();
        var context = new DefaultHttpContext { RequestServices = services, Request = { Path = path }, Response = { Body = body } };
        await app.Build()(context);
        return (context.Response.StatusCode, System.Text.Encoding.UTF8.GetString(body.ToArray()));
    }

    [Fact]
    public async Task 受け付けてよければそのまま通す() => Assert.Equal((200, "本体"), await AskAsync("/system/status", serving: true));

    [Fact]
    public async Task 受け付けないあいだは生きているかにだけ答える()
    {
        Assert.Equal((200, "Healthy"), await AskAsync("/health/live", serving: false));
        Assert.Equal((503, "Unhealthy"), await AskAsync("/health/ready", serving: false));
        var (status, body) = await AskAsync("/system/status", serving: false);
        Assert.Equal(503, status);
        Assert.Contains("受け付けていません", body, StringComparison.Ordinal);
        Assert.Contains("not accepting", body, StringComparison.Ordinal);
    }

    [Fact]
    public void 切り替わりの知らせには前と今のサーバーの名前を日本語と英語の両方で書く()
    {
        var (title, detail) = PrimaryHosting.TakeoverNotice("AGV-01", "AGV-02");

        Assert.Equal(("サーバーが切り替わりました", "The server has been switched"), (title.Japanese, title.English));
        Assert.All([detail.Japanese, detail.English], text =>
        {
            Assert.Contains("AGV-01", text, StringComparison.Ordinal);
            Assert.Contains("AGV-02", text, StringComparison.Ordinal);
        });
    }
}
