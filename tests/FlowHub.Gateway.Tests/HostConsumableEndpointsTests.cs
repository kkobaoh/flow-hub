using System.Net;
using FlowHub.Consumables.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.Gateway.HostSystem;
using FlowHub.HostLink.Contracts;
using FlowHub.Map.Contracts;
using FlowHub.Traffic.Contracts;
using FlowHub.Works.Contracts;

namespace FlowHub.Gateway.Tests;

/// <summary>
/// 上位との通信の HTTP の窓口の、消耗品の入れ物の搬送の頼みのぶん（<c>/host/consumables/…</c>。消耗品のスタンダード）。
/// 形は、ワークの搬送の頼みの窓口と同じ並び（transports、cancellations、removals、locations）で、運ぶものは入れ物（ID と種類）。
/// </summary>
public sealed class HostConsumableEndpointsTests : IAsyncDisposable
{
    private static readonly HostCommandId C1 = new("C-1");
    private static readonly ContainerId P1 = new("P-1");
    private static readonly PlateTypeId Blade = new("BLADE");
    private static readonly ContainerPlace St1 = ContainerPlace.Station(new StationSerialNumber("ST0001"));
    private static readonly ContainerPlace Aa1 = ContainerPlace.Device(new DeviceSerialNumber("AA0001"));

    private readonly FakeHostConsumableLink _link = new();
    private readonly FakeHostWorkLink _works = new();
    private readonly RecordingAlerts _alerts = new();
    private HostEndpointHost? _host;

    public async ValueTask DisposeAsync()
    {
        if (_host is not null)
        {
            await _host.DisposeAsync();
        }
    }

    private async Task<HostEndpointHost> StartAsync(bool consumablesLinked = true, bool worksLinked = false)
    {
        _host = await HostEndpointHost.StartAsync(
            worksLinked ? HostWindow.LinkedTo<IHostWorkLink>(_works) : HostWindow.NotLinked<IHostWorkLink>(),
            HostWindow.NotLinked<IHostCellLink>(),
            consumablesLinked ? HostWindow.LinkedTo<IHostConsumableLink>(_link) : HostWindow.NotLinked<IHostConsumableLink>(),
            HostAccessKey.Of(HostEndpointHost.Key),
            _alerts);
        return _host;
    }

    [Fact]
    public async Task 入れ物の搬送の頼みを公開の形に写して渡し受けたと答える()
    {
        var host = await StartAsync();

        using var response = await host.PostAsync(
            "/host/consumables/transports",
            """
            {
              "commandId": "C-1", "containerId": "P-1", "kind": "BLADE",
              "destination": { "kind": "device", "serialNumber": "AA0001" },
              "source": { "kind": "station", "serialNumber": "ST0001" },
              "priority": 2, "neededBy": "2026-12-16T10:30:00+09:00"
            }
            """);

        await HostEndpointHost.AssertJsonAsync(HttpStatusCode.OK, """{ "result": "accepted" }""", response);
        Assert.Equal(
            new HostContainerTransportRequest(C1, P1, Blade, Aa1)
            {
                Source = HostContainerSource.At(St1),
                Priority = WorkPriority.Rank(2),
                NeededBy = HostNeededBy.At(new DateTimeOffset(2026, 12, 16, 10, 30, 0, TimeSpan.FromHours(9))),
            },
            Assert.Single(_link.Requests));
    }

    [Theory]
    [InlineData(HostRequestRefusal.UnknownWorkWithoutSource, "unknownContainerWithoutSource")]
    [InlineData(HostRequestRefusal.WorkNotTransportable, "containerNotTransportable")]
    [InlineData(HostRequestRefusal.UnknownKind, "unknownKind")]
    [InlineData(HostRequestRefusal.KindMismatch, "kindMismatch")]
    [InlineData(HostRequestRefusal.DestinationCannotAccept, "destinationCannotAccept")]
    [InlineData(HostRequestRefusal.CarrierNotDecided, "carrierNotDecided")]
    public async Task 断ったわけは入れ物の言葉で答える(HostRequestRefusal reason, string written)
    {
        var host = await StartAsync();
        _link.Answer = new HostRequestRefused(reason);

        using var response = await host.PostAsync("/host/consumables/transports", """{ "commandId": "C-1", "containerId": "P-1", "kind": "BLADE", "destination": { "kind": "station", "serialNumber": "ST0001" } }""");

        await HostEndpointHost.AssertJsonAsync(HttpStatusCode.OK, $$"""{ "result": "refused", "reason": "{{written}}" }""", response);
    }

    [Theory]
    [InlineData("""{ "commandId": "C-1", "containerId": "P-1", "destination": { "kind": "station", "serialNumber": "ST0001" } }""")]
    [InlineData("""{ "commandId": "C-1", "containerId": "P-1", "kind": "BLADE", "destination": { "kind": "loader", "serialNumber": "LD0001" } }""")]
    [InlineData("""{ "commandId": "C-1", "kind": "BLADE", "destination": { "kind": "station", "serialNumber": "ST0001" } }""")]
    public async Task 読めない頼みは渡さずに400で断る(string json)
    {
        var host = await StartAsync();

        using var response = await host.PostAsync("/host/consumables/transports", json);

        await HostEndpointHost.AssertJsonAsync(HttpStatusCode.BadRequest, """{ "result": "refused", "reason": "unreadable" }""", response);
        Assert.Empty(_link.Requests);
    }

