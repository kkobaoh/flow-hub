using System.Net;
using FlowHub.Equipment.Contracts;
using FlowHub.Gateway.HostSystem;
using FlowHub.HostLink.Contracts;
using FlowHub.Works.Contracts;

namespace FlowHub.Gateway.Tests;

/// <summary>
/// セルとしての窓口の HTTP の口（docs/host-protocol.md「セルとしての窓口」。上位とつなぐインテグレーテッド）。
/// 通信の形（JSON）を、上位との連携の公開の形（<see cref="IHostCellLink"/>）に写して渡す。窓口は、搬送の頼みの窓口と同じキーで守る。
/// </summary>
public sealed class HostCellEndpointsTests : IAsyncDisposable
{
    private static readonly HostCommandId D1 = new("D-1");
    private static readonly WorkId W1 = new("W-1");
    private static readonly RecipeId R1 = new("R1");
    private static readonly WorkSizeId Size12 = new("12インチ");

    private readonly FakeHostCellLink _cell = new();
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

    /// <summary>セルとしての窓口だけを開く（上位とつなぐインテグレーテッド）。<paramref name="cellLinked"/> が偽なら、搬送の頼みの窓口だけを開く（スタンダード）。</summary>
    private async Task<HostEndpointHost> StartAsync(bool cellLinked = true)
    {
        _host = await HostEndpointHost.StartAsync(
            cellLinked ? HostWindow.NotLinked<IHostWorkLink>() : HostWindow.LinkedTo<IHostWorkLink>(_works),
            cellLinked ? HostWindow.LinkedTo<IHostCellLink>(_cell) : HostWindow.NotLinked<IHostCellLink>(),
            HostAccessKey.Of(HostEndpointHost.Key),
            _alerts);
        return _host;
    }

    [Fact]
    public async Task 入庫の指定を公開の形に写して渡しその場で当てたと答える()
    {
        var host = await StartAsync();

        using var response = await host.PostAsync("/host/cell/designations", """{ "commandId": "D-1", "workId": "W-1", "recipe": "R1", "size": "12インチ", "priority": 2 }""");

        await HostEndpointHost.AssertJsonAsync(HttpStatusCode.OK, """{ "result": "accepted", "state": "designated" }""", response);
        Assert.Equal(new HostDesignationRequest(D1, W1, R1, Size12, WorkPriority.Rank(2)), Assert.Single(_cell.Designations));
    }

    [Fact]
    public async Task 優先度を省いた指定は順位なしで渡し入庫を待って覚えたと答える()
    {
        var host = await StartAsync();
        _cell.Answer = new HostDesignationAccepted(HostDesignationState.AwaitingEntry);

        using var response = await host.PostAsync("/host/cell/designations", """{ "commandId": "D-1", "workId": "W-1", "recipe": "R1", "size": "12インチ", "priority": null }""");

        await HostEndpointHost.AssertJsonAsync(HttpStatusCode.OK, """{ "result": "accepted", "state": "awaitingEntry" }""", response);
        Assert.Equal(new HostDesignationRequest(D1, W1, R1, Size12, WorkPriority.None), Assert.Single(_cell.Designations));
    }

    [Theory]
    [InlineData(HostDesignationRefusal.CommandIdReused, "commandIdReused")]
    [InlineData(HostDesignationRefusal.DesignatedOnScreen, "designatedOnScreen")]
    [InlineData(HostDesignationRefusal.RecipeNotFound, "recipeNotFound")]
    [InlineData(HostDesignationRefusal.SizeNotFound, "sizeNotFound")]
    [InlineData(HostDesignationRefusal.AlreadyDesignated, "alreadyDesignated")]
    [InlineData(HostDesignationRefusal.InputFormMismatch, "inputFormMismatch")]
    [InlineData(HostDesignationRefusal.OutputFormMismatch, "outputFormMismatch")]
    [InlineData(HostDesignationRefusal.EntrySourceNotLoader, "entrySourceNotLoader")]
    [InlineData(HostDesignationRefusal.TemporaryWorkId, "temporaryWorkId")]
    public async Task 断った指定は状態コード200でわけを答える(HostDesignationRefusal reason, string text)
    {
        var host = await StartAsync();
        _cell.Answer = new HostDesignationRefused(reason);

        using var response = await host.PostAsync("/host/cell/designations", """{ "commandId": "D-1", "workId": "W-1", "recipe": "R1", "size": "12インチ" }""");

        await HostEndpointHost.AssertJsonAsync(HttpStatusCode.OK, $$"""{ "result": "refused", "reason": "{{text}}" }""", response);
    }

