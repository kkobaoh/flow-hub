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
/// 組み立てのテスト。ワークの設定と、ワークの操作。DB は一時フォルダーの SQLite。
/// </summary>
public sealed class FlowHubSystemWorkTests : FlowHubSystemTestBase
{
    // ---- ワークの設定（サイズ、フレームの種類） ----

    [Fact]
    public async Task ワークのサイズとフレームの種類を加え消し同じ名前は断り空の名前は頼みの誤りにする()
    {
        await SeedAsync(trafficAgvs: [], dispatchingAgvs: []);
        var system = await StartAsync();
        var client = await ServeSignedInScreenAsync(system);
        client.DefaultRequestHeaders.Add("X-FlowHub-CSRF", await FormToken("/identity/user/session"));

        var addedSize = await OperateAsync(client, "/configuration/work-sizes", """{ "id": "12インチ" }""");
        var sameSize = await OperateAsync(client, "/configuration/work-sizes", """{ "id": "12インチ" }""");
        var blankSize = await OperateAsync(client, "/configuration/work-sizes", """{ "id": " " }""");
        var addedFrame = await OperateAsync(client, "/configuration/frame-types", """{ "id": "FR" }""");
        var deletedFrame = await OperateAsync(client, "/configuration/frame-types/FR/delete", "{}");
        var missingFrame = await OperateAsync(client, "/configuration/frame-types/FR/delete", "{}");

        Assert.Equal((HttpStatusCode.OK, "saved"), addedSize);
        Assert.Equal((HttpStatusCode.OK, "alreadyRegistered"), sameSize);
        Assert.Equal(HttpStatusCode.BadRequest, blankSize.Status);
        Assert.Equal((HttpStatusCode.OK, "saved"), addedFrame);
        Assert.Equal((HttpStatusCode.OK, "saved"), deletedFrame);
        Assert.Equal((HttpStatusCode.OK, "notFound"), missingFrame);
        Assert.Equal([new WorkSizeId("12インチ")], system.WorkSettings.Sizes());
        Assert.Empty(system.WorkSettings.FrameTypes());
    }

    [Fact]
    public async Task ワークを運ぶキャリアの種類を形ごとに決め空のキャリアと知らない形は頼みの誤りにする()
    {
        await SeedAsync(trafficAgvs: [], dispatchingAgvs: []);
        var system = await StartAsync();
        var client = await ServeSignedInScreenAsync(system);
        client.DefaultRequestHeaders.Add("X-FlowHub-CSRF", await FormToken("/identity/user/session"));

        var framed = await OperateAsync(client, "/configuration/work-carriers/framed", """{ "carrier": "frame-carrier" }""");
        var blank = await OperateAsync(client, "/configuration/work-carriers/bare", """{ "carrier": " " }""");
        var unknownForm = await OperateAsync(client, "/configuration/work-carriers/boxed", """{ "carrier": "x" }""");
        var screen = await OperateAsync(client, "/configuration/work-designation-source", """{ "source": "screen" }""");
        var badSource = await OperateAsync(client, "/configuration/work-designation-source", """{ "source": "robot" }""");

        Assert.Equal((HttpStatusCode.OK, "saved"), framed);
        Assert.Equal(HttpStatusCode.BadRequest, blank.Status);
        Assert.Equal(HttpStatusCode.BadRequest, unknownForm.Status);
        Assert.Equal((HttpStatusCode.OK, "saved"), screen);
        Assert.Equal(HttpStatusCode.BadRequest, badSource.Status);
        Assert.Equal(DesignationSource.Screen, system.WorkSettings.DesignationSource());
        Assert.Equal(WorkCarrier.Of(new CarrierTypeId("frame-carrier")), system.WorkSettings.CarrierFor(WorkForm.Framed));
        Assert.Equal(WorkCarrier.NotSet, system.WorkSettings.CarrierFor(WorkForm.Bare));
        Assert.Contains(new CarrierTypeId("frame-carrier"), FlowHubSystem.CarrierTypes(system.Consumables, system.WorkSettings)); // AGV に付けるキャリアの種類の候補に入る
    }

