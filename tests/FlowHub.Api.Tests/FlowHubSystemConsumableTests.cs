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
/// 組み立てのテスト。消耗品の操作（装置とストッカー、ステーションの在庫の画面から）。DB は一時フォルダーの SQLite。
/// </summary>
public sealed class FlowHubSystemConsumableTests : FlowHubSystemTestBase
{
    // ---- 消耗品の操作（装置とストッカー、ステーションの在庫の画面から） ----

    [Fact]
    public async Task ストッカーの設定を保存しスロットの数を超える設定は断る()
    {
        await SeedAsync(trafficAgvs: [], dispatchingAgvs: []);
        await SeedConsumablesAsync();
        var system = await StartAsync();
        var client = await ServeSignedInScreenAsync(system);
        const string path = "/devices/AA0001/stocker-setting";
        const string clear = """{"counts":[]}""";
        using var anonymous = new HttpClient { BaseAddress = client.BaseAddress };
        Assert.Equal(HttpStatusCode.Unauthorized, (await OperateAsync(anonymous, path, clear)).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await OperateAsync(client, path, clear)).Status);
        client.DefaultRequestHeaders.Add("X-FlowHub-CSRF", await FormToken("/identity/user/session"));

        var saved = await OperateAsync(client, "/devices/AA0001/stocker-setting", """{ "counts": [{ "variety": "DR-5", "count": 2 }] }""");
        var exceeds = await OperateAsync(client, "/devices/AA0001/stocker-setting", """{ "counts": [{ "variety": "DR-5", "count": 2 }, { "variety": "DR-6", "count": 1 }] }""");
        var unknownVariety = await OperateAsync(client, "/devices/AA0001/stocker-setting", """{ "counts": [{ "variety": "DR-9", "count": 1 }] }""");
        var negative = await OperateAsync(client, "/devices/AA0001/stocker-setting", """{ "counts": [{ "variety": "DR-5", "count": -1 }] }""");
        var unknownDevice = await OperateAsync(client, "/devices/JJ0001/stocker-setting", """{ "counts": [] }""");