    [Theory]
    [InlineData("""{ "commandId": "D-1", "workId": "W-1", "size": "12インチ" }""")] // レシピがない
    [InlineData("""{ "commandId": "D-1", "workId": "W-1", "recipe": "R1" }""")] // サイズがない
    [InlineData("""{ "commandId": "D-1", "workId": " ", "recipe": "R1", "size": "12インチ" }""")]
    [InlineData("""{ "workId": "W-1", "recipe": "R1", "size": "12インチ" }""")]
    [InlineData("""{ "commandId": "D-1", "workId": "W-1", "recipe": "R1", "size": "12インチ", "priority": 0 }""")]
    [InlineData("""{ "commandId": "D-1", "workId": "W-1", "recipe": "R1", "size": "12インチ", "priority": "高い" }""")]
    [InlineData("""{ "commandId": "D-1", "workId": "0123456789012345678901234567890123456789012345678901234567890123456789012345678901234567890123456789X", "recipe": "R1", "size": "12インチ" }""")] // 100 文字を超える
    [InlineData("""[1, 2]""")]
    [InlineData("""こわれた JSON""")]
    public async Task 読めない指定は渡さずに400で断って知らせる(string body)
    {
        var host = await StartAsync();

        using var response = await host.PostAsync("/host/cell/designations", body);

        await HostEndpointHost.AssertJsonAsync(HttpStatusCode.BadRequest, """{ "result": "refused", "reason": "unreadable" }""", response);
        Assert.Empty(_cell.Designations);
        Assert.Equal(("POST /host/cell/designations", body), Assert.Single(_alerts.UnreadableHost));
    }

    [Theory]
    [InlineData(HostDesignationCancelResult.Canceled, "canceled")]
    [InlineData(HostDesignationCancelResult.NotDesignated, "notDesignated")]
    [InlineData(HostDesignationCancelResult.AlreadyMoving, "alreadyMoving")]
    [InlineData(HostDesignationCancelResult.DesignatedOnScreen, "designatedOnScreen")]
    public async Task 指定の取り消しを渡して結果を答える(HostDesignationCancelResult result, string text)
    {
        var host = await StartAsync();
        _cell.CancelResult = result;

        using var response = await host.PostAsync("/host/cell/designations/cancellations", """{ "workId": "W-1" }""");

        await HostEndpointHost.AssertJsonAsync(HttpStatusCode.OK, $$"""{ "result": "{{text}}" }""", response);
        Assert.Equal(W1, Assert.Single(_cell.Cancels));
    }

    [Theory]
    [InlineData("""{ "workId": "W-1", "priority": 1 }""", 1, HostPriorityChangeResult.Saved, "saved")]
    [InlineData("""{ "workId": "W-1" }""", null, HostPriorityChangeResult.WorkNotFound, "workNotFound")] // 省いたら、順位なしに変える
    [InlineData("""{ "workId": "W-1", "priority": null }""", null, HostPriorityChangeResult.NotDesignated, "notDesignated")]
    public async Task 優先度の変更を渡して結果を答える(string body, int? rank, HostPriorityChangeResult result, string text)
    {
        var host = await StartAsync();
        _cell.PriorityResult = result;

        using var response = await host.PostAsync("/host/cell/works/priority", body);

        await HostEndpointHost.AssertJsonAsync(HttpStatusCode.OK, $$"""{ "result": "{{text}}" }""", response);
        Assert.Equal((W1, rank is { } r ? WorkPriority.Rank(r) : WorkPriority.None), Assert.Single(_cell.Priorities));
    }

