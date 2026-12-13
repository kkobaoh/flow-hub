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
/// 組み立てのテスト。消耗品の構成（加工の種類、消耗品の種類、プレートの種類、品種、入庫の予定）と、装置とステーション。DB は一時フォルダーの SQLite。
/// </summary>
public sealed class FlowHubSystemConfigurationTests : FlowHubSystemTestBase
{
    // ---- 消耗品の構成（加工の種類、消耗品の種類、プレートの種類、品種、入庫の予定） ----

    [Fact]
    public async Task 加工の種類と消耗品の種類とプレートの種類と品種と入庫の予定を加え変え消し使われているものは断る()
    {
        await SeedAsync(trafficAgvs: [], dispatchingAgvs: []);
        await SeedConsumablesAsync();
        var system = await StartAsync();
        var client = await ServeSignedInScreenAsync(system);
        client.DefaultRequestHeaders.Add("X-FlowHub-CSRF", await FormToken("/identity/user/session"));
        await OperateAsync(client, "/consumables", """{ "id": "T-1", "variety": "DR-5", "condition": "new", "location": { "kind": "station", "stationSerialNumber": "ST0001" } }""");

        var addedProcess = await OperateAsync(client, "/configuration/process-types", """{ "id": "Q" }""");
        var sameProcess = await OperateAsync(client, "/configuration/process-types", """{ "id": "Q" }""");
        var processInUse = await OperateAsync(client, "/configuration/process-types/P/delete", "{}");

        var addedPlate = await OperateAsync(client, "/configuration/plate-types", """{ "id": "PL", "capacity": 3 }""");
        var badCapacity = await OperateAsync(client, "/configuration/plate-types", """{ "id": "PL2", "capacity": 0 }""");
        var editedPlate = await OperateAsync(client, "/configuration/plate-types/PL/edit", """{ "capacity": 5 }""");
        var editedGrinderWheel = await OperateAsync(client, "/configuration/kinds/grinderWheel/edit", """{ "processType": "P", "carrier": "Z", "capacity": 4 }""");
        var grinderWheelInUse = await OperateAsync(client, "/configuration/kinds/grinderWheel/edit", """{ "processType": "Q", "carrier": "Z", "capacity": 4 }""");
        var dicingBladeSetUp = await OperateAsync(client, "/configuration/kinds/dicingBlade/edit", """{ "processType": "Q", "plate": "PL" }""");
        var carriageMismatch = await OperateAsync(client, "/configuration/kinds/dicingBlade/edit", """{ "processType": "Q", "carrier": "Z", "capacity": 4 }""");
        var unknownKind = await OperateAsync(client, "/configuration/kinds/drill/edit", """{ "processType": "Q", "plate": "PL" }""");
        var plateInUse = await OperateAsync(client, "/configuration/plate-types/PL/delete", "{}");
        var plateCarrier = await OperateAsync(client, "/configuration/plate-carrier", """{ "carrier": "plate-carrier" }""");

        var addedVariety = await OperateAsync(client, "/configuration/varieties", """{ "id": "DR-7", "kind": "dicingBlade" }""");
        var kindNotSetUp = await OperateAsync(client, "/configuration/varieties", """{ "id": "DR-8", "kind": "precutBoard" }""");
        var varietyInUse = await OperateAsync(client, "/configuration/varieties/DR-5/edit", """{ "kind": "dicingBlade" }""");
        var editedVariety = await OperateAsync(client, "/configuration/varieties/DR-6/edit", """{ "kind": "dicingBlade" }""");

        var expected = await OperateAsync(client, "/configuration/varieties/DR-7/expected-arrivals", """{ "consumable": "T-5" }""");
        var stocked = await OperateAsync(client, "/configuration/varieties/DR-7/expected-arrivals", """{ "consumable": "T-1" }""");
        var removedExpected = await OperateAsync(client, "/configuration/expected-arrivals/T-5/delete", "{}");
        var removedStocked = await OperateAsync(client, "/configuration/expected-arrivals/T-1/delete", "{}");
        var deletedVariety = await OperateAsync(client, "/configuration/varieties/DR-7/delete", "{}");

        Assert.Equal((HttpStatusCode.OK, "saved"), addedProcess);
        Assert.Equal((HttpStatusCode.OK, "alreadyRegistered"), sameProcess);
        Assert.Equal((HttpStatusCode.OK, "inUse"), processInUse);
        Assert.Equal((HttpStatusCode.OK, "saved"), addedPlate);
        Assert.Equal(HttpStatusCode.BadRequest, badCapacity.Status);
        Assert.Equal((HttpStatusCode.OK, "saved"), editedPlate);
        Assert.Equal((HttpStatusCode.OK, "saved"), editedGrinderWheel);
        Assert.Equal((HttpStatusCode.OK, "inUse"), grinderWheelInUse);
        Assert.Equal((HttpStatusCode.OK, "saved"), dicingBladeSetUp);
        Assert.Equal(HttpStatusCode.BadRequest, carriageMismatch.Status);
        Assert.Equal(HttpStatusCode.BadRequest, unknownKind.Status);
        Assert.Equal((HttpStatusCode.OK, "inUse"), plateInUse);
        Assert.Equal((HttpStatusCode.OK, "saved"), plateCarrier);
        Assert.Equal(PlateCarrier.Of(new CarrierTypeId("plate-carrier")), system.Consumables.ReadConfiguration().PlateCarrier);
        Assert.Equal((HttpStatusCode.OK, "saved"), addedVariety);
        Assert.Equal((HttpStatusCode.OK, "notFound"), kindNotSetUp);
        Assert.Equal((HttpStatusCode.OK, "inUse"), varietyInUse);
        Assert.Equal((HttpStatusCode.OK, "saved"), editedVariety);
        Assert.Equal((HttpStatusCode.OK, "saved"), expected);
        Assert.Equal((HttpStatusCode.OK, "alreadyRegistered"), stocked);
        Assert.Equal((HttpStatusCode.OK, "saved"), removedExpected);
        Assert.Equal((HttpStatusCode.OK, "notFound"), removedStocked);
        Assert.Equal((HttpStatusCode.OK, "saved"), deletedVariety);

        var configuration = system.Consumables.ReadConfiguration();
        Assert.Equal(["P", "Q"], configuration.ProcessTypes.Select(p => p.Value));
        Assert.Equal([new PlateTypeSettings(new PlateTypeId("PL"), 5)], configuration.PlateTypes.Select(p => p.Settings));
        Assert.Equal([("DR-5", "grinderWheel"), ("DR-6", "dicingBlade")], configuration.Varieties.Select(v => (v.Variety.Value, v.Kind.Id)));
        Assert.Equal(["Z", "plate-carrier"], system.Consumables.CarrierTypes.Select(c => c.Value));
    }

