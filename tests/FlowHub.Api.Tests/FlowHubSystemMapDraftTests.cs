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
/// 組み立てのテスト。マップの下書きと公開（マップの編集の画面から）。DB は一時フォルダーの SQLite。
/// </summary>
public sealed class FlowHubSystemMapDraftTests : FlowHubSystemTestBase
{
    // ---- マップの下書き（マップの編集の画面から） ----

    [Fact]
    public async Task 下書きがなければ公開中の版の写しを返し保存したら番号を進めて古い番号からの保存は断る()
    {
        await SeedAsync(trafficAgvs: [], dispatchingAgvs: []);
        var system = await StartAsync();
        var client = await ServeSignedInScreenAsync(system);
        using var anonymous = new HttpClient { BaseAddress = client.BaseAddress };
        Assert.Equal(HttpStatusCode.Unauthorized, (await OperateAsync(anonymous, "/map/draft", "{}")).Status);
        using var anonymousDraft = await anonymous.GetAsync(new Uri("/map/draft", UriKind.Relative), Token);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymousDraft.StatusCode);
        var first = await GetJsonAsync(client, "/map/draft");
        Assert.Equal(0, (int)first["revision"]!);
        Assert.Null(first["savedAt"]);
        Assert.Equal(1, (int)first["publishedVersion"]!);
        Assert.Equal(["A", "S", "D"], first["draft"]!["panels"]!.AsArray().Select(p => (string)p!["id"]!));

        // 検証しない：つながりの先のパネルがなくても保存できる
        const string Draft = """{ "panelSizeMm": 1000, "panels": [{ "id": "P1", "type": "Normal", "hasChargingPin": false, "carrierLoweringHeading": null, "column": 0, "row": 0, "crossOffsetEastMm": 0, "crossOffsetSouthMm": 0, "outline": null }], "connections": [{ "from": "P1", "to": "NOWHERE", "distanceMm": 1000, "heading": 90, "oneWay": false }] }""";
        var save = $$"""{ "revision": 0, "draft": {{Draft}} }""";
        Assert.Equal(HttpStatusCode.BadRequest, (await OperateAsync(client, "/map/draft", save)).Status);
        client.DefaultRequestHeaders.Add("X-FlowHub-CSRF", await FormToken("/identity/user/session"));
        var saved = await OperateAsync(client, "/map/draft", save);
        var stale = await OperateAsync(client, "/map/draft", $$"""{ "revision": 0, "draft": {{Draft}} }""");
        var noDraft = await OperateAsync(client, "/map/draft", """{ "revision": 1 }""");

