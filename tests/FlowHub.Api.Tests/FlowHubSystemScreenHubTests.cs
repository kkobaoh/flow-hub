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
/// 組み立てのテスト。画面へのリアルタイムの知らせ（SignalR）。DB は一時フォルダーの SQLite。
/// </summary>
public sealed class FlowHubSystemScreenHubTests : FlowHubSystemTestBase
{
    // ---- 画面へのリアルタイムの知らせ（SignalR） ----

    [Fact]
    public async Task 画面がつないだときに今の運転状態が届く()
    {
        await SeedAsync(trafficAgvs: [Agv1], dispatchingAgvs: [Agv1]);
        var system = await StartAsync(startOnLaunch: true);
        var client = await ServeSignedInScreenAsync(system);
        var received = new SnapshotQueue<SystemStatusSnapshot>();
        await using var screen = await ConnectScreenAsync(client, received);

        var first = await received.NextAsync();

        Assert.Equal("started", first.State);
    }

    [Fact]
    public async Task 画面がつないだときに公開中のマップと外形のある装置とステーションが届く()
    {
        await SeedAsync(trafficAgvs: [Agv1], dispatchingAgvs: [Agv1]);
        var options = Database;
        var devices = await EquipmentDatabase.OpenAsync(b => Databases.Configure(b, options, EquipmentDatabase.Schema), (c, t) => Databases.InitializeAsync(c, options, t), Token);
        var consumables = await ConsumablesDatabase.OpenAsync(b => Databases.Configure(b, options, ConsumablesDatabase.Schema), (c, t) => Databases.InitializeAsync(c, options, t), devices, Token);
        await devices.AddAsync(new StationRegistration(new StationSerialNumber("ST0001"), S), new HashSet<PanelId> { S }, Token);
        await consumables.AddStationAsync(new StationLayout(new StationSerialNumber("ST0001"), S, [ConsumableKind.GrinderWheel]), Token);
        await devices.AddAsync(new DeviceRegistration(new DeviceSerialNumber("AA0001"), D, new DeviceKind("AA")), new HashSet<PanelId> { D }, Token);
        await consumables.AddDeviceAsync(new DeviceLayout(new DeviceSerialNumber("AA0001"), D, [2]), Token); // D には外形がない
        var system = await StartAsync();
        var client = await ServeSignedInScreenAsync(system);
        var map = new SnapshotQueue<MapViewSnapshot>();
        await using var screen = await ConnectScreenAsync(client, new SnapshotQueue<SystemStatusSnapshot>(), map: map);

        var first = await map.NextAsync();

        Assert.Equal(1, first.MapVersion);
        Assert.Equal(1000, first.PanelSizeMm);
        Assert.Equal(["A", "S", "D"], first.Panels.Select(p => p.Id));
        Assert.Equal(new PanelView("S", "Transfer", false, null, 0, 0, 0, 0), first.Panels[1]);
        Assert.Equal(2, first.Connections.Count);
        Assert.Equal([new EquipmentView("ST0001", "station", "S", new OutlineView(-500, -1200, 2000, 1500))], first.Equipment);
    }

    [Fact]
    public async Task 運転状態が変わったら新しい番号で全員に届く()
    {
        await SeedAsync(trafficAgvs: [Agv1], dispatchingAgvs: [Agv1]);
        var system = await StartAsync(startOnLaunch: true);
        var client = await ServeSignedInScreenAsync(system);
        var receivedA = new SnapshotQueue<SystemStatusSnapshot>();
        var receivedB = new SnapshotQueue<SystemStatusSnapshot>();
        await using var screenA = await ConnectScreenAsync(client, receivedA);
        await using var screenB = await ConnectScreenAsync(client, receivedB);
        var first = await receivedA.NextAsync();
        await receivedB.NextAsync();

        using var stopped = await Send("/system/stop", "{}", await FormToken("/identity/user/session"));
        var changedA = await receivedA.NextAsync();
        var changedB = await receivedB.NextAsync();

        Assert.Equal("stopped", changedA.State);
        Assert.True(changedA.Version > first.Version);
        Assert.Equal(changedA, changedB);
    }

    [Fact]
    public async Task 画面がつないだときにAGVの様子が届き充電残量が変わったら新しい番号で届く()
    {
        await SeedAsync(trafficAgvs: [Agv1], dispatchingAgvs: [Agv1]);
        var system = await StartAsync();
        var client = await ServeSignedInScreenAsync(system);
        var agvs = new SnapshotQueue<AgvsWire>();
        await using var screen = await ConnectScreenAsync(client, new SnapshotQueue<SystemStatusSnapshot>(), agvs);

        var first = await agvs.NextAsync();
        using var notified = await client.PostAsync(
            new Uri("/agv/AG0001/notifications", UriKind.Relative),
            new StringContent("""{ "type": "battery", "percent": 57 }""", Encoding.UTF8, "application/json"),
            Token);
        var changed = await agvs.NextAsync();

        var agv = Assert.Single(first.Agvs);
        Assert.Equal(new AgvSnapshot("AG0001", null, null, "unregistered", "detached", false, null), agv); // 新しく登録した AGV は、切り離しで位置がわからない
        Assert.True(changed.Version > first.Version);
        Assert.Equal(57, Assert.Single(changed.Agvs).BatteryPercent);
    }
}
