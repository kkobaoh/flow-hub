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
using static FlowHub.Api.Tests.TestWait;

namespace FlowHub.Api.Tests;

/// <summary>
/// 組み立てのテスト。AGV の種類と AGV の登録（AGV と AGV の種類の登録の画面から）。DB は一時フォルダーの SQLite。
/// </summary>
public sealed class FlowHubSystemAgvRegistrationTests : FlowHubSystemTestBase
{
    // ---- AGV の種類（AGV と AGV の種類の登録の画面から） ----

    [Fact]
    public async Task AGVの種類を加え変え消し変えた値は動いているAGVに効く()
    {
        await SeedAsync(trafficAgvs: [Agv1], dispatchingAgvs: [Agv1]); // 種類 small を AG0001 が使う
        var system = await StartAsync();
        var client = await ServeSignedInScreenAsync(system);
        using var anonymous = new HttpClient { BaseAddress = client.BaseAddress };
        const string addType = """{"id":"large","name":"大きい","forward":800,"backward":400,"rotation":90,"special":false}""";
        Assert.Equal(HttpStatusCode.Unauthorized, (await OperateAsync(anonymous, "/agv-types", addType)).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await OperateAsync(client, "/agv-types", addType)).Status);
        client.DefaultRequestHeaders.Add("X-FlowHub-CSRF", await FormToken("/identity/user/session"));

        var added = await OperateAsync(client, "/agv-types", """{ "id": "large", "name": "大きい", "forward": 800, "backward": 400, "rotation": 90, "chargeAt": null, "resumeAt": null, "special": false }""");
        var sameId = await OperateAsync(client, "/agv-types", """{ "id": "large", "name": "別", "forward": 800, "backward": 400, "rotation": 90, "special": false }""");
        var sameName = await OperateAsync(client, "/agv-types", """{ "id": "huge", "name": "大きい", "forward": 800, "backward": 400, "rotation": 90, "special": false }""");
        var badId = await OperateAsync(client, "/agv-types", """{ "id": "大", "name": "とても大きい", "forward": 800, "backward": 400, "rotation": 90, "special": false }""");
        var edited = await OperateAsync(client, "/agv-types/small/edit", """{ "name": "小さい", "forward": 600, "backward": 300, "rotation": 45, "chargeAt": 30, "resumeAt": 90, "special": true }""");
        var inUse = await OperateAsync(client, "/agv-types/small/delete", "{}");
        var deleted = await OperateAsync(client, "/agv-types/large/delete", "{}");