        Assert.Equal((HttpStatusCode.OK, "saved"), saved);
        Assert.Equal((HttpStatusCode.OK, "exceedsSlots"), exceeds);
        Assert.Equal(HttpStatusCode.BadRequest, unknownVariety.Status);
        Assert.Equal(HttpStatusCode.BadRequest, negative.Status);
        Assert.Equal((HttpStatusCode.OK, "notFound"), unknownDevice);
        Assert.Equal([new StockerLine(new VarietyId("DR-5"), 2, 0)], system.Consumables.ReadStatuses().Devices.Single().Stocker);
    }

    [Fact]
    public async Task ストッカーの設定で装置ごとの優先度を保存し1未満は断る()
    {
        await SeedAsync(trafficAgvs: [], dispatchingAgvs: []);
        await SeedConsumablesAsync();
        var system = await StartAsync();
        var client = await ServeSignedInScreenAsync(system);
        client.DefaultRequestHeaders.Add("X-FlowHub-CSRF", await FormToken("/identity/user/session"));
        const string path = "/devices/AA0001/stocker-setting";

        var saved = await OperateAsync(client, path, """{ "counts": [{ "variety": "DR-5", "count": 1, "priority": 2 }, { "variety": "DR-6", "count": 1 }] }""");
        var zero = await OperateAsync(client, path, """{ "counts": [{ "variety": "DR-5", "count": 1, "priority": 0 }] }""");

        Assert.Equal((HttpStatusCode.OK, "saved"), saved);
        Assert.Equal(HttpStatusCode.BadRequest, zero.Status);
        Assert.Equal(
            [new StockerLine(new VarietyId("DR-5"), 1, 0) { Priority = DevicePriority.Rank(2) }, new StockerLine(new VarietyId("DR-6"), 1, 0)],
            system.Consumables.ReadStatuses().Devices.Single().Stocker);
    }

    [Fact]
    public async Task 装置にプレートの置き場所を足し置き場所ごとの設定を保存し合わない設定は断る()
    {
        await SeedAsync(trafficAgvs: [], dispatchingAgvs: []);
        await SeedConsumablesAsync();
        var system = await StartAsync();
        var client = await ServeSignedInScreenAsync(system);
        client.DefaultRequestHeaders.Add("X-FlowHub-CSRF", await FormToken("/identity/user/session"));
        await system.Consumables.AddPlateTypeAsync(new PlateTypeSettings(new PlateTypeId("PL"), 3), Token);
        await system.Consumables.UpdateKindAsync(new ConsumableKindSettings(ConsumableKind.DicingBlade, new ProcessTypeId("P"), new PlateCarriage(new PlateTypeId("PL"))), Token);
        await system.Consumables.AddVarietyAsync(new VarietyId("CU-1"), ConsumableKind.DicingBlade, Token);
        const string path = "/devices/AA0001/stocker-setting";

        var device = await OperateAsync(client, "/configuration/devices/AA0001/edit", """{ "panel": "D", "slots": [2], "platePlaces": 2 }""");
        var saved = await OperateAsync(client, path, """{ "counts": [{ "variety": "DR-5", "count": 1 }], "places": [{ "place": 2, "priority": 1, "counts": [{ "variety": "CU-1", "count": 3 }] }] }""");
        var slotsOnly = await OperateAsync(client, path, """{ "counts": [{ "variety": "DR-5", "count": 2 }] }""");
        var exceeds = await OperateAsync(client, path, """{ "counts": [], "places": [{ "place": 1, "counts": [{ "variety": "CU-1", "count": 4 }] }] }""");
        var wrong = await OperateAsync(client, path, """{ "counts": [], "places": [{ "place": 1, "counts": [{ "variety": "DR-5", "count": 1 }] }] }""");
        var noPlace = await OperateAsync(client, path, """{ "counts": [], "places": [{ "place": 3, "counts": [] }] }""");

        Assert.Equal((HttpStatusCode.OK, "saved"), device);
        Assert.Equal((HttpStatusCode.OK, "saved"), saved);
        Assert.Equal((HttpStatusCode.OK, "saved"), slotsOnly);
        Assert.Equal((HttpStatusCode.OK, "exceedsPlateCapacity"), exceeds);
        Assert.Equal((HttpStatusCode.OK, "wrongCarriage"), wrong);
        Assert.Equal((HttpStatusCode.OK, "noSuchPlace"), noPlace);
        Assert.Equal(2, system.Consumables.ReadConfiguration().Devices.Single().PlatePlaces);
        Assert.Equal(
            [new PlatePlaceLine(1, []), new PlatePlaceLine(2, [new PlaceCount(new VarietyId("CU-1"), 3)]) { Priority = DevicePriority.Rank(1) }],
            system.Consumables.ReadStatuses().Devices.Single().PlatePlaces);
    }

    /// <summary>装置 AA0001 に置き場所を2枚にし、置き場所1を「確かめてください」にして DB に入れる。</summary>
    private async Task SeedPlaceToCheckAsync()
    {
        await SeedAsync(trafficAgvs: [], dispatchingAgvs: []);
        await SeedConsumablesAsync();
        var options = Database;
        var devices = await EquipmentDatabase.OpenAsync(b => Databases.Configure(b, options, EquipmentDatabase.Schema), (c, t) => Databases.InitializeAsync(c, options, t), Token);
        var store = await ConsumablesDatabase.OpenAsync(b => Databases.Configure(b, options, ConsumablesDatabase.Schema), (c, t) => Databases.InitializeAsync(c, options, t), devices, Token);
        store.SaveDevice(new DeviceLayout(new DeviceSerialNumber("AA0001"), D, [2], PlatePlaces: 2));
        store.SavePlatePlaceToCheck(new DeviceSerialNumber("AA0001"), 1);
    }

    [Fact]
    public async Task 置き場所の確かめてくださいを解くのは要確認の消耗品の修正のパーミッションがある人だけ()
    {
        await SeedPlaceToCheckAsync();
        var system = await StartAsync();
        var client = await ServeSignedInScreenAsync(system);
        var csrf = await FormToken("/identity/user/session");
        using var added = await Send("/identity/user/users", """{"userId":"viewer-user"}""", csrf);
        added.EnsureSuccessStatusCode();
        var issued = JsonNode.Parse(await added.Content.ReadAsStringAsync(Token))!["temporaryPassword"]!.GetValue<string>();
        using var role = await Send("/identity/user/users/role", """{"userId":"viewer-user","roleId":"viewer"}""", csrf);
        role.EnsureSuccessStatusCode();
        using var logout = await Send("/identity/user/logout", "{}", csrf);
        using var login = await Send("/identity/user/login", new JsonObject { ["userId"] = "viewer-user", ["password"] = issued }.ToJsonString(), await FormToken("/identity/user/form"));
        login.EnsureSuccessStatusCode();
        using var ready = await Send("/identity/user/initial-password", """{"password":"viewer-test-password"}""", await FormToken("/identity/user/session"));
        ready.EnsureSuccessStatusCode();
        var viewerToken = await FormToken("/identity/user/session");
        var logins = _app!.Services.GetRequiredService<IUserLogins>();
        var admin = Assert.IsType<UserLoginResult.Accepted>(
            await logins.LoginAsync("screen", "screen-test-password", TimeProvider.System.GetUtcNow(), 5, TimeSpan.FromMinutes(15), Token));
        const string path = "/devices/AA0001/plate-places/1/resolve-check";

        using var denied = await Send(path, "{}", viewerToken);
        Assert.Equal(SavePermissionsResult.Saved, await logins.SavePermissionsAsync(admin.Session, [new PermissionChange("viewer", "stockUpdate", true)], Token));
        using var otherPermission = await Send(path, "{}", viewerToken);
        Assert.Equal(SavePermissionsResult.Saved, await logins.SavePermissionsAsync(admin.Session, [new PermissionChange("viewer", "consumableCorrect", true)], Token));
        using var allowed = await Send(path, "{}", viewerToken);

        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, otherPermission.StatusCode);
        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        Assert.All(system.Consumables.ReadStatuses().Devices.Single().PlatePlaces, p => Assert.False(p.NeedsCheck));
    }

    [Fact]
    public async Task 置き場所の確かめてくださいを解きもう解いていれば断り装置の様子に出す()
    {
        await SeedPlaceToCheckAsync();
        var system = await StartAsync();
        var client = await ServeSignedInScreenAsync(system);
        const string path = "/devices/AA0001/plate-places/1/resolve-check";
        using var anonymous = new HttpClient { BaseAddress = client.BaseAddress };
        Assert.Equal(HttpStatusCode.Unauthorized, (await OperateAsync(anonymous, path, "{}")).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await OperateAsync(client, path, "{}")).Status); // CSRF トークンがない
        client.DefaultRequestHeaders.Add("X-FlowHub-CSRF", await FormToken("/identity/user/session"));
        var view = EquipmentStatusSnapshot.From(1, system.Consumables.ReadStatuses()).Devices.Single().PlatePlaces;
        Assert.Equal([true, false], view.Select(p => p.NeedsCheck));

        var resolved = await OperateAsync(client, path, "{}");
        var again = await OperateAsync(client, path, "{}");
        var noPlace = await OperateAsync(client, "/devices/AA0001/plate-places/3/resolve-check", "{}");
        var unknownDevice = await OperateAsync(client, "/devices/JJ0001/plate-places/1/resolve-check", "{}");

        Assert.Equal((HttpStatusCode.OK, "resolved"), resolved);
        Assert.Equal((HttpStatusCode.OK, "notNeedingCheck"), again);
        Assert.Equal(HttpStatusCode.BadRequest, noPlace.Status);
        Assert.Equal((HttpStatusCode.OK, "notFound"), unknownDevice);
        Assert.All(system.Consumables.ReadStatuses().Devices.Single().PlatePlaces, p => Assert.False(p.NeedsCheck));
    }

    [Fact]
    public async Task ステーションの消耗品の出庫を頼みステーションにないものは断る()
    {
        await SeedAsync(trafficAgvs: [], dispatchingAgvs: []);
        await SeedConsumablesAsync();
        var system = await StartAsync();
        var client = await ServeSignedInScreenAsync(system);
        client.DefaultRequestHeaders.Add("X-FlowHub-CSRF", await FormToken("/identity/user/session"));
        system.Consumables.RegisterConsumable(new ConsumableId("T-1"), new VarietyId("DR-5"), ConsumableKind.GrinderWheel, ConsumableCondition.New, new AtStation(new StationSerialNumber("ST0001")));
        system.Consumables.RegisterConsumable(new ConsumableId("T-2"), new VarietyId("DR-5"), ConsumableKind.GrinderWheel, ConsumableCondition.New, new InStocker(new DeviceSerialNumber("AA0001"), new SlotRef(1, 1)));

        var requested = await OperateAsync(client, "/consumables/T-1/ship", "{}");
        var notAtStation = await OperateAsync(client, "/consumables/T-2/ship", "{}");
        var unknown = await OperateAsync(client, "/consumables/T-9/ship", "{}");

        Assert.Equal((HttpStatusCode.OK, "requested"), requested);
        Assert.Equal((HttpStatusCode.OK, "notAtStation"), notAtStation);
        Assert.Equal((HttpStatusCode.OK, "notAtStation"), unknown); // 登録されていない ID も、ステーションにないものとして断る
    }

    [Fact]
    public async Task 出庫の頼みを取り消し頼んでいないものは断る()
    {
        await SeedAsync(trafficAgvs: [], dispatchingAgvs: []);
        await SeedConsumablesAsync();
        var system = await StartAsync();
        var client = await ServeSignedInScreenAsync(system);
        client.DefaultRequestHeaders.Add("X-FlowHub-CSRF", await FormToken("/identity/user/session"));
        system.Consumables.RegisterConsumable(new ConsumableId("T-1"), new VarietyId("DR-5"), ConsumableKind.GrinderWheel, ConsumableCondition.New, new AtStation(new StationSerialNumber("ST0001")));
        await OperateAsync(client, "/consumables/T-1/ship", "{}");

        var canceled = await OperateAsync(client, "/consumables/T-1/cancel-shipment", "{}");
        var again = await OperateAsync(client, "/consumables/T-1/cancel-shipment", "{}");
        var unknown = await OperateAsync(client, "/consumables/T-9/cancel-shipment", "{}");
        var history = await GetJsonAsync(client, "/consumables/T-1/history");

        Assert.Equal((HttpStatusCode.OK, "canceled"), canceled);
        Assert.Equal((HttpStatusCode.OK, "notRequested"), again);
        Assert.Equal((HttpStatusCode.OK, "notRequested"), unknown);
        Assert.Equal("shipmentCanceled", (string?)history["entries"]![0]!["kind"]);
    }

    [Fact]
    public async Task 要確認の消耗品を直しもう要確認でなければ断る()
    {
        await SeedAsync(trafficAgvs: [], dispatchingAgvs: []);
        await SeedConsumablesAsync();
        var system = await StartAsync();
        var client = await ServeSignedInScreenAsync(system);
        client.DefaultRequestHeaders.Add("X-FlowHub-CSRF", await FormToken("/identity/user/session"));
        await system.Consumables.ReportReadAtStationAsync(new StationSerialNumber("ST0001"), new ConsumableId("X-1"), Token); // 登録されていない ID は要確認

        var corrected = await OperateAsync(client, "/consumables/X-1/correct", """{ "variety": "DR-5", "condition": "used" }""");
        var again = await OperateAsync(client, "/consumables/X-1/correct", """{ "variety": "DR-5", "condition": "new" }""");
        var unknownVariety = await OperateAsync(client, "/consumables/X-1/correct", """{ "variety": "DR-9", "condition": "new" }""");
        var unknownCondition = await OperateAsync(client, "/consumables/X-1/correct", """{ "variety": "DR-5", "condition": "broken" }""");

        Assert.Equal((HttpStatusCode.OK, "corrected"), corrected);
        Assert.Equal((HttpStatusCode.OK, "notNeedingCheck"), again);
        Assert.Equal(HttpStatusCode.BadRequest, unknownVariety.Status);
        Assert.Equal(HttpStatusCode.BadRequest, unknownCondition.Status);
        Assert.Equal(ConsumableCondition.Used, system.Consumables.GetConsumable(new ConsumableId("X-1")).Condition);
    }

    [Fact]
    public async Task 補充を頼んでまだ入っていない数を0に戻し待っていなければ断る()
    {
        await SeedAsync(trafficAgvs: [], dispatchingAgvs: []);
        await SeedConsumablesAsync();
        var system = await StartAsync();
        var client = await ServeSignedInScreenAsync(system);
        client.DefaultRequestHeaders.Add("X-FlowHub-CSRF", await FormToken("/identity/user/session"));
        await system.Consumables.RequestReplenishmentAsync(new VarietyId("DR-5"), 2, Token);

        var reset = await OperateAsync(client, "/consumables/replenishments/DR-5/reset", "{}");
        var again = await OperateAsync(client, "/consumables/replenishments/DR-5/reset", "{}");
        var unknown = await OperateAsync(client, "/consumables/replenishments/DR-9/reset", "{}");

        Assert.Equal((HttpStatusCode.OK, "reset"), reset);
        Assert.Equal((HttpStatusCode.OK, "notWaiting"), again);
        Assert.Equal(HttpStatusCode.BadRequest, unknown.Status);
        Assert.Equal(0, system.Consumables.ReadStatuses().Stations.Single().ReplenishWaiting);
    }

    [Fact]
    public async Task 届ける消耗品を指名して取り消し指名できないものは断る()
    {
        await SeedAsync(trafficAgvs: [], dispatchingAgvs: []);
        await SeedConsumablesAsync();
        var system = await StartAsync();
        var client = await ServeSignedInScreenAsync(system);
        client.DefaultRequestHeaders.Add("X-FlowHub-CSRF", await FormToken("/identity/user/session"));
        system.Consumables.RegisterConsumable(new ConsumableId("T-1"), new VarietyId("DR-5"), ConsumableKind.GrinderWheel, ConsumableCondition.New, new AtStation(new StationSerialNumber("ST0001")));
        system.Consumables.RegisterConsumable(new ConsumableId("U-1"), new VarietyId("DR-5"), ConsumableKind.GrinderWheel, ConsumableCondition.Used, new AtStation(new StationSerialNumber("ST0001")));

        var designated = await OperateAsync(client, "/consumables/T-1/designate", """{ "deviceSerialNumber": "AA0001" }""");
        var used = await OperateAsync(client, "/consumables/U-1/designate", """{ "deviceSerialNumber": "AA0001" }""");
        var noDevice = await OperateAsync(client, "/consumables/T-1/designate", "{}");
        Assert.Equal(DeviceTarget.To(new DeviceSerialNumber("AA0001")), system.Consumables.ReadConsumables().Single(c => c.Id.Value == "T-1").Designation);
        var canceled = await OperateAsync(client, "/consumables/T-1/cancel-designation", "{}");

        Assert.Equal((HttpStatusCode.OK, "designated"), designated);
        Assert.Equal((HttpStatusCode.OK, "notDesignatable"), used);
        Assert.Equal(HttpStatusCode.BadRequest, noDevice.Status);
        Assert.Equal((HttpStatusCode.OK, "canceled"), canceled);
        Assert.Equal(DeviceTarget.None, system.Consumables.ReadConsumables().Single(c => c.Id.Value == "T-1").Designation);
    }

    [Fact]
    public async Task 割り当て前の消耗品の搬送を画面で取りやめたら搬送計画は頼んだ搬送の覚えを消して予約を解き頼み直す()
    {
        await SeedAsync(trafficAgvs: [], dispatchingAgvs: []);
        await SeedConsumablesAsync();
        var system = await StartAsync();
        var client = await ServeSignedInScreenAsync(system);
        client.DefaultRequestHeaders.Add("X-FlowHub-CSRF", await FormToken("/identity/user/session"));
        system.Consumables.RegisterConsumable(new ConsumableId("T-1"), new VarietyId("DR-5"), ConsumableKind.GrinderWheel, ConsumableCondition.New, new AtStation(new StationSerialNumber("ST0001")));
        Assert.Equal((HttpStatusCode.OK, "saved"), await OperateAsync(client, "/devices/AA0001/stocker-setting", """{ "counts": [{ "variety": "DR-5", "count": 1 }] }"""));

        // スタートにすると、搬送計画が、足りない DR-5 を届ける搬送を頼む。AGV がいないので、割り当て待ちのまま
        using var started = await client.PostAsync(new Uri("/system/start", UriKind.Relative), null, Token);
        Assert.True(await TestWait.EventuallyAsync(() => system.ToolPlanning.DescribeTransports().Count == 1), "搬送計画が、消耗品の搬送を頼んでいません。");
        var transport = Assert.Single(system.Dispatching.ListTransports());
        Assert.IsType<WaitingForAgv>(transport.Progress);
        Assert.Equal([transport.Transport], system.ToolPlanning.DescribeTransports().Keys);

        var canceled = await OperateAsync(client, $"/transports/{transport.Transport.Value}/cancel", "{}");

        // 取りやめた搬送の覚えを持ち続けない。予約を解くので、割り当てたあとの取りやめと同じく、判断し直して頼み直す（覚えている搬送は、配車にある搬送だけ）
        Assert.Equal((HttpStatusCode.OK, "canceled"), canceled);
        Assert.True(
            await TestWait.EventuallyAsync(() => !system.ToolPlanning.DescribeTransports().ContainsKey(transport.Transport) && system.ToolPlanning.DescribeTransports().Count == 1),
            $"搬送計画が、取りやめた搬送 #{transport.Transport} の覚えを持ち続けています（覚えている搬送：{string.Join("、", system.ToolPlanning.DescribeTransports().Keys)}）。");
        Assert.Equal(system.Dispatching.ListTransports().Where(t => t.Progress is WaitingForAgv).Select(t => t.Transport), system.ToolPlanning.DescribeTransports().Keys);
    }

    [Fact]
    public async Task 在庫を手入力で登録し直し消す()
    {
        await SeedAsync(trafficAgvs: [], dispatchingAgvs: []);
        await SeedConsumablesAsync();
        var system = await StartAsync();
        var client = await ServeSignedInScreenAsync(system);
        const string body = """{ "id": "T-1", "variety": "DR-5", "condition": "new", "location": { "kind": "station", "stationSerialNumber": "ST0001" } }""";
        using var anonymous = new HttpClient { BaseAddress = client.BaseAddress };
        Assert.Equal(HttpStatusCode.Unauthorized, (await OperateAsync(anonymous, "/consumables", body)).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await OperateAsync(client, "/consumables", body)).Status);
        client.DefaultRequestHeaders.Add("X-FlowHub-CSRF", await FormToken("/identity/user/session"));
        ConsumableRecord Record() => system.Consumables.ReadConsumables().Single();

        var registered = await OperateAsync(client, "/consumables", """{ "id": "T-1", "variety": "DR-5", "condition": "new", "location": { "kind": "station", "stationSerialNumber": "ST0001" } }""");
        var again = await OperateAsync(client, "/consumables", """{ "id": "T-1", "variety": "DR-5", "condition": "new", "location": { "kind": "station", "stationSerialNumber": "ST0001" } }""");
        var unknownPlace = await OperateAsync(client, "/consumables", """{ "id": "T-2", "variety": "DR-5", "condition": "new", "location": { "kind": "moon" } }""");
        Assert.Equal(new AtStation(new StationSerialNumber("ST0001")), Record().Location);

        Assert.Equal((HttpStatusCode.OK, "saved"), await OperateAsync(client, "/configuration/devices/AA0001/edit", """{ "panel": "D", "slots": [2], "platePlaces": 1 }"""));
        var noPlate = await OperateAsync(client, "/consumables", """{ "id": "T-2", "variety": "DR-5", "condition": "new", "location": { "kind": "plate", "deviceSerialNumber": "AA0001", "place": 1 } }""");
        var noSuchPlace = await OperateAsync(client, "/consumables", """{ "id": "T-2", "variety": "DR-5", "condition": "new", "location": { "kind": "plate", "deviceSerialNumber": "AA0001", "place": 9 } }""");
        Assert.Equal((HttpStatusCode.OK, "noPlateAtPlace"), noPlate);
        Assert.Equal(HttpStatusCode.BadRequest, noSuchPlace.Status);

        var edited = await OperateAsync(client, "/consumables/T-1/edit", """{ "variety": "DR-6", "condition": "used", "location": { "kind": "slot", "deviceSerialNumber": "AA0001", "stocker": 1, "slot": 2 } }""");
        Assert.Equal((ConsumableVariety.Of(new VarietyId("DR-6")), ConsumableCondition.Used, (ConsumableLocation)new InStocker(new DeviceSerialNumber("AA0001"), new SlotRef(1, 2))), (Record().Variety, Record().Condition, Record().Location));
        var deleted = await OperateAsync(client, "/consumables/T-1/delete", "{}");
        var gone = await OperateAsync(client, "/consumables/T-1/delete", "{}");

        Assert.Equal((HttpStatusCode.OK, "saved"), registered);
        Assert.Equal((HttpStatusCode.OK, "alreadyRegistered"), again);
        Assert.Equal(HttpStatusCode.BadRequest, unknownPlace.Status);
        Assert.Equal((HttpStatusCode.OK, "saved"), edited);
        Assert.Equal((HttpStatusCode.OK, "saved"), deleted);
        Assert.Equal((HttpStatusCode.OK, "notFound"), gone);
        Assert.Empty(system.Consumables.ReadConsumables());

        // 削除したあとも、これまでの動きは同じ ID で読める（新しい順。操作した利用者のログイン名つき）
        using var history = JsonDocument.Parse(await client.GetStringAsync(new Uri("/consumables/T-1/history", UriKind.Relative), Token));
        var entries = history.RootElement.GetProperty("entries").EnumerateArray().ToArray();
        Assert.Equal(["deleted", "edited", "registered"], entries.Select(e => e.GetProperty("kind").GetString()));
        Assert.All(entries, e => Assert.Equal(("manualEntry", "screen"), (e.GetProperty("category").GetString(), e.GetProperty("operator").GetString())));
        Assert.Equal("slot", entries[1].GetProperty("location").GetProperty("kind").GetString());
        Assert.False(history.RootElement.GetProperty("hasMore").GetBoolean());
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(new Uri("/consumables/T-1/history?skip=-1", UriKind.Relative), Token)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(new Uri("/consumables/T-1/history", UriKind.Relative), Token)).StatusCode);
    }

    [Fact]
    public async Task ステーションが排出した廃棄品は在庫から消え廃棄した記録とこれまでの動きを同じIDで読める()
    {
        await SeedAsync(trafficAgvs: [], dispatchingAgvs: []);
        await SeedConsumablesAsync();
        var system = await StartAsync();
        var client = await ServeSignedInScreenAsync(system);
        client.DefaultRequestHeaders.Add("X-FlowHub-CSRF", await FormToken("/identity/user/session"));
        Assert.Equal((HttpStatusCode.OK, "saved"), await OperateAsync(client, "/consumables", """{ "id": "T-1", "variety": "DR-5", "condition": "used", "location": { "kind": "station", "stationSerialNumber": "ST0001" } }"""));
        var path = new Uri("/consumables/T-1/discarded", UriKind.Relative);
        Assert.Equal("""{"result":"notFound"}""", await client.GetStringAsync(path, Token));

        await system.Consumables.ReportDiscardedFromStationAsync(new StationSerialNumber("ST0001"), new ConsumableId("T-1"), Token);

        Assert.Empty(system.Consumables.ReadConsumables());
        using var discarded = JsonDocument.Parse(await client.GetStringAsync(path, Token));
        var record = discarded.RootElement;
        Assert.Equal(("found", "T-1", "DR-5", "used", "ST0001"), (Text("result"), Text("id"), Text("variety"), Text("condition"), Text("station")));
        string? Text(string name) => record.GetProperty(name).GetString();
        using var history = JsonDocument.Parse(await client.GetStringAsync(new Uri("/consumables/T-1/history", UriKind.Relative), Token));
        var to = history.RootElement.GetProperty("entries")[0].GetProperty("to");
        Assert.Equal(("discarded", "ST0001"), (to.GetProperty("kind").GetString(), to.GetProperty("stationSerialNumber").GetString()));

        using var anonymous = new HttpClient { BaseAddress = client.BaseAddress };
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(path, Token)).StatusCode);
    }
}