    [Fact]
    public async Task 読めない取り消しと優先度の変更は400で断って知らせる()
    {
        var host = await StartAsync();

        using var cancel = await host.PostAsync("/host/cell/designations/cancellations", """{ "work": "W-1" }""");
        using var priority = await host.PostAsync("/host/cell/works/priority", """{ "workId": "W-1", "priority": -1 }""");

        Assert.Equal((HttpStatusCode.BadRequest, HttpStatusCode.BadRequest), (cancel.StatusCode, priority.StatusCode));
        Assert.Empty(_cell.Cancels);
        Assert.Empty(_cell.Priorities);
        Assert.Equal(2, _alerts.UnreadableHost.Count);
    }

    [Theory]
    [InlineData(HostStartResult.Accepted, "accepted")]
    [InlineData(HostStartResult.StoppedByPerson, "stoppedOnScreen")]
    [InlineData(HostStartResult.MapPublishing, "mapPublishing")]
    [InlineData(HostStartResult.MapNeedsRepublish, "mapNeedsRepublish")]
    [InlineData(HostStartResult.MapNotPublished, "mapNotPublished")]
    public async Task 運転のスタートを渡して結果を答える(HostStartResult result, string text)
    {
        var host = await StartAsync();
        _cell.StartResult = result;

        using var response = await host.PostAsync("/host/cell/operation/start", "");

        await HostEndpointHost.AssertJsonAsync(HttpStatusCode.OK, $$"""{ "result": "{{text}}" }""", response);
        Assert.Equal(1, _cell.Starts);
    }

    [Fact]
    public async Task 運転の停止を渡して受けたと答える()
    {
        var host = await StartAsync();

        using var response = await host.PostAsync("/host/cell/operation/stop", "{}");

        await HostEndpointHost.AssertJsonAsync(HttpStatusCode.OK, """{ "result": "accepted" }""", response);
        Assert.Equal(1, _cell.Stops);
    }

    [Fact]
    public async Task ワークの一覧を所在と進み具合と入庫の前に覚えた指定つきで答える()
    {
        var host = await StartAsync();
        _cell.WorkList =
        [
            new HostCellWork(W1, HostPlace.Of(HostPlaceKind.Device, "FR0001"), HostCellWorkState.Processing, new HostCellDesignated(R1, Size12, WorkPriority.Rank(3), 0, 2)),
            new HostCellWork(new WorkId("W-2"), HostPlace.Of(HostPlaceKind.Loader, "LD0001"), HostCellWorkState.AwaitingDesignation, HostCellRecipeProgress.NotDesignated),
            new HostCellWork(new WorkId("W-3"), HostPlace.Unknown, HostCellWorkState.Lost, new HostCellDesignated(R1, Size12, WorkPriority.None, 1, 2)),
        ];
        _cell.Pending = [new HostCellPendingDesignation(D1, new WorkId("W-9"), R1, Size12, WorkPriority.Rank(1), DateTimeOffset.UnixEpoch), new HostCellPendingDesignation(new HostCommandId("D-2"), new WorkId("W-8"), R1, Size12, WorkPriority.None, DateTimeOffset.UnixEpoch)];

        using var response = await host.GetAsync("/host/cell/works");

        await HostEndpointHost.AssertJsonAsync(
            HttpStatusCode.OK,
            """
            {
              "works": [
                { "workId": "W-1", "place": { "kind": "device", "serialNumber": "FR0001" }, "state": "processing", "recipe": "R1", "size": "12インチ", "priority": 3, "completedSteps": 0, "totalSteps": 2 },
                { "workId": "W-2", "place": { "kind": "loader", "serialNumber": "LD0001" }, "state": "awaitingDesignation" },
                { "workId": "W-3", "place": { "kind": "unknown" }, "state": "lost", "recipe": "R1", "size": "12インチ", "completedSteps": 1, "totalSteps": 2 }
              ],
              "pendingDesignations": [
                { "commandId": "D-1", "workId": "W-9", "recipe": "R1", "size": "12インチ", "priority": 1 },
                { "commandId": "D-2", "workId": "W-8", "recipe": "R1", "size": "12インチ" }
              ]
            }
            """,
            response);
    }