    [Fact]
    public async Task 上位とつながないインテグレーテッドでは入庫の指定をするもとを上位にするのを断り画面には選べないと送る()
    {
        await SeedAsync(trafficAgvs: [], dispatchingAgvs: []);
        var system = await StartAsync();
        var client = await ServeSignedInScreenAsync(system);
        client.DefaultRequestHeaders.Add("X-FlowHub-CSRF", await FormToken("/identity/user/session"));

        var upstream = await OperateAsync(client, "/configuration/work-designation-source", """{ "source": "upstream" }""");

        Assert.Equal((HttpStatusCode.OK, "noHostLink"), upstream); // 何も変えていない
        Assert.Equal(DesignationSource.Screen, system.WorkSettings.DesignationSource());
        Assert.Equal("noHostLink", ConfigurationSnapshot.From(1, system.ReadScreenConfiguration()).UpstreamDesignation);
    }

    [Fact]
    public async Task 装置のワークの設定を決め変え外し決めた装置は装置のタブから消せない()
    {
        await SeedAsync(trafficAgvs: [], dispatchingAgvs: []);
        await SeedConsumablesAsync();
        var system = await StartAsync();
        var client = await ServeSignedInScreenAsync(system);
        client.DefaultRequestHeaders.Add("X-FlowHub-CSRF", await FormToken("/identity/user/session"));

        var added = await OperateAsync(client, "/configuration/device-work-settings", """{ "serialNumber": "AA0001", "input": "bare", "output": "framed", "capacity": 2 }""");
        var again = await OperateAsync(client, "/configuration/device-work-settings", """{ "serialNumber": "AA0001", "input": "bare", "output": "framed", "capacity": 2 }""");
        var unknownDevice = await OperateAsync(client, "/configuration/device-work-settings", """{ "serialNumber": "ZZ0009", "input": "bare", "output": "bare", "capacity": 1 }""");
        var badCapacity = await OperateAsync(client, "/configuration/device-work-settings", """{ "serialNumber": "AA0001", "input": "bare", "output": "bare", "capacity": 0 }""");
        var badForm = await OperateAsync(client, "/configuration/device-work-settings/AA0001/edit", """{ "input": "box", "output": "bare", "capacity": 1 }""");
        var edited = await OperateAsync(client, "/configuration/device-work-settings/AA0001/edit", """{ "input": "framed", "output": "framed", "capacity": 3 }""");
        var deleteDevice = await OperateAsync(client, "/configuration/devices/AA0001/delete", "{}");
        var editedSetting = system.WorkSettings.DeviceSettings().Single();
        var removed = await OperateAsync(client, "/configuration/device-work-settings/AA0001/delete", "{}");

        Assert.Equal((HttpStatusCode.OK, "saved"), added);
        Assert.Equal((HttpStatusCode.OK, "alreadyRegistered"), again);
        Assert.Equal((HttpStatusCode.OK, "notFound"), unknownDevice);
        Assert.Equal(HttpStatusCode.BadRequest, badCapacity.Status);
        Assert.Equal(HttpStatusCode.BadRequest, badForm.Status);
        Assert.Equal((HttpStatusCode.OK, "saved"), edited);
        Assert.Equal((HttpStatusCode.OK, "inUse"), deleteDevice);
        Assert.Equal(new DeviceWorkSetting(new DeviceSerialNumber("AA0001"), WorkForm.Framed, WorkForm.Framed, 3), editedSetting);
        Assert.Equal((HttpStatusCode.OK, "saved"), removed);
        Assert.Empty(system.WorkSettings.DeviceSettings());
    }