    [Fact]
    public async Task 取りやめと外へ出た知らせを渡して結果を答える()
    {
        var host = await StartAsync();
        _link.TakenOutResult = HostTakenOutResult.UnknownWork;

        using var canceled = await host.PostAsync("/host/consumables/cancellations", """{ "commandId": "C-1" }""");
        using var removed = await host.PostAsync("/host/consumables/removals", """{ "containerId": "P-1" }""");

        await HostEndpointHost.AssertJsonAsync(HttpStatusCode.OK, """{ "result": "canceled" }""", canceled);
        await HostEndpointHost.AssertJsonAsync(HttpStatusCode.OK, """{ "result": "unknownContainer" }""", removed);
        Assert.Equal([C1], _link.Cancels);
        Assert.Equal([P1], _link.TakenOut);
    }

    [Fact]
    public async Task 今ある搬送と入れ物の所在の一覧を答える()
    {
        var host = await StartAsync();
        _link.TransportList = [new HostContainerTransportStatus(C1, P1, Blade, HostWorkPlace.Of(St1), HostWorkPlace.Of(Aa1), HostTransportProgress.Loaded, HostWaitingReason.NotWaiting)];
        _link.Locations = [new HostContainerLocation(P1, Blade, HostWorkPlace.Agv), new HostContainerLocation(new ContainerId("P-2"), Blade, HostWorkPlace.Of(St1))];

        using var transports = await host.GetAsync("/host/consumables/transports");
        using var locations = await host.GetAsync("/host/consumables/locations");

        await HostEndpointHost.AssertJsonAsync(
            HttpStatusCode.OK,
            """
            { "transports": [ { "commandId": "C-1", "containerId": "P-1", "kind": "BLADE",
              "source": { "kind": "station", "serialNumber": "ST0001" }, "destination": { "kind": "device", "serialNumber": "AA0001" }, "progress": "loaded" } ] }
            """,
            transports);
        await HostEndpointHost.AssertJsonAsync(
            HttpStatusCode.OK,
            """{ "containers": [ { "containerId": "P-1", "kind": "BLADE", "place": { "kind": "agv" } }, { "containerId": "P-2", "kind": "BLADE", "place": { "kind": "station", "serialNumber": "ST0001" } } ] }""",
            locations);
    }

    [Fact]
    public async Task 消耗品が上位と連携していなければ消耗品の窓口は409で断り連携しているほうの窓口はそのまま使える()
    {
        var host = await StartAsync(consumablesLinked: false, worksLinked: true);

        using var consumables = await host.PostAsync("/host/consumables/transports", """{ "commandId": "C-1" }""");
        using var works = await host.GetAsync("/host/works/transports");

        await HostEndpointHost.AssertJsonAsync(HttpStatusCode.Conflict, """{ "result": "refused", "reason": "notLinked" }""", consumables);
        Assert.Equal(HttpStatusCode.OK, works.StatusCode);
    }

    [Fact]
    public async Task 消耗品だけが連携していればAGVの一覧と全体の状態は消耗品の窓口が答えワークの窓口は409で断る()
    {
        var host = await StartAsync();
        _link.Operation = HostOperationState.Started;

        using var status = await host.GetAsync("/host/status");
        using var agvs = await host.GetAsync("/host/agvs");
        using var works = await host.GetAsync("/host/works/transports");

        await HostEndpointHost.AssertJsonAsync(HttpStatusCode.OK, """{ "operation": "started" }""", status);
        await HostEndpointHost.AssertJsonAsync(HttpStatusCode.OK, """{ "agvs": [] }""", agvs);
        await HostEndpointHost.AssertJsonAsync(HttpStatusCode.Conflict, """{ "result": "refused", "reason": "notLinked" }""", works);
    }

    [Fact]
    public async Task キーが合わなければ消耗品の窓口も中身を読まずに401で断る()
    {
        var host = await StartAsync();

        using var response = await host.PostAsync("/host/consumables/transports", """{ "commandId": "C-1" }""", key: "wrong");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Empty(_link.Requests);
    }
}

/// <summary>上位との連携の窓口（消耗品）の偽物。返す答えをテストで決められ、窓口が渡してきた頼みを覚えておく。</summary>
internal sealed class FakeHostConsumableLink : IHostConsumableLink
{
    public HostRequestAnswer Answer { get; set; } = new HostRequestAccepted(HostWaitingReason.NotWaiting);

    public HostCancelResult CancelResult { get; set; } = HostCancelResult.Canceled;

    public HostTakenOutResult TakenOutResult { get; set; } = HostTakenOutResult.Removed;

    public IReadOnlyList<HostContainerTransportStatus> TransportList { get; set; } = [];

    public IReadOnlyList<HostContainerLocation> Locations { get; set; } = [];

    public HostOperationState Operation { get; set; } = HostOperationState.Stopped;

    public List<HostContainerTransportRequest> Requests { get; } = [];

    public List<HostCommandId> Cancels { get; } = [];

    public List<ContainerId> TakenOut { get; } = [];

    public Task<HostRequestAnswer> RequestTransportAsync(HostContainerTransportRequest request, CancellationToken cancellationToken)
    {
        Requests.Add(request);
        return Task.FromResult(Answer);
    }

    public Task<HostCancelResult> CancelAsync(HostCommandId command, CancellationToken cancellationToken)
    {
        Cancels.Add(command);
        return Task.FromResult(CancelResult);
    }

    public Task<HostTakenOutResult> ReportTakenOutAsync(ContainerId container, CancellationToken cancellationToken)
    {
        TakenOut.Add(container);
        return Task.FromResult(TakenOutResult);
    }

    public IReadOnlyList<HostContainerTransportStatus> Transports() => TransportList;

    public IReadOnlyList<HostContainerLocation> ContainerLocations() => Locations;

    public IReadOnlyList<HostAgvStatus> Agvs() => [];

    public HostSystemStatus SystemStatus() => new(Operation);
}
