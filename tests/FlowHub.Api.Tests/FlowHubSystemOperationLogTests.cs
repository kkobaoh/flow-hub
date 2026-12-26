using System.Net;
using System.Text.Json.Nodes;
using FlowHub.Api.Composition;
using FlowHub.Api.Database;
using FlowHub.Identity.Contracts;
using FlowHub.Identity.Infrastructure;
using FlowHub.Notifications;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace FlowHub.Api.Tests;

/// <summary>画面の操作の記録（製品化の P7。docs/domain/system.md「操作の記録」）のテスト。</summary>
public sealed class FlowHubSystemOperationLogTests : FlowHubSystemTestBase
{
    private IOperationLog Log => IdentityDatabase.OpenOperationLog(b => Databases.Configure(b, Database, IdentityDatabase.Schema));

    private async Task<OperationRecord[]> RecordsAsync() =>
        [.. (await Log.FindAsync(OperationQuery.Latest(1000), Token)).Entries.Reverse().Select(entry => entry.Record)];

    private async Task<string> CsrfAsync() => await FormToken("/identity/user/session");

    [Fact]
    public async Task 画面のすべての操作に名前がある()
    {
        await ServeAsync(await StartAsync());

        var nameless = _app!.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .SelectMany(endpoint => (endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? ["POST"]).Select(method => (Method: method, Pattern: endpoint.RoutePattern.RawText!)))
            .Where(endpoint => RecordedOperations.IsRecorded(endpoint.Method, endpoint.Pattern) && !RecordedOperations.HasName(endpoint.Pattern));

        Assert.Empty(nameless);
    }

