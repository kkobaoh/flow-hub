using System.Net;
using FlowHub.Equipment.Contracts;
using FlowHub.Gateway.HostSystem;
using FlowHub.HostLink.Contracts;
using FlowHub.Map.Contracts;
using FlowHub.Traffic.Contracts;
using FlowHub.Works.Contracts;

namespace FlowHub.Gateway.Tests;

/// <summary>
/// 上位との通信の HTTP の窓口（docs/host-protocol.md）。通信の形（JSON）を、上位との連携の公開の形（<see cref="IHostWorkLink"/>）に写して渡す。
/// 窓口は、設定したキーで守る。読めない頼みは断って知らせる。
/// </summary>
public sealed class HostEndpointsTests : IAsyncDisposable
{
    private static readonly HostCommandId C1 = new("C-1");
    private static readonly WorkId W1 = new("W-1");
    private static readonly DeviceSerialNumber Fr1 = new("FR0001");
    private static readonly LoaderSerialNumber Ld1 = new("LD0001");

    private readonly FakeHostWorkLink _link = new();
    private readonly RecordingAlerts _alerts = new();
    private HostEndpointHost? _host;

    public async ValueTask DisposeAsync()
    {
        if (_host is not null)
        {
            await _host.DisposeAsync();
        }
    }

    private async Task<HostEndpointHost> StartAsync(bool linked = true, string? key = HostEndpointHost.Key)
    {
        _host = await HostEndpointHost.StartAsync(
            linked ? HostWindow.LinkedTo<IHostWorkLink>(_link) : HostWindow.NotLinked<IHostWorkLink>(),
            key is null ? HostAccessKey.NotConfigured : HostAccessKey.Of(key),
            _alerts);
        return _host;
    }

    [Fact]
    public async Task 搬送の頼みを公開の形に写して渡し受けたと答える()
    {
        var host = await StartAsync();

        using var response = await host.PostAsync(
            "/host/works/transports",
            """
            {
              "commandId": "C-1", "workId": "W-1",
              "destination": { "kind": "device", "serialNumber": "FR0001" },
              "source": { "kind": "loader", "serialNumber": "LD0001" },
              "priority": 2, "neededBy": "2026-12-14T10:30:00+09:00"
            }
            """);

        await HostEndpointHost.AssertJsonAsync(HttpStatusCode.OK, """{ "result": "accepted" }""", response);
        var request = Assert.Single(_link.Requests);
        Assert.Equal(
            new HostWorkTransportRequest(C1, W1, WorkAcceptor.Device(Fr1))
            {
                Source = HostRequestedSource.At(WorkAcceptor.Loader(Ld1)),
                Priority = WorkPriority.Rank(2),
                NeededBy = HostNeededBy.At(new DateTimeOffset(2026, 12, 14, 10, 30, 0, TimeSpan.FromHours(9))),
            },
            request);
    }

    [Fact]
    public async Task 添えていない項目は添えていないものとして渡す()
    {
        var host = await StartAsync();

        using var response = await host.PostAsync(
            "/host/works/transports",
            """{ "commandId": "C-1", "workId": "W-1", "destination": { "kind": "loader", "serialNumber": "LD0001" }, "source": null, "priority": null, "neededBy": null }""");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(new HostWorkTransportRequest(C1, W1, WorkAcceptor.Loader(Ld1)), Assert.Single(_link.Requests));
    }

    [Fact]
    public async Task 待っている頼みにはわけを添えて答える()
    {
        var host = await StartAsync();
        _link.Answer = new HostRequestAccepted(HostWaitingReason.OperationStopped);

        using var response = await host.PostAsync("/host/works/transports", """{ "commandId": "C-1", "workId": "W-1", "destination": { "kind": "device", "serialNumber": "FR0001" } }""");

        await HostEndpointHost.AssertJsonAsync(HttpStatusCode.OK, """{ "result": "accepted", "waiting": "operationStopped" }""", response);
    }