        Assert.Equal((HttpStatusCode.OK, "saved"), saved);
        Assert.Equal((HttpStatusCode.OK, "stale"), stale);
        Assert.Equal(HttpStatusCode.BadRequest, noDraft.Status);
        var second = await GetJsonAsync(client, "/map/draft");
        Assert.Equal(1, (int)second["revision"]!);
        Assert.NotNull(second["savedAt"]);
        Assert.Equal("NOWHERE", (string)second["draft"]!["connections"]![0]!["to"]!);
    }

    [Fact]
    public async Task マップが1つもない現場でも空の下書きを保存しパネルを置いて最初の版を公開できる()
    {
        var system = await StartAsync();
        var client = await ServeSignedInScreenAsync(system);
        client.DefaultRequestHeaders.Add("X-FlowHub-CSRF", await FormToken("/identity/user/session"));
        const string Empty = """{ "panelSizeMm": 900, "panels": [], "connections": [] }""";
        const string One = """{ "panelSizeMm": 900, "panels": [{ "id": "P1", "type": "Normal", "hasChargingPin": false, "carrierLoweringHeading": null, "column": 0, "row": 0, "crossOffsetEastMm": 0, "crossOffsetSouthMm": 0, "outline": null }], "connections": [] }""";
        var first = await GetJsonAsync(client, "/map/draft");
        Assert.Null(first["draft"]);
        Assert.Equal(0, (int)first["publishedVersion"]!);

        var saved = await PostJsonAsync(client, "/map/draft", $$"""{ "revision": 0, "draft": {{Empty}} }""");
        Assert.Equal("saved", (string?)saved["result"]);
        Assert.Equal(900, (int)(await GetJsonAsync(client, "/map/draft"))["draft"]!["panelSizeMm"]!);
        var empty = await PostJsonAsync(client, "/map/draft/publish", $$"""{ "revision": 1, "draft": {{Empty}} }""");
        Assert.Equal("problems", (string?)empty["result"]); // 空のマップは公開しない

        var published = await PostJsonAsync(client, "/map/draft/publish", $$"""{ "revision": 1, "draft": {{One}} }""");

        Assert.Equal("published", (string?)published["result"]);
        Assert.Equal(1, (int)published["version"]!);
        Assert.Equal(["P1"], (await GetJsonAsync(client, "/map/draft"))["draft"]!["panels"]!.AsArray().Select(p => (string)p!["id"]!));
    }

    [Fact]
    public async Task 下書きを公開するときと同じに検証して見つかった問題を文で返す()
    {
        await SeedAsync(trafficAgvs: [], dispatchingAgvs: []);
        var system = await StartAsync();
        var client = await ServeSignedInScreenAsync(system);
        client.DefaultRequestHeaders.Add("X-FlowHub-CSRF", await FormToken("/identity/user/session"));
        var published = (await GetJsonAsync(client, "/map/draft"))["draft"]!.ToJsonString();
        const string Broken = """{ "panelSizeMm": 1000, "panels": [{ "id": "P1", "type": "Normal", "hasChargingPin": false, "carrierLoweringHeading": null, "column": 0, "row": 0, "crossOffsetEastMm": 0, "crossOffsetSouthMm": 0, "outline": null }], "connections": [{ "from": "P1", "to": "NOWHERE", "distanceMm": 1000, "heading": 90, "oneWay": false }] }""";

        var ok = await PostJsonAsync(client, "/map/draft/validate", $$"""{ "draft": {{published}} }""");
        var broken = await PostJsonAsync(client, "/map/draft/validate", $$"""{ "draft": {{Broken}} }""");

        Assert.Empty(ok["problems"]!.AsArray());
        Assert.Contains(broken["problems"]!.AsArray(), p => ((string)p!["ja"]!).Contains("NOWHERE", StringComparison.Ordinal));
        Assert.Equal(0, (int)(await GetJsonAsync(client, "/map/draft"))["revision"]!); // 検証では保存しない
        var saved = await PostJsonAsync(client, "/map/draft", $$"""{ "revision": 0, "draft": {{Broken}} }""");
        var refused = await PostJsonAsync(client, "/map/draft/publish", new JsonObject { ["revision"] = (int)saved["revision"]! }.ToJsonString());
        Assert.Equal("problems", (string?)refused["result"]);
        Assert.Contains(refused["problems"]!.AsArray(), p => ((string)p!["ja"]!).Contains("NOWHERE", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AGVがいるパネルをなくす版は公開を断りどのAGVかを出しほかは停止中で走っているAGVがなければ公開してすぐ切り替え下書きを消す()
    {
        await SeedAsync(trafficAgvs: [Agv1], dispatchingAgvs: [Agv1]);
        var system = await StartAsync();
        var client = await ServeSignedInScreenAsync(system);
        client.DefaultRequestHeaders.Add("X-FlowHub-CSRF", await FormToken("/identity/user/session"));
        await system.Dispatching.ChangeControlStatusAsync(Agv1, ControlStatus.AssignmentPaused, PositionReset.To(new PanelId("A"), new Heading(0)), Token);
        var reset = (await CommandsAsync(client, -1)).Single()!;
        using (await client.PostAsync(
            new Uri("/agv/AG0001/notifications", UriKind.Relative),
            new StringContent($$"""{ "type": "positionResetCompleted", "number": {{reset["number"]}} }""", Encoding.UTF8, "application/json"),
            Token))
        {
        }

        // A を P1 に置き換えた版（A にいる AG0001 は、いるパネルがなくなる）
        var original = (await GetJsonAsync(client, "/map/draft"))["draft"]!.ToJsonString();
        var draft = original.Replace("\"A\"", "\"P1\"", StringComparison.Ordinal);
        var stale = await PostJsonAsync(client, "/map/draft/publish", $$"""{ "revision": 5, "draft": {{draft}} }""");
        var refused = await PostJsonAsync(client, "/map/draft/publish", $$"""{ "revision": 0, "draft": {{draft}} }""");

        Assert.Equal("stale", (string)stale["result"]!);
        Assert.Equal("problems", (string)refused["result"]!);
        Assert.Contains(refused["problems"]!.AsArray(), p => ((string)p!["ja"]!).Contains("AGV AG0001 がいるパネル A", StringComparison.Ordinal));
        var agv = system.Traffic.GetAgv(Agv1);
        Assert.Equal((ControlStatus.AssignmentPaused, AgvPosition.At(new PanelId("A"), new Heading(0))), (agv.Control, agv.Position)); // 何も変えていない

        // AGV がいるパネルを残した版は、公開する
        var published = await PostJsonAsync(client, "/map/draft/publish", $$"""{ "revision": 0, "draft": {{original}} }""");
        Assert.Equal("published", (string)published["result"]!);
        Assert.Equal(2, (int)published["version"]!);
        Assert.Empty(published["agvs"]!.AsArray());
        var after = await GetJsonAsync(client, "/map/draft");
        Assert.Null(after["savedAt"]); // 下書きは消え、公開中の版の写しから始める
        Assert.Equal(2, (int)after["publishedVersion"]!);
        Assert.Contains(after["draft"]!["panels"]!.AsArray(), p => (string)p!["id"]! == "A");
    }

    [Fact]
    public async Task マップの公開中はスタートを待たせず断り公開後の再操作で開始する()
    {
        await SeedAsync(trafficAgvs: [], dispatchingAgvs: []);
        var system = await StartAsync();
        var client = await ServeSignedInScreenAsync(system);
        client.DefaultRequestHeaders.Add("X-FlowHub-CSRF", await FormToken("/identity/user/session"));
        var draft = (await GetJsonAsync(client, "/map/draft"))["draft"]!.ToJsonString();
        var publishing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancellationToken = Token;
        using var release = new ManualResetEventSlim();
        _logs.OnRecorded = entry =>
        {
            if (entry.Category != typeof(MapPublisher).FullName) return;
            publishing.TrySetResult();
            release.Wait(cancellationToken);
        };
        var publish = PostJsonAsync(client, "/map/draft/publish", $$"""{ "revision": 0, "draft": {{draft}} }""");
        try
        {
            await publishing.Task.WaitAsync(TimeSpan.FromSeconds(10), Token);
            using var response = await client.PostAsync(new Uri("/system/start", UriKind.Relative), null, Token).WaitAsync(TimeSpan.FromSeconds(5), Token);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode); // 業務の断りは 200 と result（2026-12-21）
            Assert.Equal("mapPublishing", (string?)JsonNode.Parse(await response.Content.ReadAsStringAsync(Token))!["result"]);
        }
        finally
        {
            release.Set();
            await publish;
        }
        Assert.Equal("published", (string?)(await publish)["result"]);
        Assert.Equal("stopped", await StatusAsync(client));
        using var started = await client.PostAsync(new Uri("/system/start", UriKind.Relative), null, Token);
        Assert.Equal(HttpStatusCode.OK, started.StatusCode); // スタートは 200 と started（2026-12-21）
        Assert.Equal("started", await StatusAsync(client));
    }

    [Fact]
    public async Task 運転中と装置の受け渡しパネルがなくなる版は公開しない()
    {
        await SeedAsync(trafficAgvs: [], dispatchingAgvs: []);
        await SeedConsumablesAsync(); // 装置 AA0001 は D、ステーション ST0001 は S
        var system = await StartAsync();
        var client = await ServeSignedInScreenAsync(system);
        client.DefaultRequestHeaders.Add("X-FlowHub-CSRF", await FormToken("/identity/user/session"));
        var published = (await GetJsonAsync(client, "/map/draft"))["draft"]!.ToJsonString();
        var withoutD = published.Replace("\"D\"", "\"D9\"", StringComparison.Ordinal);

        var validated = await PostJsonAsync(client, "/map/draft/validate", $$"""{ "draft": {{withoutD}} }""");
        var refused = await PostJsonAsync(client, "/map/draft/publish", $$"""{ "revision": 0, "draft": {{withoutD}} }""");
        using var started = await Send("/system/start", "{}", await FormToken("/identity/user/session"));
        started.EnsureSuccessStatusCode();

        var running = await PostJsonAsync(client, "/map/draft/publish", $$"""{ "revision": 0, "draft": {{published}} }""");

        Assert.Contains(validated["problems"]!.AsArray(), p => ((string)p!["ja"]!).StartsWith("装置 AA0001 の受け渡しパネル D が", StringComparison.Ordinal));
        Assert.Equal("problems", (string)refused["result"]!);
        Assert.Equal("running", (string)running["result"]!);
        Assert.Equal(1, (int)(await GetJsonAsync(client, "/map/draft"))["publishedVersion"]!);
    }

    [Fact]
    public async Task キャリアの高さを手入力で入れて空にでき下書きと一緒に読める()
    {
        await SeedAsync(trafficAgvs: [], dispatchingAgvs: []); // 受け渡しパネルは S と D
        var system = await StartAsync();
        var client = await ServeSignedInScreenAsync(system);
        const string path = "/map/carrier-heights/S";
        const string set = """{ "heightMm": 320 }""";
        using var anonymous = new HttpClient { BaseAddress = client.BaseAddress };
        Assert.Equal(HttpStatusCode.Unauthorized, (await OperateAsync(anonymous, path, set)).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await OperateAsync(client, path, set)).Status);
        Assert.Empty((await GetJsonAsync(client, "/map/draft"))["heights"]!.AsArray());
        client.DefaultRequestHeaders.Add("X-FlowHub-CSRF", await FormToken("/identity/user/session"));
        var saved = await PostJsonAsync(client, path, set);
        var heights = (await GetJsonAsync(client, "/map/draft"))["heights"]!.AsArray();
        var notTransfer = await PostJsonAsync(client, "/map/carrier-heights/A", """{ "heightMm": 320 }""");
        var zero = await OperateAsync(client, "/map/carrier-heights/S", """{ "heightMm": 0 }""");
        var cleared = await PostJsonAsync(client, "/map/carrier-heights/S", """{ "heightMm": null }""");

        Assert.Equal("saved", (string)saved["result"]!);
        Assert.Equal("manual", (string)saved["height"]!["source"]!);
        Assert.Equal(("S", 320), ((string)heights.Single()!["panel"]!, (int)heights.Single()!["heightMm"]!));
        Assert.Equal("notTransferPanel", (string)notTransfer["result"]!);
        Assert.Equal(HttpStatusCode.BadRequest, zero.Status);
        Assert.Equal("saved", (string)cleared["result"]!);
        Assert.Null(cleared["height"]);
        Assert.Empty((await GetJsonAsync(client, "/map/draft"))["heights"]!.AsArray());
    }
}