        Assert.Equal((HttpStatusCode.OK, "saved"), added);
        Assert.Equal((HttpStatusCode.OK, "idTaken"), sameId);
        Assert.Equal((HttpStatusCode.OK, "nameTaken"), sameName);
        Assert.Equal(HttpStatusCode.BadRequest, badId.Status);
        Assert.Equal((HttpStatusCode.OK, "saved"), edited);
        Assert.Equal((HttpStatusCode.OK, "inUse"), inUse);
        Assert.Equal((HttpStatusCode.OK, "deleted"), deleted);
        Assert.True(system.Traffic.GetAgv(Agv1).CanTravelSpecialTransfer); // 動いている AGV に効いた
        Assert.Equal([new AgvTypeView("small", "小さい", 600, 300, 45, 30, 90, true)], system.Fleet.Current.Types);
    }

    // ---- AGV の登録（AGV と AGV の種類の登録の画面から） ----

    [Fact]
    public async Task AGVを加え変え消す()
    {
        await SeedAsync(trafficAgvs: [], dispatchingAgvs: []); // 種類 small
        await SeedConsumablesAsync(); // キャリアの種類 X
        var system = await StartAsync();
        var client = await ServeSignedInScreenAsync(system);
        const string registration = """{ "serialNumber": "AG0005", "type": "small", "carrier": "X" }""";
        using var anonymous = new HttpClient { BaseAddress = client.BaseAddress };
        Assert.Equal(HttpStatusCode.Unauthorized, (await OperateAsync(anonymous, "/agv-registrations", registration)).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await OperateAsync(client, "/agv-registrations", registration)).Status);
        client.DefaultRequestHeaders.Add("X-FlowHub-CSRF", await FormToken("/identity/user/session"));
        await OperateAsync(client, "/agv-types", """{ "id": "large", "name": "大きい", "forward": 800, "backward": 400, "rotation": 90, "special": true }""");

        var added = await OperateAsync(client, "/agv-registrations", """{ "serialNumber": "AG0005", "type": "small", "carrier": "X" }""");
        var again = await OperateAsync(client, "/agv-registrations", """{ "serialNumber": "AG0005", "type": "small", "carrier": "X" }""");
        var unknownCarrier = await OperateAsync(client, "/agv-registrations", """{ "serialNumber": "AG0006", "type": "small", "carrier": "Q" }""");
        Assert.Equal(ControlStatus.Detached, system.Traffic.GetAgv(new AgvSerialNumber("AG0005")).Control); // 加えた AGV は切り離しから
        var changed = await OperateAsync(client, "/agv-registrations/AG0005/edit", """{ "type": "large", "carrier": "X" }""");
        Assert.True(system.Traffic.GetAgv(new AgvSerialNumber("AG0005")).CanTravelSpecialTransfer); // 変えた種類が、動かす AGV に効いた
        Assert.Equal(new AgvRegistrationView("AG0005", "large", "X", "both"), RegistrationOf(system, "AG0005"));
        var deleted = await OperateAsync(client, "/agv-registrations/AG0005/delete", "{}");

        Assert.Equal((HttpStatusCode.OK, "saved"), added);
        Assert.Equal((HttpStatusCode.OK, "idTaken"), again);
        Assert.Equal(HttpStatusCode.BadRequest, unknownCarrier.Status);
        Assert.Equal((HttpStatusCode.OK, "saved"), changed);
        Assert.Equal((HttpStatusCode.OK, "deleted"), deleted);
        Assert.Null(RegistrationOf(system, "AG0005"));
        Assert.DoesNotContain(system.Traffic.ListAgvs(), a => a.Id.Value == "AG0005");
    }

    [Fact]
    public async Task 初めてGETしてきたAGVを自動で登録して知らせ種類とキャリアの種類を入れたら動かすAGVになる()
    {
        await SeedAsync(trafficAgvs: [], dispatchingAgvs: []);
        await SeedConsumablesAsync();
        var system = await StartAsync();
        var client = await ServeSignedInScreenAsync(system);
        client.DefaultRequestHeaders.Add("X-FlowHub-CSRF", await FormToken("/identity/user/session"));
        using var agv = new HttpClient { BaseAddress = client.BaseAddress };
        Assert.Empty(await CommandsAsync(agv, -1, "AG0009"));
        // 知らせは、リクエストのあとの後始末で届く（応答が返ってから届くことがある）
        Assert.True(await EventuallyAsync(() => RegistrationOf(system, "AG0009") is not null));
        Assert.Equal(new AgvRegistrationView("AG0009", null, null, "unconfigured"), RegistrationOf(system, "AG0009"));
        Assert.Contains(system.Notices.Recent, n => n.Title.Japanese == "AGV を登録しました" && n.Detail.Japanese.Contains("AG0009", StringComparison.Ordinal));

        var configured = await OperateAsync(client, "/agv-registrations/AG0009/edit", """{ "type": "small", "carrier": "X" }""");

        Assert.Equal((HttpStatusCode.OK, "saved"), configured);
        Assert.Equal(new AgvRegistrationView("AG0009", "small", "X", "both"), RegistrationOf(system, "AG0009"));
        Assert.Equal(ControlStatus.Detached, system.Traffic.GetAgv(new AgvSerialNumber("AG0009")).Control);
    }

    [Fact]
    public async Task 登録が食い違っているAGVを足りない側に登録してそろえる()
    {
        await SeedAsync(trafficAgvs: [Agv1], dispatchingAgvs: [Agv2]); // AG0001 は走行だけ、AG0002 は配車だけ
        await SeedConsumablesAsync();
        var system = await StartAsync();
        var client = await ServeSignedInScreenAsync(system);
        client.DefaultRequestHeaders.Add("X-FlowHub-CSRF", await FormToken("/identity/user/session"));

        var trafficOnly = await OperateAsync(client, "/agv-registrations/AG0001/align", """{ "carrier": "X" }""");
        var dispatchOnly = await OperateAsync(client, "/agv-registrations/AG0002/align", """{ "type": "small" }""");

        Assert.Equal((HttpStatusCode.OK, "saved"), trafficOnly);
        Assert.Equal((HttpStatusCode.OK, "saved"), dispatchOnly);
        Assert.Equal("both", RegistrationOf(system, "AG0001")!.Registration);
        Assert.Equal("both", RegistrationOf(system, "AG0002")!.Registration);
        Assert.Equal(ControlStatus.Detached, system.Traffic.GetAgv(Agv1).Control); // そろえた AGV は切り離しから
        Assert.Equal(ControlStatus.Detached, system.Traffic.GetAgv(Agv2).Control);
    }

    [Fact]
    public async Task AGVの種類を片方のDBに書けなかったら先に書いた方を元に戻す()
    {
        await SeedAsync(trafficAgvs: [], dispatchingAgvs: []);
        var options = Database;
        var dispatching = await DispatchingDatabase.OpenAsync(b => Databases.Configure(b, options, DispatchingDatabase.Schema), (c, t) => Databases.InitializeAsync(c, options, t), Token);
        await dispatching.AddAgvTypeAsync("ghost", ChargePercent.Default, ChargePercent.Default, Token); // 配車の側にだけ、同じ ID の種類がある
        var system = await StartAsync();
        var client = await ServeSignedInScreenAsync(system);
        client.DefaultRequestHeaders.Add("X-FlowHub-CSRF", await FormToken("/identity/user/session"));

        var result = await OperateAsync(client, "/agv-types", """{ "id": "ghost", "name": "幽霊", "forward": 800, "backward": 400, "rotation": 90, "special": false }""");

        Assert.Equal((HttpStatusCode.OK, "failed"), result);
        var trafficStore = await TrafficDatabase.OpenAsync(b => Databases.Configure(b, options, TrafficDatabase.Schema), (c, t) => Databases.InitializeAsync(c, options, t), Token);
        Assert.DoesNotContain(await trafficStore.LoadAgvTypesAsync(Token), t => t.Id == "ghost");
    }
}