    [Theory]
    [InlineData(HostWaitingReason.DestinationNotAccepting, "destinationNotAccepting")]
    [InlineData(HostWaitingReason.SourceNotFinished, "sourceNotFinished")]
    public async Task コネクテッドで装置の知らせを待っている頼みにもわけを添えて答える(HostWaitingReason waiting, string text)
    {
        var host = await StartAsync();
        _link.Answer = new HostRequestAccepted(waiting);

        using var response = await host.PostAsync("/host/works/transports", """{ "commandId": "C-1", "workId": "W-1", "destination": { "kind": "device", "serialNumber": "FR0001" } }""");

        await HostEndpointHost.AssertJsonAsync(HttpStatusCode.OK, $$"""{ "result": "accepted", "waiting": "{{text}}" }""", response);
    }

    [Theory]
    [InlineData(HostRequestRefusal.CommandIdReused, "commandIdReused")]
    [InlineData(HostRequestRefusal.UnknownWorkWithoutSource, "unknownWorkWithoutSource")]
    [InlineData(HostRequestRefusal.SourceMismatch, "sourceMismatch")]
    [InlineData(HostRequestRefusal.WorkNotTransportable, "workNotTransportable")]
    [InlineData(HostRequestRefusal.AlreadyInTransport, "alreadyInTransport")]
    [InlineData(HostRequestRefusal.DestinationNotRegistered, "destinationNotRegistered")]
    [InlineData(HostRequestRefusal.DestinationCannotAccept, "destinationCannotAccept")]
    [InlineData(HostRequestRefusal.TooManyOrMixed, "tooManyOrMixed")]
    [InlineData(HostRequestRefusal.SourceNotRegistered, "sourceNotRegistered")]
    [InlineData(HostRequestRefusal.CarrierNotDecided, "carrierNotDecided")]
    [InlineData(HostRequestRefusal.Unreadable, "unreadable")]
    [InlineData(HostRequestRefusal.NotLinked, "notLinked")]
    public async Task 断った頼みにはわけを答える(HostRequestRefusal reason, string written)
    {
        var host = await StartAsync();
        _link.Answer = new HostRequestRefused(reason);

        using var response = await host.PostAsync("/host/works/transports", """{ "commandId": "C-1", "workId": "W-1", "destination": { "kind": "device", "serialNumber": "FR0001" } }""");

        await HostEndpointHost.AssertJsonAsync(HttpStatusCode.OK, $$"""{ "result": "refused", "reason": "{{written}}" }""", response);
    }

    [Theory]
    [InlineData("""not json""")]
    [InlineData("""[]""")]
    [InlineData("""{ "workId": "W-1", "destination": { "kind": "device", "serialNumber": "FR0001" } }""")] // コマンド ID がない
    [InlineData("""{ "commandId": " ", "workId": "W-1", "destination": { "kind": "device", "serialNumber": "FR0001" } }""")]
    [InlineData("""{ "commandId": 1, "workId": "W-1", "destination": { "kind": "device", "serialNumber": "FR0001" } }""")]
    [InlineData("""{ "commandId": "C-1", "destination": { "kind": "device", "serialNumber": "FR0001" } }""")] // ワークの ID がない
    [InlineData("""{ "commandId": "C-1", "workId": "W-1" }""")] // 搬送先がない
    [InlineData("""{ "commandId": "C-1", "workId": "W-1", "destination": "FR0001" }""")]
    [InlineData("""{ "commandId": "C-1", "workId": "W-1", "destination": { "kind": "station", "serialNumber": "FR0001" } }""")] // 知らない種類
    [InlineData("""{ "commandId": "C-1", "workId": "W-1", "destination": { "kind": "device" } }""")]
    [InlineData("""{ "commandId": "C-1", "workId": "W-1", "destination": { "kind": "device", "serialNumber": "FR0001" }, "source": { "kind": "agv" } }""")]
    [InlineData("""{ "commandId": "C-1", "workId": "W-1", "destination": { "kind": "device", "serialNumber": "FR0001" }, "priority": 0 }""")]
    [InlineData("""{ "commandId": "C-1", "workId": "W-1", "destination": { "kind": "device", "serialNumber": "FR0001" }, "priority": 1.5 }""")]
    [InlineData("""{ "commandId": "C-1", "workId": "W-1", "destination": { "kind": "device", "serialNumber": "FR0001" }, "priority": "1" }""")]
    [InlineData("""{ "commandId": "C-1", "workId": "W-1", "destination": { "kind": "device", "serialNumber": "FR0001" }, "neededBy": "あした" }""")]
    [InlineData("""{ "commandId": "C-1", "workId": "W-1", "destination": { "kind": "device", "serialNumber": "FR0001" }, "neededBy": "2026-12-14T10:30:00" }""")] // 時差がない
    public async Task 読めない頼みは渡さずに断って知らせる(string body)
    {
        var host = await StartAsync();

        using var response = await host.PostAsync("/host/works/transports", body);

        await HostEndpointHost.AssertJsonAsync(HttpStatusCode.BadRequest, """{ "result": "refused", "reason": "unreadable" }""", response);
        Assert.Empty(_link.Requests);
        var alert = Assert.Single(_alerts.UnreadableHost);
        Assert.Equal(("POST /host/works/transports", body), alert);
    }