    [Fact]
    public async Task ローダーを加え変え消しほかと重なるパネルや形の誤りは断る()
    {
        await SeedAsync(trafficAgvs: [], dispatchingAgvs: []);
        var system = await StartAsync();
        var client = await ServeSignedInScreenAsync(system);
        client.DefaultRequestHeaders.Add("X-FlowHub-CSRF", await FormToken("/identity/user/session"));

        var added = await OperateAsync(client, "/configuration/loaders", """{ "serialNumber": "LD0001", "panel": "S", "input": "bare", "output": "framed", "capacity": 2 }""");
        var overlap = await OperateAsync(client, "/configuration/loaders", """{ "serialNumber": "LD0002", "panel": "S", "input": "bare", "output": "framed", "capacity": 2 }""");
        var badForm = await OperateAsync(client, "/configuration/loaders", """{ "serialNumber": "LD0003", "panel": "D", "input": "box", "output": "framed", "capacity": 2 }""");
        var edited = await OperateAsync(client, "/configuration/loaders/LD0001/edit", """{ "panel": "D", "input": "framed", "output": "framed", "capacity": 4 }""");
        var editedEntry = Assert.Single(system.WorkSettings.Loaders());
        var renamed = await OperateAsync(client, "/configuration/loaders/LD0001/edit", """{ "panel": "D", "kind": "搬入口", "input": "framed", "output": "framed", "capacity": 4 }""");
        var renamedKind = Assert.Single(system.WorkSettings.Loaders()).Registration.Kind;
        var kindRequired = await OperateAsync(client, "/configuration/loaders", """{ "serialNumber": "1号口", "panel": "S", "input": "bare", "output": "framed", "capacity": 2 }""");
        var deleted = await OperateAsync(client, "/configuration/loaders/LD0001/delete", "{}");

        Assert.Equal((HttpStatusCode.OK, "saved"), added);
        Assert.Equal((HttpStatusCode.OK, "panelUnavailable"), overlap);
        Assert.Equal(HttpStatusCode.BadRequest, badForm.Status);
        Assert.Equal((HttpStatusCode.OK, "saved"), edited);
        Assert.Equal((HttpStatusCode.OK, "saved"), renamed);
        Assert.Equal(new LoaderKind("搬入口"), renamedKind);
        Assert.Equal((HttpStatusCode.OK, "kindRequired"), kindRequired); // 形が違うシリアルナンバーは、種類を必ず入れてもらう
        Assert.Equal(new LoaderRegistration(new LoaderSerialNumber("LD0001"), D, new LoaderKind("LD")), editedEntry.Registration);
        Assert.Equal(new LoaderWorkSetting(WorkForm.Framed, WorkForm.Framed, 4), Assert.IsType<LoaderConfigured>(editedEntry.Setting).Setting);
        Assert.Equal((HttpStatusCode.OK, "saved"), deleted);
        Assert.Empty(system.WorkSettings.Loaders());
    }

    [Fact]
    public async Task ローダーとの搬送がまだ終わっていないあいだは受け渡しパネルを変えられない()
    {
        await SeedAsync(trafficAgvs: [], dispatchingAgvs: []);
        var system = await StartAsync();
        var client = await ServeSignedInScreenAsync(system);
        client.DefaultRequestHeaders.Add("X-FlowHub-CSRF", await FormToken("/identity/user/session"));
        Assert.Equal((HttpStatusCode.OK, "saved"), await OperateAsync(client, "/configuration/loaders", """{ "serialNumber": "LD0001", "panel": "S", "input": "bare", "output": "framed", "capacity": 2 }"""));
        var transport = await system.Dispatching.RequestTransportAsync(
            new TransportOrder("test", ["C-1"], S, "loader:LD0001", D, "device-1", CarrierX, TransportPriority.Unranked, DateTimeOffset.MaxValue), Token);

        var refused = await OperateAsync(client, "/configuration/loaders/LD0001/edit", """{ "panel": "D", "input": "bare", "output": "framed", "capacity": 2 }""");
        var otherItems = await OperateAsync(client, "/configuration/loaders/LD0001/edit", """{ "panel": "S", "input": "bare", "output": "framed", "capacity": 3 }""");
        Assert.Equal(TransportCancelResult.Canceled, await system.Dispatching.CancelAsync(transport, TransportCancelScope.BeforeAssignment, Token));
        var afterCanceled = await OperateAsync(client, "/configuration/loaders/LD0001/edit", """{ "panel": "D", "input": "bare", "output": "framed", "capacity": 3 }""");

        Assert.Equal((HttpStatusCode.OK, "transferInProgress"), refused);
        Assert.Equal((HttpStatusCode.OK, "saved"), otherItems); // 受け渡しパネルを変えなければ、ほかの項目は変えられる
        Assert.Equal((HttpStatusCode.OK, "saved"), afterCanceled);
        Assert.Equal(new LoaderRegistration(new LoaderSerialNumber("LD0001"), D, new LoaderKind("LD")), Assert.Single(system.WorkSettings.Loaders()).Registration);
    }