    [Fact]
    public async Task 装置とステーションを公開中のマップの受け渡しパネルで加え変え消す()
    {
        await SeedAsync(trafficAgvs: [], dispatchingAgvs: []); // マップの受け渡しパネルは S と D
        var system = await StartAsync();
        var client = await ServeSignedInScreenAsync(system);
        const string path = "/configuration/devices";
        const string device = """{ "serialNumber": "BB0001", "panel": "D", "slots": [2, 3] }""";
        using var anonymous = new HttpClient { BaseAddress = client.BaseAddress };
        Assert.Equal(HttpStatusCode.Unauthorized, (await OperateAsync(anonymous, path, device)).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await OperateAsync(client, path, device)).Status);
        client.DefaultRequestHeaders.Add("X-FlowHub-CSRF", await FormToken("/identity/user/session"));

        var added = await OperateAsync(client, path, device);
        var notTransfer = await OperateAsync(client, "/configuration/devices", """{ "serialNumber": "CC0001", "panel": "A", "slots": [1] }""");
        var taken = await OperateAsync(client, "/configuration/devices", """{ "serialNumber": "CC0001", "panel": "D", "slots": [1] }""");
        var noStocker = await OperateAsync(client, "/configuration/devices", """{ "serialNumber": "CC0001", "panel": "S", "slots": [] }"""); // ストッカーも置き場所もない装置（ワークだけの装置）
        var noStockerKind = system.Consumables.ReadConfiguration().Devices.Single(d => d.Device.Value == "CC0001").Registration;
        var noStockerDeleted = await OperateAsync(client, "/configuration/devices/CC0001/delete", "{}");
        var oddSerial = await OperateAsync(client, "/configuration/devices", """{ "serialNumber": "1号機", "panel": "S", "slots": [1] }"""); // 形が違うシリアルナンバーで、装置の種類がない
        var badRank = await OperateAsync(client, "/configuration/devices/BB0001/edit", """{ "panel": "D", "slots": [4], "slotRanks": [{ "stocker": 1, "slot": 5, "rank": 1 }] }""");
        var edited = await OperateAsync(client, "/configuration/devices/BB0001/edit", """{ "panel": "D", "slots": [4], "slotRanks": [{ "stocker": 1, "slot": 3, "rank": 1 }] }""");
        var ranks = system.Consumables.ReadConfiguration().Devices.Single(d => d.Device.Value == "BB0001").SlotRanks;
        var noKinds = await OperateAsync(client, "/configuration/stations", """{ "serialNumber": "ST0001", "panel": "S", "kinds": [] }""");
        var mixedKinds = await OperateAsync(client, "/configuration/stations", """{ "serialNumber": "ST0001", "panel": "S", "kinds": ["dicingBlade", "grinderWheel"] }""");
        var station = await OperateAsync(client, "/configuration/stations", """{ "serialNumber": "ST0001", "panel": "S", "kinds": ["grinderWheel"] }""");
        var secondStation = await OperateAsync(client, "/configuration/stations", """{ "serialNumber": "ST0002", "panel": "S", "kinds": ["grinderWheel"] }"""); // 受け渡しパネルが使われている
        var oldest = await OperateAsync(client, "/configuration/station-selection", """{ "rule": "oldest" }""");
        var unknownRule = await OperateAsync(client, "/configuration/station-selection", """{ "rule": "random" }""");
        var deleted = await OperateAsync(client, "/configuration/devices/BB0001/delete", "{}");
        var gone = await OperateAsync(client, "/configuration/stations/ST0009/delete", "{}");