    [Fact]
    public async Task コマンドIDが長すぎる頼みは読めない頼みとして断る()
    {
        var host = await StartAsync();
        var id = new string('C', HostCommandId.MaxLength + 1);

        using var response = await host.PostAsync("/host/works/transports", $$"""{ "commandId": "{{id}}", "workId": "W-1", "destination": { "kind": "device", "serialNumber": "FR0001" } }""");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(_link.Requests);
    }

    [Theory]
    [InlineData(HostCancelResult.Canceled, "canceled")]
    [InlineData(HostCancelResult.StoppingAfterTransfer, "stoppingAfterTransfer")]
    [InlineData(HostCancelResult.CompletingTransport, "completingTransport")]
    [InlineData(HostCancelResult.NotCancelable, "notCancelable")]
    [InlineData(HostCancelResult.UnknownCommand, "unknownCommand")]
    public async Task 取りやめの頼みを渡し五つの結果をそのまま答える(HostCancelResult result, string written)
    {
        var host = await StartAsync();
        _link.CancelResult = result;

        using var response = await host.PostAsync("/host/works/cancellations", """{ "commandId": "C-1" }""");

        await HostEndpointHost.AssertJsonAsync(HttpStatusCode.OK, $$"""{ "result": "{{written}}" }""", response);
        Assert.Equal([C1], _link.Cancels);
    }

    [Theory]
    [InlineData("""{}""")]
    [InlineData("""{ "commandId": "" }""")]
    [InlineData("""{ "commandId": 5 }""")]
    [InlineData("""{""")]
    public async Task 読めない取りやめの頼みは渡さずに断って知らせる(string body)
    {
        var host = await StartAsync();

        using var response = await host.PostAsync("/host/works/cancellations", body);

        await HostEndpointHost.AssertJsonAsync(HttpStatusCode.BadRequest, """{ "result": "refused", "reason": "unreadable" }""", response);
        Assert.Empty(_link.Cancels);
        Assert.Equal(("POST /host/works/cancellations", body), Assert.Single(_alerts.UnreadableHost));
    }

    [Theory]
    [InlineData(HostTakenOutResult.Removed, "removed")]
    [InlineData(HostTakenOutResult.UnknownWork, "unknownWork")]
    public async Task 物が外へ出た知らせを渡し結果を答える(HostTakenOutResult result, string written)
    {
        var host = await StartAsync();
        _link.TakenOutResult = result;

        using var response = await host.PostAsync("/host/works/removals", """{ "workId": "W-1" }""");

        await HostEndpointHost.AssertJsonAsync(HttpStatusCode.OK, $$"""{ "result": "{{written}}" }""", response);
        Assert.Equal([W1], _link.TakenOut);
    }

    [Theory]
    [InlineData("""{}""")]
    [InlineData("""{ "workId": " " }""")]
    [InlineData("""null""")]
    public async Task 読めない外へ出た知らせは渡さずに断って知らせる(string body)
    {
        var host = await StartAsync();

        using var response = await host.PostAsync("/host/works/removals", body);

        await HostEndpointHost.AssertJsonAsync(HttpStatusCode.BadRequest, """{ "result": "refused", "reason": "unreadable" }""", response);
        Assert.Empty(_link.TakenOut);
        Assert.Equal(("POST /host/works/removals", body), Assert.Single(_alerts.UnreadableHost));
    }