    [Theory]
    [InlineData(HostCellWorkState.WaitingForTransport, "waitingForTransport")]
    [InlineData(HostCellWorkState.InTransport, "inTransport")]
    [InlineData(HostCellWorkState.ProcessingFinished, "processingFinished")]
    [InlineData(HostCellWorkState.NeedsCheck, "needsCheck")]
    [InlineData(HostCellWorkState.ReadyToExit, "readyToExit")]
    public async Task ワークの様子の名前(HostCellWorkState state, string text)
    {
        var host = await StartAsync();
        _cell.WorkList = [new HostCellWork(W1, HostPlace.Agv, state, HostCellRecipeProgress.NotDesignated)];

        using var response = await host.GetAsync("/host/cell/works");

        await HostEndpointHost.AssertJsonAsync(HttpStatusCode.OK, $$"""{ "works": [{ "workId": "W-1", "place": { "kind": "agv" }, "state": "{{text}}" }], "pendingDesignations": [] }""", response);
    }

    [Fact]
    public async Task 装置の様子と全体の状態を答える()
    {
        var host = await StartAsync();
        _cell.DeviceList = [new HostCellDevice(new DeviceSerialNumber("DC0001"), true, []), new HostCellDevice(new DeviceSerialNumber("FR0001"), false, [W1])];

        using var devices = await host.GetAsync("/host/cell/devices");
        await HostEndpointHost.AssertJsonAsync(
            HttpStatusCode.OK,
            """{ "devices": [{ "serialNumber": "DC0001", "accepting": true, "works": [] }, { "serialNumber": "FR0001", "accepting": false, "works": ["W-1"] }] }""",
            devices);

        _cell.Hold = HostOperationHold.StoppedByPerson;
        using var byPerson = await host.GetAsync("/host/cell/status");
        await HostEndpointHost.AssertJsonAsync(HttpStatusCode.OK, """{ "operation": "stopped", "stoppedBy": "screen" }""", byPerson);

        _cell.Hold = HostOperationHold.StoppedByHost;
        using var byHost = await host.GetAsync("/host/cell/status");
        await HostEndpointHost.AssertJsonAsync(HttpStatusCode.OK, """{ "operation": "stopped", "stoppedBy": "host" }""", byHost);

        _cell.Hold = HostOperationHold.Running;
        using var running = await host.GetAsync("/host/cell/status");
        await HostEndpointHost.AssertJsonAsync(HttpStatusCode.OK, """{ "operation": "started" }""", running);

        using var agvs = await host.GetAsync("/host/cell/agvs");
        await HostEndpointHost.AssertJsonAsync(HttpStatusCode.OK, """{ "agvs": [] }""", agvs);
    }

    [Fact]
    public async Task 上位とつなぐインテグレーテッドでは搬送の頼みの窓口は連携していないと断りセルとしての窓口は受ける()
    {
        var host = await StartAsync();

        using var transport = await host.PostAsync("/host/works/transports", """{ "commandId": "C-1", "workId": "W-1", "destination": { "kind": "device", "serialNumber": "FR0001" } }""");
        using var locations = await host.GetAsync("/host/works/locations");
        using var oldStatus = await host.GetAsync("/host/status");
        using var status = await host.GetAsync("/host/cell/status");

        await HostEndpointHost.AssertJsonAsync(HttpStatusCode.Conflict, """{ "result": "refused", "reason": "notLinked" }""", transport);
        Assert.Equal((HttpStatusCode.Conflict, HttpStatusCode.Conflict, HttpStatusCode.OK), (locations.StatusCode, oldStatus.StatusCode, status.StatusCode));
    }