        Assert.Equal((HttpStatusCode.OK, "saved"), added);
        Assert.Equal((HttpStatusCode.OK, "panelUnavailable"), notTransfer);
        Assert.Equal((HttpStatusCode.OK, "panelUnavailable"), taken);
        Assert.Equal((HttpStatusCode.OK, "saved"), noStocker);
        Assert.Equal((HttpStatusCode.OK, "kindRequired"), oddSerial);
        Assert.Equal(new DeviceKind("CC"), Assert.IsType<RegisteredDevice>(noStockerKind).Registration.Kind); // 装置の種類は、先頭の2文字
        Assert.Equal((HttpStatusCode.OK, "saved"), noStockerDeleted);
        Assert.Equal(HttpStatusCode.BadRequest, badRank.Status); // ないスロットに順位を付けた
        Assert.Equal((HttpStatusCode.OK, "saved"), edited);
        Assert.Equal(new Dictionary<SlotRef, int> { [new SlotRef(1, 3)] = 1 }, ranks);
        Assert.Equal(HttpStatusCode.BadRequest, noKinds.Status);
        Assert.Equal(HttpStatusCode.BadRequest, mixedKinds.Status);
        Assert.Equal((HttpStatusCode.OK, "saved"), station);
        Assert.Equal((HttpStatusCode.OK, "panelUnavailable"), secondStation);
        Assert.Equal((HttpStatusCode.OK, "saved"), oldest);
        Assert.Equal(HttpStatusCode.BadRequest, unknownRule.Status);
        Assert.Equal(StationSelectionRule.Oldest, system.Consumables.StationSelection);
        Assert.Equal((HttpStatusCode.OK, "saved"), deleted);
        Assert.Equal((HttpStatusCode.OK, "notFound"), gone);
        var configuration = system.Consumables.ReadConfiguration();
        Assert.Empty(configuration.Devices);
        Assert.Equal([new StationConfigurationView(new StationSerialNumber("ST0001"), S, InUse: false) { Kinds = [ConsumableKind.GrinderWheel] }], configuration.Stations);
    }
}