    [Fact]
    public async Task 今ある搬送の一覧を答える()
    {
        var host = await StartAsync();
        _link.TransportList =
        [
            new HostTransportStatus(C1, W1, HostWorkPlace.Of(HostWorkPlaceKind.Loader, "LD0001"), HostWorkPlace.Of(HostWorkPlaceKind.Device, "FR0001"), HostTransportProgress.Loaded, HostWaitingReason.NotWaiting),
            new HostTransportStatus(new HostCommandId("C-2"), new WorkId("W-2"), HostWorkPlace.Of(HostWorkPlaceKind.Device, "FR0001"), HostWorkPlace.Of(HostWorkPlaceKind.Loader, "LD0001"), HostTransportProgress.Waiting, HostWaitingReason.NoRoute),
        ];

        using var response = await host.GetAsync("/host/works/transports");

        await HostEndpointHost.AssertJsonAsync(
            HttpStatusCode.OK,
            """
            { "transports": [
              { "commandId": "C-1", "workId": "W-1", "source": { "kind": "loader", "serialNumber": "LD0001" }, "destination": { "kind": "device", "serialNumber": "FR0001" }, "progress": "loaded" },
              { "commandId": "C-2", "workId": "W-2", "source": { "kind": "device", "serialNumber": "FR0001" }, "destination": { "kind": "loader", "serialNumber": "LD0001" }, "progress": "waiting", "waiting": "noRoute" }
            ] }
            """,
            response);
    }

    [Fact]
    public async Task 物の所在の一覧を答える()
    {
        var host = await StartAsync();
        _link.Locations =
        [
            new HostWorkLocation(W1, HostWorkPlace.Of(HostWorkPlaceKind.Device, "FR0001")),
            new HostWorkLocation(new WorkId("W-2"), HostWorkPlace.Agv),
            new HostWorkLocation(new WorkId("W-3"), HostWorkPlace.Unknown),
        ];

        using var response = await host.GetAsync("/host/works/locations");

        await HostEndpointHost.AssertJsonAsync(
            HttpStatusCode.OK,
            """
            { "works": [
              { "workId": "W-1", "place": { "kind": "device", "serialNumber": "FR0001" } },
              { "workId": "W-2", "place": { "kind": "agv" } },
              { "workId": "W-3", "place": { "kind": "unknown" } }
            ] }
            """,
            response);
    }

    [Fact]
    public async Task AGVの一覧を答える()
    {
        var host = await StartAsync();
        _link.AgvList =
        [
            new HostAgvStatus(new AgvSerialNumber("AG0001"), AgvPosition.At(new PanelId("A"), new Heading(90)), AgvState.Moving, ControlStatus.Auto, BatteryLevel.Of(57), AgvChargingStatus.NotCharging, false),
            new HostAgvStatus(new AgvSerialNumber("AG0002"), AgvPosition.Unknown, AgvState.Unregistered, ControlStatus.Detached, BatteryLevel.NotReported, AgvChargingStatus.Unknown, true),
        ];

        using var response = await host.GetAsync("/host/agvs");

        await HostEndpointHost.AssertJsonAsync(
            HttpStatusCode.OK,
            """
            { "agvs": [
              { "serialNumber": "AG0001", "panel": "A", "heading": 90, "state": "moving", "control": "auto", "batteryPercent": 57, "charging": "notCharging", "contactMaybeLost": false },
              { "serialNumber": "AG0002", "state": "unregistered", "control": "detached", "charging": "unknown", "contactMaybeLost": true }
            ] }
            """,
            response);
    }

    [Theory]
    [InlineData(HostOperationState.Started, "started")]
    [InlineData(HostOperationState.Stopped, "stopped")]
    public async Task 全体の状態を答える(HostOperationState state, string written)
    {
        var host = await StartAsync();
        _link.Operation = state;

        using var response = await host.GetAsync("/host/status");

        await HostEndpointHost.AssertJsonAsync(HttpStatusCode.OK, $$"""{ "operation": "{{written}}" }""", response);
    }