    [Fact]
    public async Task レシピを加え直し消し合わないところは工程と装置を返して断る()
    {
        await SeedAsync(trafficAgvs: [], dispatchingAgvs: []);
        await SeedConsumablesAsync();
        var system = await StartAsync();
        var client = await ServeSignedInScreenAsync(system);
        client.DefaultRequestHeaders.Add("X-FlowHub-CSRF", await FormToken("/identity/user/session"));
        await OperateAsync(client, "/configuration/device-work-settings", """{ "serialNumber": "AA0001", "input": "bare", "output": "framed", "capacity": 1 }""");

        var added = await OperateAsync(client, "/configuration/recipes", """{ "id": "R1", "steps": [[{ "serialNumber": "AA0001", "deviceData": "cut-12" }]] }""");
        var edited = await OperateAsync(client, "/configuration/recipes/R1/edit", """{ "steps": [[{ "serialNumber": "AA0001", "deviceData": "cut-8" }]] }""");
        using var invalidRequest = new HttpRequestMessage(HttpMethod.Post, new Uri("/configuration/recipes", UriKind.Relative))
        {
            Content = new StringContent("""{ "id": "R2", "steps": [[{ "serialNumber": "AA0001", "deviceData": "a" }], [{ "serialNumber": "AA0001", "deviceData": "b" }]] }""", System.Text.Encoding.UTF8, "application/json"),
        };
        invalidRequest.Headers.Add(SettingsRevisions.Header, RevisionFor("/configuration/recipes"));
        using var invalid = await client.SendAsync(invalidRequest, Token);
        using var invalidBody = JsonDocument.Parse(await invalid.Content.ReadAsStringAsync(Token));
        var emptySteps = await OperateAsync(client, "/configuration/recipes", """{ "id": "R3", "steps": [] }""");
        var removeSetting = await OperateAsync(client, "/configuration/device-work-settings/AA0001/delete", "{}");
        var deleted = await OperateAsync(client, "/configuration/recipes/R1/delete", "{}");

        Assert.Equal((HttpStatusCode.OK, "saved"), added);
        Assert.Equal((HttpStatusCode.OK, "saved"), edited);
        Assert.Equal("recipeInvalid", invalidBody.RootElement.GetProperty("result").GetString());
        var problem = Assert.Single(invalidBody.RootElement.GetProperty("problems").EnumerateArray());
        Assert.Equal(("formsDisconnected", 2, "AA0001", "AA0001"), (problem.GetProperty("kind").GetString(), problem.GetProperty("step").GetInt32(), problem.GetProperty("serialNumber").GetString(), problem.GetProperty("to").GetString()));
        Assert.Equal(HttpStatusCode.BadRequest, emptySteps.Status);
        Assert.Equal((HttpStatusCode.OK, "inUse"), removeSetting);
        Assert.Equal((HttpStatusCode.OK, "saved"), deleted);
        Assert.Empty(system.WorkSettings.Recipes());
    }

