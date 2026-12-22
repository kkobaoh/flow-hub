using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.SignalR.Client;

namespace FlowHub.Api.Tests;

/// <summary>
/// つながったまま受け取りをやめた画面（電波の切れたスマートフォン、眠った PC）があっても、ほかの画面への配信と、操作の後始末を待たせないテスト。
/// </summary>
public sealed class ScreenStalledTests : FlowHubSystemTestBase
{
    [Fact]
    public async Task 受け取りをやめた画面があってもほかの画面への配信は待たされない()
    {
        await SeedAsync(trafficAgvs: [], dispatchingAgvs: []);
        var system = await StartAsync();
        var client = await ServeSignedInScreenAsync(system);
        await StallAsync(client);

        var received = 0;
        await using var healthy = new HubConnectionBuilder()
            .WithUrl(new Uri(client.BaseAddress!, "/hubs/screen"), options => options.Cookies = _cookies)
            .Build();
        healthy.On<JsonElement>("configuration", configuration => Volatile.Write(ref received, configuration.GetProperty("workSizes").GetArrayLength()));
        await healthy.StartAsync(Token);

        // 止まった画面の送る先のバッファ（既定 64KB）が、すぐにあふれるだけの様子を送る。どの変化も、健全な画面へはすぐ届く
        client.DefaultRequestHeaders.Add("X-FlowHub-CSRF", await FormToken("/identity/user/session"));
        var longest = TimeSpan.Zero;
        for (var i = 1; i <= 60; i++)
        {
            var watch = Stopwatch.StartNew();
            var id = string.Create(CultureInfo.InvariantCulture, $"{i}-{new string('x', 90)}");
            Assert.Equal((HttpStatusCode.OK, "saved"), await OperateAsync(client, "/configuration/work-sizes", new JsonObject { ["id"] = id }.ToJsonString()));
            Assert.True(await TestWait.EventuallyAsync(() => Volatile.Read(ref received) == i, attempts: 300), $"{i} 回目の様子が届きません。");
            longest = watch.Elapsed > longest ? watch.Elapsed : longest;
        }

        Assert.True(longest < TimeSpan.FromSeconds(2), $"一番遅い配信に {longest.TotalSeconds:0.0} 秒かかりました。");
    }

    /// <summary>画面としてつなぎ（ロングポーリング）、初めの1回だけ受け取って、そのあとは受け取りに来ない。</summary>
    private static async Task StallAsync(HttpClient client)
    {
        using var negotiated = await client.PostAsync(new Uri("/hubs/screen/negotiate?negotiateVersion=1", UriKind.Relative), content: null, Token);
        negotiated.EnsureSuccessStatusCode();
        var id = JsonNode.Parse(await negotiated.Content.ReadAsStringAsync(Token))!["connectionToken"]!.GetValue<string>();
        var hub = new Uri($"/hubs/screen?id={id}", UriKind.Relative);
        using var opened = await client.GetAsync(hub, Token); // 初めの GET は、つながりを開くだけで、すぐ返る
        opened.EnsureSuccessStatusCode();
        using var handshake = new StringContent("{\"protocol\":\"json\",\"version\":1}\u001e");
        using var greeted = await client.PostAsync(hub, handshake, Token);
        greeted.EnsureSuccessStatusCode();
    }
}