    [Theory]
    [InlineData("wrong-key")]
    [InlineData("")]
    [InlineData(null)]
    public async Task キーが合わなければ401で断って知らせ何も渡さない(string? presented)
    {
        var host = await StartAsync();

        using var post = await host.PostAsync("/host/works/transports", """{ "commandId": "C-1", "workId": "W-1", "destination": { "kind": "device", "serialNumber": "FR0001" } }""", presented);
        using var get = await host.GetAsync("/host/agvs", presented);

        Assert.Equal(HttpStatusCode.Unauthorized, post.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, get.StatusCode);
        Assert.Empty(_link.Requests);
        Assert.Equal(["POST /host/works/transports", "GET /host/agvs"], _alerts.KeyRejected);
    }

    [Fact]
    public async Task キーを設定していなければどのキーでも401で断る()
    {
        var host = await StartAsync(key: null);

        using var response = await host.GetAsync("/host/status", "");
        using var withKey = await host.GetAsync("/host/status", "anything");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, withKey.StatusCode);
    }

    [Theory]
    [InlineData("POST", "/host/works/transports")]
    [InlineData("POST", "/host/works/cancellations")]
    [InlineData("POST", "/host/works/removals")]
    [InlineData("GET", "/host/works/transports")]
    [InlineData("GET", "/host/works/locations")]
    [InlineData("GET", "/host/agvs")]
    [InlineData("GET", "/host/status")]
    public async Task ワークが上位と連携していなければ連携していないと断る(string method, string path)
    {
        var host = await StartAsync(linked: false);

        using var response = method == "POST"
            ? await host.PostAsync(path, """{ "commandId": "C-1", "workId": "W-1", "destination": { "kind": "device", "serialNumber": "FR0001" } }""")
            : await host.GetAsync(path);

        await HostEndpointHost.AssertJsonAsync(HttpStatusCode.Conflict, """{ "result": "refused", "reason": "notLinked" }""", response);
        Assert.Empty(_alerts.UnreadableHost);
    }

    [Fact]
    public void キーは文字に直しても中身を出さない()
    {
        var key = HostAccessKey.Of("very-secret");

        Assert.DoesNotContain("very-secret", key.ToString(), StringComparison.Ordinal);
        Assert.True(key.Matches("very-secret"));
        Assert.False(key.Matches("very-secreT"));
        Assert.False(key.Matches(null));
        Assert.False(HostAccessKey.NotConfigured.Matches(""));
        Assert.Throws<ArgumentException>(() => HostAccessKey.Of(" "));
    }

    [Fact]
    public void 入れ替えのあいだは前のキーも合い前のものだと見分けられる()
    {
        var key = HostAccessKey.Of("new-key").AlsoAccepting("old-key");

        Assert.True(key.Matches("new-key"));
        Assert.True(key.Matches("old-key"));
        Assert.False(key.Matches("other"));
        Assert.True(key.IsPrevious("old-key"));
        Assert.False(key.IsPrevious("new-key"));
        Assert.False(key.IsPrevious("other"));
        Assert.False(HostAccessKey.Of("same").AlsoAccepting("same").IsPrevious("same")); // 同じキーを両方に書いても、今のキーとみなす
        Assert.False(HostAccessKey.NotConfigured.AlsoAccepting("old-key").Matches("old-key")); // 今のキーがなければ、窓口は閉じたまま
        Assert.DoesNotContain("old-key", key.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task 前のキーの頼みは受け付けて知らせる()
    {
        await using var host = await HostEndpointHost.StartAsync(HostWindow.NotLinked<IHostWorkLink>(), HostAccessKey.Of("new-key").AlsoAccepting(HostEndpointHost.Key), _alerts);

        var response = await host.GetAsync("/host/agvs");

        Assert.NotEqual(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(["GET /host/agvs"], _alerts.PreviousHostKeys);
        Assert.Empty(_alerts.KeyRejected);
    }
}