    [Fact]
    public async Task ワークを使うローダーと装置は消さず形を変えずワークの設定を外さずわけを返す()
    {
        await SeedAsync(trafficAgvs: [], dispatchingAgvs: []);
        await SeedConsumablesAsync();
        var system = await StartAsync();
        var client = await ServeSignedInScreenAsync(system);
        client.DefaultRequestHeaders.Add("X-FlowHub-CSRF", await FormToken("/identity/user/session"));
        await OperateAsync(client, "/configuration/device-work-settings", """{ "serialNumber": "AA0001", "input": "bare", "output": "framed", "capacity": 1 }""");
        await OperateAsync(client, "/configuration/recipes", """{ "id": "R1", "steps": [[{ "serialNumber": "AA0001", "deviceData": "cut" }]] }""");
        await OperateAsync(client, "/configuration/work-sizes", """{ "id": "12インチ" }""");
        await system.WorkSettings.AddLoaderAsync(new LoaderRegistration(new LoaderSerialNumber("LD0001"), new PanelId("Z"), new LoaderKind("LD")), new LoaderWorkSetting(WorkForm.Bare, WorkForm.Framed, 2), new HashSet<PanelId> { new("Z") }, Token);
        await system.WorkLedger.ReportEnteredAsync(new LoaderSerialNumber("LD0001"), ReadWorkId.Of(new WorkId("W-1")), Token);
        await OperateAsync(client, "/works/W-1/designate", """{ "recipe": "R1", "size": "12インチ" }""");
        var recipeDeleted = await OperateAsync(client, "/configuration/recipes/R1/delete", "{}"); // ワークは、写したレシピで AA0001 へ行く予定

        var deleteLoader = await OperateAsync(client, "/configuration/loaders/LD0001/delete", "{}");
        var editLoader = await OperateAsync(client, "/configuration/loaders/LD0001/edit", """{ "panel": "Z", "input": "framed", "output": "framed", "capacity": 2 }""");
        var deleteSetting = await OperateAsync(client, "/configuration/device-work-settings/AA0001/delete", "{}");
        var editSetting = await OperateAsync(client, "/configuration/device-work-settings/AA0001/edit", """{ "input": "framed", "output": "framed", "capacity": 1 }""");
        var editCapacity = await OperateAsync(client, "/configuration/device-work-settings/AA0001/edit", """{ "input": "bare", "output": "framed", "capacity": 2 }""");

        Assert.Equal((HttpStatusCode.OK, "saved"), recipeDeleted);
        Assert.Equal((HttpStatusCode.OK, "usedByWorks"), deleteLoader);
        Assert.Equal((HttpStatusCode.OK, "usedByWorks"), editLoader);
        Assert.Equal((HttpStatusCode.OK, "usedByWorks"), deleteSetting);
        Assert.Equal((HttpStatusCode.OK, "usedByWorks"), editSetting);
        Assert.Equal((HttpStatusCode.OK, "saved"), editCapacity);
        Assert.Single(system.WorkSettings.Loaders());
    }

    [Fact]
    public async Task 入庫したワークに指定し優先度を変え仮のIDを直して取り除ける()
    {
        await SeedAsync(trafficAgvs: [], dispatchingAgvs: []);
        await SeedConsumablesAsync();
        var system = await StartAsync();
        var client = await ServeSignedInScreenAsync(system);
        client.DefaultRequestHeaders.Add("X-FlowHub-CSRF", await FormToken("/identity/user/session"));
        await OperateAsync(client, "/configuration/device-work-settings", """{ "serialNumber": "AA0001", "input": "bare", "output": "framed", "capacity": 1 }""");
        await OperateAsync(client, "/configuration/recipes", """{ "id": "R1", "steps": [[{ "serialNumber": "AA0001", "deviceData": "cut" }]] }""");
        await OperateAsync(client, "/configuration/work-sizes", """{ "id": "12インチ" }""");
        await system.WorkSettings.AddLoaderAsync(new LoaderRegistration(new LoaderSerialNumber("LD0001"), new PanelId("Z"), new LoaderKind("LD")), new LoaderWorkSetting(WorkForm.Bare, WorkForm.Framed, 2), new HashSet<PanelId> { new("Z") }, Token);
        await system.WorkLedger.ReportEnteredAsync(new LoaderSerialNumber("LD0001"), ReadWorkId.Unreadable, Token);

        var designated = await OperateAsync(client, "/works/TMP-000001/designate", """{ "recipe": "R1", "size": "12インチ", "priority": 2 }""");
        var again = await OperateAsync(client, "/works/TMP-000001/designate", """{ "recipe": "R1", "size": "12インチ" }""");
        var badPriority = await OperateAsync(client, "/works/TMP-000001/priority", """{ "priority": 0 }""");
        var unranked = await OperateAsync(client, "/works/TMP-000001/priority", "{}");
        var renamed = await OperateAsync(client, "/works/TMP-000001/rename", """{ "id": "W-1" }""");
        var notTemporary = await OperateAsync(client, "/works/W-1/rename", """{ "id": "W-2" }""");
        var record = Assert.Single(system.WorkLedger.Works());
        var notAbnormal = await OperateAsync(client, "/works/W-1/location", """{ "kind": "loader", "serialNumber": "LD0001", "completedSteps": 0 }""");
        var badLocation = await OperateAsync(client, "/works/W-1/location", """{ "kind": "device", "serialNumber": "AA0001", "phase": "needsCheck", "completedSteps": 0 }""");
        var notNeedsCheck = await OperateAsync(client, "/works/W-1/retry-processing", "{}");
        var removed = await OperateAsync(client, "/works/W-1/remove", "{}");
        var missing = await OperateAsync(client, "/works/W-1/remove", "{}");

        Assert.Equal((HttpStatusCode.OK, "designated"), designated);
        Assert.Equal((HttpStatusCode.OK, "alreadyDesignated"), again);
        Assert.Equal(HttpStatusCode.BadRequest, badPriority.Status);
        Assert.Equal((HttpStatusCode.OK, "saved"), unranked);
        Assert.Equal((HttpStatusCode.OK, "saved"), renamed);
        Assert.Equal((HttpStatusCode.OK, "notTemporary"), notTemporary);
        Assert.Equal((new WorkId("W-1"), WorkPriority.None), (record.Id, Assert.IsType<WorkDesignated>(record.Stage).Priority));
        Assert.Equal((HttpStatusCode.OK, "notAbnormal"), notAbnormal);
        Assert.Equal(HttpStatusCode.BadRequest, badLocation.Status);
        Assert.Equal((HttpStatusCode.OK, "notNeedsCheck"), notNeedsCheck);
        Assert.Equal((HttpStatusCode.OK, "saved"), removed);
        Assert.Equal((HttpStatusCode.OK, "notFound"), missing);
    }

