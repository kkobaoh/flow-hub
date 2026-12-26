using System.Net;
using System.Text.Json.Nodes;
using FlowHub.Notifications.Contracts;

namespace FlowHub.Api.Tests;

/// <summary>
/// 画面のメッセージを、どこまで見たか（メッセージの番号）を、ログインした人ごとにサーバーに残す窓口のテスト
/// （docs/screens.md「メッセージの列」。2026-12-10 に決定）。
/// </summary>
public sealed class MessageSeenEndpointsTests : FlowHubSystemTestBase
{
    private const string SeenPath = "/messages/seen";

    [Fact]
    public async Task どこまで見たかを読み進めるとほかの端末で読んでも同じ()
    {
        await SeedAsync(trafficAgvs: [], dispatchingAgvs: []);
        var system = await StartAsync();
        var client = await ServeSignedInScreenAsync(system);
        Assert.Equal(0, await SeenAsync(client)); // まだ残していなければ、すべて「まだ見ていない」

        await system.Notices.PostAsync(new("知らせ1", "知らせ1"), LocalizedText.Empty, NoticeAudience.Administrators, Token);
        var latest = (await system.Notices.PostAsync(new("知らせ2", "知らせ2"), LocalizedText.Empty, NoticeAudience.Administrators, Token)).Sequence;
        using var advanced = await Send(SeenPath, new JsonObject { ["seenUpTo"] = latest }.ToJsonString(), await FormToken("/identity/user/session"));
        Assert.Equal(HttpStatusCode.OK, advanced.StatusCode);
        Assert.Equal(latest, JsonNode.Parse(await advanced.Content.ReadAsStringAsync(Token))!["seenUpTo"]!.GetValue<long>());

        // 同じ人が、ほかの端末でログインして読む
        var cookie = await LoginAsync(client, "screen", "screen-test-password");
        using var other = new HttpClient { BaseAddress = client.BaseAddress };
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(SeenPath, UriKind.Relative));
        request.Headers.Add("Cookie", "FlowHub.User=" + cookie);
        using var response = await other.SendAsync(request, Token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(latest, JsonNode.Parse(await response.Content.ReadAsStringAsync(Token))!["seenUpTo"]!.GetValue<long>());
    }

    [Fact]
    public async Task まだ知らせていない番号と負の番号とトークンのない頼みは断りログインしていなければ読めない()
    {
        await SeedAsync(trafficAgvs: [], dispatchingAgvs: []);
        var system = await StartAsync();
        var client = await ServeSignedInScreenAsync(system);
        using var stranger = new HttpClient { BaseAddress = client.BaseAddress }; // ログインの Cookie がない
        using var anonymous = await stranger.GetAsync(new Uri(SeenPath, UriKind.Relative), Token);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        var latest = (await system.Notices.PostAsync(new("知らせ", "知らせ"), LocalizedText.Empty, NoticeAudience.Administrators, Token)).Sequence;

        using var beyond = await Send(SeenPath, new JsonObject { ["seenUpTo"] = latest + 1 }.ToJsonString(), await FormToken("/identity/user/session"));
        Assert.Equal(HttpStatusCode.OK, beyond.StatusCode); // 業務の断りは 200 と result（2026-12-21）
        Assert.Equal("notYetPosted", JsonNode.Parse(await beyond.Content.ReadAsStringAsync(Token))!["result"]!.GetValue<string>());
        using var negative = await Send(SeenPath, """{"seenUpTo":-1}""", await FormToken("/identity/user/session"));
        Assert.Equal(HttpStatusCode.BadRequest, negative.StatusCode);
        using var noToken = await Send(SeenPath, new JsonObject { ["seenUpTo"] = latest }.ToJsonString(), "invalid");
        Assert.Equal(HttpStatusCode.BadRequest, noToken.StatusCode);
        Assert.Equal(0, await SeenAsync(client));
    }

    private static async Task<long> SeenAsync(HttpClient client) => (await GetJsonAsync(client, SeenPath))["seenUpTo"]!.GetValue<long>();
}