    [Fact]
    public async Task スタンダードとコネクテッドではセルとしての窓口は連携していないと断り搬送の頼みの窓口は受ける()
    {
        var host = await StartAsync(cellLinked: false);

        using var designation = await host.PostAsync("/host/cell/designations", """{ "commandId": "D-1", "workId": "W-1", "recipe": "R1", "size": "12インチ" }""");
        using var start = await host.PostAsync("/host/cell/operation/start", "");
        using var works = await host.GetAsync("/host/cell/works");
        using var transports = await host.GetAsync("/host/works/transports");

        await HostEndpointHost.AssertJsonAsync(HttpStatusCode.Conflict, """{ "result": "refused", "reason": "notLinked" }""", designation);
        Assert.Equal((HttpStatusCode.Conflict, HttpStatusCode.Conflict, HttpStatusCode.OK), (start.StatusCode, works.StatusCode, transports.StatusCode));
        Assert.Empty(_cell.Designations);
        Assert.Equal(0, _cell.Starts);
    }

    [Fact]
    public async Task キーが合わなければセルとしての窓口も401で断って知らせる()
    {
        var host = await StartAsync();

        using var wrong = await host.PostAsync("/host/cell/designations", """{ "commandId": "D-1", "workId": "W-1", "recipe": "R1", "size": "12インチ" }""", key: "wrong");
        using var missing = await host.GetAsync("/host/cell/works", key: null);

        Assert.Equal((HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized), (wrong.StatusCode, missing.StatusCode));
        Assert.Empty(_cell.Designations);
        Assert.Equal(["POST /host/cell/designations", "GET /host/cell/works"], _alerts.KeyRejected);
    }
}

/// <summary>セルとしての窓口の偽物。返す答えをテストで決められ、窓口が渡してきた頼みを覚えておく。</summary>
internal sealed class FakeHostCellLink : IHostCellLink
{
    public HostDesignationAnswer Answer { get; set; } = new HostDesignationAccepted(HostDesignationState.Designated);

    public HostDesignationCancelResult CancelResult { get; set; } = HostDesignationCancelResult.Canceled;

    public HostPriorityChangeResult PriorityResult { get; set; } = HostPriorityChangeResult.Saved;

    public HostStartResult StartResult { get; set; } = HostStartResult.Accepted;

    public HostOperationHold Hold { get; set; } = HostOperationHold.Running;

    public IReadOnlyList<HostCellWork> WorkList { get; set; } = [];

    public IReadOnlyList<HostCellPendingDesignation> Pending { get; set; } = [];

    public IReadOnlyList<HostCellDevice> DeviceList { get; set; } = [];

    public List<HostDesignationRequest> Designations { get; } = [];

    public List<WorkId> Cancels { get; } = [];

    public List<(WorkId Work, WorkPriority Priority)> Priorities { get; } = [];

    public int Starts { get; private set; }

    public int Stops { get; private set; }

    public Task<HostDesignationAnswer> DesignateAsync(HostDesignationRequest request, CancellationToken cancellationToken)
    {
        Designations.Add(request);
        return Task.FromResult(Answer);
    }

    public Task<HostDesignationCancelResult> CancelDesignationAsync(WorkId work, CancellationToken cancellationToken)
    {
        Cancels.Add(work);
        return Task.FromResult(CancelResult);
    }

    public Task<HostPriorityChangeResult> ChangePriorityAsync(WorkId work, WorkPriority priority, CancellationToken cancellationToken)
    {
        Priorities.Add((work, priority));
        return Task.FromResult(PriorityResult);
    }

    public Task<HostStartResult> StartOperationAsync(CancellationToken cancellationToken)
    {
        Starts++;
        return Task.FromResult(StartResult);
    }

    public Task StopOperationAsync(CancellationToken cancellationToken)
    {
        Stops++;
        return Task.CompletedTask;
    }

    public IReadOnlyList<HostCellWork> Works() => WorkList;

    public IReadOnlyList<HostCellPendingDesignation> PendingDesignations() => Pending;

    public IReadOnlyList<HostCellDevice> Devices() => DeviceList;

    public IReadOnlyList<HostAgvStatus> Agvs() => [];

    public HostCellStatus Status() => new(Hold);
}