    // ---- 2人が同時に設定を保存したとき（docs/domain/system.md「設定を2人が同時に保存したとき」） ----

    /// <summary>読んだときの版（省けば添えない）を添えて、設定を保存する。</summary>
    private static async Task<(HttpStatusCode Status, string? Result)> SaveWithRevisionAsync(HttpClient client, string path, string body, string? revision)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(path, UriKind.Relative)) { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") };
        if (revision is not null)
        {
            request.Headers.Add(SettingsRevisions.Header, revision);
        }

        using var response = await client.SendAsync(request, Token);
        var text = await response.Content.ReadAsStringAsync(Token);
        return (response.StatusCode, (string?)JsonNode.Parse(text)!["result"]);
    }

    [Fact]
    public async Task 読んだあとにほかの人が同じタブを保存していたらあとから保存したほうを断り何も変えない()
    {
        await SeedAsync(trafficAgvs: [], dispatchingAgvs: []);
        var system = await StartAsync();
        var client = await ServeSignedInScreenAsync(system);
        client.DefaultRequestHeaders.Add("X-FlowHub-CSRF", await FormToken("/identity/user/session"));
        var sizesRead = RevisionFor("/configuration/work-sizes");
        var framesRead = RevisionFor("/configuration/frame-types");

        // ほかの人が、先にサイズのタブを保存した
        Assert.Equal((HttpStatusCode.OK, "saved"), await SaveWithRevisionAsync(client, "/configuration/work-sizes", """{ "id": "12インチ" }""", sizesRead));

        Assert.Equal((HttpStatusCode.OK, SettingsRevisions.Stale), await SaveWithRevisionAsync(client, "/configuration/work-sizes/12インチ/delete", "{}", sizesRead));
        Assert.Equal((HttpStatusCode.BadRequest, "invalid"), await SaveWithRevisionAsync(client, "/configuration/work-sizes/12インチ/delete", "{}", revision: null));
        Assert.Equal([new WorkSizeId("12インチ")], system.WorkSettings.Sizes()); // 消していない
        Assert.Equal((HttpStatusCode.OK, "saved"), await SaveWithRevisionAsync(client, "/configuration/frame-types", """{ "id": "FR" }""", framesRead)); // ほかのタブは断らない
        Assert.Equal(system.SettingsRevisions.Current("workSize"), system.ReadScreenConfiguration().Revisions.Tokens["workSize"]); // 画面へ送る版も進んでいる
        Assert.Contains(_logs.Entries, e => e.Message.Contains("ほかの人", StringComparison.Ordinal) && e.Message.Contains("workSize", StringComparison.Ordinal)); // 断ったことはログにも残す
        Assert.Contains(_logs.Entries, e => e.Message.Contains("版を添えていない", StringComparison.Ordinal));
    }
}