    [Fact]
    public async Task だれが何に何をしてできたかを残しパスワードは残さない()
    {
        await ServeSignedInScreenAsync(await StartAsync());

        using var rename = await Send("/works/TMP-000001/rename", """{"id":"W-9"}""", await CsrfAsync());

        Assert.Contains("notFound", await rename.Content.ReadAsStringAsync(Token), StringComparison.Ordinal); // 答えは変わらない
        var records = await RecordsAsync();
        Assert.Equal(
            ["初期設定にログインする", "最初の管理者を作る", "ログインする", "はじめのパスワードを決める", "ワークの仮の ID を直す"],
            records.Select(record => record.Operation));
        Assert.Equal(["setup", "setup", "screen", "screen", "screen"], records.Select(record => record.UserId));
        Assert.Equal([true, true, true, true, false], records.Select(record => record.Succeeded));
        var last = records[^1];
        Assert.Equal(("TMP-000001", """{"id":"W-9"}""", "notFound"), (last.Target, last.Detail, last.Result));
        Assert.All(records, record => Assert.DoesNotContain("password", record.Detail, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ログインの失敗も入れられたIDで残す()
    {
        await ServeSignedInScreenAsync(await StartAsync());

        using var denied = await Send("/identity/user/login", """{"userId":"intruder","password":"guess"}""", await FormToken("/identity/user/form"));
        using var forged = await Send("/identity/user/login", """{"userId":"flood","password":"guess"}""", "wrong-token");

        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, forged.StatusCode);
        var records = await RecordsAsync();
        Assert.Equal(("intruder", false, "401"), (records[^1].UserId, records[^1].Succeeded, records[^1].Result)); // 画面から来ていない頼み（400）は残さない
    }

    [Fact]
    public async Task 長い中身は頭だけを残しDBに残せない文字は除く()
    {
        await ServeSignedInScreenAsync(await StartAsync());

        using var designate = await Send("/works/W-1/designate", new JsonObject { ["recipe"] = new string('あ', 5000), ["size"] = "\0" }.ToJsonString(), await CsrfAsync());
        using var login = await Send("/identity/user/login", """{"userId":"a\u0000b","password":"x"}""", await FormToken("/identity/user/form"));

        var records = await RecordsAsync();
        Assert.StartsWith("""{"recipe":"ああ""", records[^2].Detail, StringComparison.Ordinal);
        Assert.InRange(records[^2].Detail.Length, OperationRecorder.MaxDetail, OperationRecorder.MaxDetail + 20);
        Assert.Equal("ab", records[^1].UserId);
    }

    [Fact]
    public async Task 読むだけの要求とログインしていない要求は残さない()
    {
        var client = await ServeSignedInScreenAsync(await StartAsync());
        var before = (await RecordsAsync()).Length;

        using var read = await client.GetAsync(new Uri("/identity/user/users", UriKind.Relative), Token);
        using var anonymous = new HttpClient { BaseAddress = client.BaseAddress };
        using var refused = await anonymous.PostAsync(new Uri("/system/stop", UriKind.Relative), null, Token);

        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        Assert.Equal(before, (await RecordsAsync()).Length);
    }

    [Fact]
    public async Task 管理者は記録を新しい順に絞って読める()
    {
        var client = await ServeSignedInScreenAsync(await StartAsync());
        using var stop = await Send("/system/stop", "", await CsrfAsync());

        var all = JsonNode.Parse(await client.GetStringAsync(new Uri("/identity/user/operations", UriKind.Relative), Token))!;
        var latest = all["operations"]![0]!;
        Assert.Equal("運転を停止する", latest["operation"]!["ja"]!.GetValue<string>());
        Assert.True(latest["succeeded"]!.GetValue<bool>());
        Assert.False(all["hasMore"]!.GetValue<bool>());

        var found = JsonNode.Parse(await client.GetStringAsync(new Uri("/identity/user/operations?user=screen&text=" + Uri.EscapeDataString("停止"), UriKind.Relative), Token))!;
        Assert.Single(found["operations"]!.AsArray());
        var foundInEnglish = JsonNode.Parse(await client.GetStringAsync(new Uri("/identity/user/operations?user=screen&text=stop%20the", UriKind.Relative), Token))!;
        Assert.Equal("Stop the system", Assert.Single(foundInEnglish["operations"]!.AsArray())!["operation"]!["en"]!.GetValue<string>()); // 英語の名前でも探せる
        var future = JsonNode.Parse(await client.GetStringAsync(new Uri("/identity/user/operations?from=2999-01-01T00:00:00Z", UriKind.Relative), Token))!;
        Assert.Empty(future["operations"]!.AsArray());
        using var unreadable = await client.GetAsync(new Uri("/identity/user/operations?from=x", UriKind.Relative), Token);
        Assert.Equal(HttpStatusCode.BadRequest, unreadable.StatusCode);
    }

    [Fact]
    public async Task 管理者でなければ記録を読めない()
    {
        var client = await ServeSignedInScreenAsync(await StartAsync());
        using var added = await Send("/identity/user/users", """{"userId":"viewer"}""", await CsrfAsync());
        var temporary = JsonNode.Parse(await added.Content.ReadAsStringAsync(Token))!["temporaryPassword"]!.GetValue<string>();
        Assert.DoesNotContain(temporary, string.Concat((await RecordsAsync()).Select(record => record.ToString())), StringComparison.Ordinal);

        using var login = await Send("/identity/user/login", new JsonObject { ["userId"] = "viewer", ["password"] = temporary }.ToJsonString(), await FormToken("/identity/user/form"));
        using var changed = await Send("/identity/user/initial-password", """{"password":"viewer-test-password"}""", await CsrfAsync());
        changed.EnsureSuccessStatusCode();
        using var refused = await client.GetAsync(new Uri("/identity/user/operations", UriKind.Relative), Token);

        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
    }

    [Fact]
    public async Task 記録を残せなくても操作の答えを返して知らせる()
    {
        var notices = InMemoryNotices.Create(TimeProvider.System);
        var recorder = new OperationRecorder(new BrokenLog(), notices, TimeProvider.System, _loggerFactory.CreateLogger("c"));
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var app = builder.Build();
        app.Use(recorder.RunAsync);
        app.MapPost("/identity/user/login", () => Results.Json(new { result = "accepted" }));
        await app.StartAsync(Token);
        using var client = new HttpClient { BaseAddress = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First()) };

        for (var i = 0; i < 2; i++)
        {
            using var body = new StringContent("""{"userId":"a"}""");
            using var response = await client.PostAsync(new Uri("/identity/user/login", UriKind.Relative), body, Token);
            Assert.Equal("""{"result":"accepted"}""", await response.Content.ReadAsStringAsync(Token));
        }

        Assert.Equal("操作の記録を残せませんでした", Assert.Single(notices.Recent).Title.Japanese); // 続いても1時間に1回
        Assert.Equal(2, _logs.Entries.Count(entry => entry.Level == LogLevel.Error));
    }

    private sealed class BrokenLog : IOperationLog
    {
        public Task AddAsync(OperationRecord record, CancellationToken cancellationToken) => Task.FromException(new InvalidOperationException("DB が止まっている"));

        public Task<OperationPage> FindAsync(OperationQuery query, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task PurgeAsync(DateTimeOffset before, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
