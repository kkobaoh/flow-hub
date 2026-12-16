using System.Text.Json.Nodes;
using FlowHub.Gateway.HostSystem;
using FlowHub.HostLink.Contracts;
using FlowHub.Works.Contracts;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Time.Testing;

namespace FlowHub.Gateway.Tests;

/// <summary>
/// 上位へ報告を送るポートの本物（docs/host-protocol.md）。設定した上位の URL へ、JSON を POST する。届かなければ例外にする（帳面が送り直す）。
/// </summary>
public sealed class HttpHostReportSinkTests : IAsyncDisposable
{
    private static readonly DateTimeOffset At = new(2026, 12, 14, 9, 0, 5, TimeSpan.Zero);
    private static readonly HostCommandId C1 = new("C-1");
    private static readonly WorkId W1 = new("W-1");

    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 14, 9, 30, 0, TimeSpan.Zero));
    private ReportReceiverHost? _receiver;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        if (_receiver is not null)
        {
            await _receiver.DisposeAsync();
        }
    }

    private async Task<(ReportReceiverHost Receiver, HttpHostReportSink Sink)> StartAsync()
    {
        _receiver = await ReportReceiverHost.StartAsync();
        return (_receiver, new HttpHostReportSink(_receiver.Url, TimeSpan.FromSeconds(10), _time));
    }

    private static void AssertJson(string expected, string actual) =>
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(expected), JsonNode.Parse(actual)), $"期待：{expected}{Environment.NewLine}実際：{actual}");

    private static HostReportContent ContentOf(string kind) => kind switch
    {
        "accepted" => new HostTransportProgressReport(C1, HostTransportProgress.Accepted),
        "waiting" => new HostTransportProgressReport(C1, HostTransportProgress.Waiting, HostWaitingReason.NoAgvForCarrier),
        "location" => new HostWorkLocationReport(W1, HostWorkPlace.Of(HostWorkPlaceKind.Loader, "LD0001"), HostWorkPlace.Agv),
        "mismatch" => new HostIdMismatchReport(C1, W1, new WorkId("W-9")),
        "alarm" => new HostAlarmReport(HostAlarm.AgvContactLost, "AG0001 から 60 秒、何も来ません。"),
        "holdLimit" => new HostAlarmReport(HostAlarm.HoldLimitPassed, "コマンド C-1：待たせる期限を過ぎたので、運びます。"),
        "operation" => new HostOperationReport(HostOperationState.Stopped),
        "entered" => new HostWorkEnteredReport(W1, new FlowHub.Equipment.Contracts.LoaderSerialNumber("LD0001"), HostEntryDesignation.AwaitingDesignation),
        "enteredDesignated" => new HostWorkEnteredReport(W1, new FlowHub.Equipment.Contracts.LoaderSerialNumber("LD0001"), HostEntryDesignation.Designated),
        "designatedByHost" => new HostWorkDesignatedReport(W1, new RecipeId("R1"), HostDesignator.Host),
        "designatedOnScreen" => new HostWorkDesignatedReport(W1, new RecipeId("R1"), HostDesignator.Screen),
        "designationRefused" => new HostDesignationRefusedReport(new HostCommandId("D-1"), W1, HostDesignationRefusal.InputFormMismatch),
        "stepStarted" => new HostProcessStepReport(W1, 1, new FlowHub.Equipment.Contracts.DeviceSerialNumber("FR0001"), HostStepState.Started),
        "stepFinished" => new HostProcessStepReport(W1, 2, new FlowHub.Equipment.Contracts.DeviceSerialNumber("DC0001"), HostStepState.Finished),
        "readyToExit" => new HostWorkReadyToExitReport(W1, new FlowHub.Equipment.Contracts.LoaderSerialNumber("LD0001")),
        "takenOut" => new HostWorkTakenOutReport(W1),
        "renamed" => new HostWorkRenamedReport(new WorkId("TMP-000001"), W1),
        "cellTransport" => new HostCellTransportReport(12, W1, HostTransportProgress.Unloaded),
        "needsCheck" => new HostAlarmReport(HostAlarm.WorkNeedsCheck, "ワーク W-1 が、要確認になりました。"),
        "lost" => new HostAlarmReport(HostAlarm.WorkLost, "ワーク W-1 が、所在不明になりました。"),
        "containerAccepted" => new HostContainerProgressReport(C1, new FlowHub.Consumables.Contracts.ContainerId("P-1"), HostTransportProgress.Accepted),
        "containerWaiting" => new HostContainerProgressReport(C1, new FlowHub.Consumables.Contracts.ContainerId("P-1"), HostTransportProgress.Waiting, HostWaitingReason.OperationStopped),
        "containerLocation" => new HostContainerLocationReport(
            new FlowHub.Consumables.Contracts.ContainerId("P-1"), HostWorkPlace.Of(HostWorkPlaceKind.Station, "ST0001"), HostWorkPlace.Of(HostWorkPlaceKind.Device, "AA0001")),
        "containerMismatch" => new HostContainerIdMismatchReport(C1, new FlowHub.Consumables.Contracts.ContainerId("P-1"), new FlowHub.Consumables.Contracts.ContainerId("P-9")),
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "知らない報告です。"),
    };

    [Theory]
    [InlineData("containerAccepted", """{ "sequence": 7, "at": "2026-12-14T09:00:05.0000000+00:00", "type": "transportProgress", "commandId": "C-1", "containerId": "P-1", "progress": "accepted" }""")]
    [InlineData("containerWaiting", """{ "sequence": 7, "at": "2026-12-14T09:00:05.0000000+00:00", "type": "transportProgress", "commandId": "C-1", "containerId": "P-1", "progress": "waiting", "waiting": "operationStopped" }""")]
    [InlineData("containerLocation", """{ "sequence": 7, "at": "2026-12-14T09:00:05.0000000+00:00", "type": "containerLocation", "containerId": "P-1", "before": { "kind": "station", "serialNumber": "ST0001" }, "after": { "kind": "device", "serialNumber": "AA0001" } }""")]
    [InlineData("containerMismatch", """{ "sequence": 7, "at": "2026-12-14T09:00:05.0000000+00:00", "type": "idMismatch", "commandId": "C-1", "expectedContainerId": "P-1", "reportedContainerId": "P-9" }""")]
    public async Task 消耗品の入れ物の報告もワークと同じ形で入れ物のIDを添えてPOSTする(string kind, string expected)
    {
        var (receiver, sink) = await StartAsync();
        using var disposing = sink;

        await sink.SendAsync(new HostReport(7, At, ContentOf(kind)), Token);

        AssertJson(expected, Assert.Single(receiver.Received).Body);
    }

    [Theory]
    [InlineData("entered", """{ "sequence": 7, "at": "2026-12-14T09:00:05.0000000+00:00", "type": "workEntered", "workId": "W-1", "loader": "LD0001", "designation": "awaitingDesignation" }""")]
    [InlineData("enteredDesignated", """{ "sequence": 7, "at": "2026-12-14T09:00:05.0000000+00:00", "type": "workEntered", "workId": "W-1", "loader": "LD0001", "designation": "designated" }""")]
    [InlineData("designatedByHost", """{ "sequence": 7, "at": "2026-12-14T09:00:05.0000000+00:00", "type": "workDesignated", "workId": "W-1", "recipe": "R1", "by": "host" }""")]
    [InlineData("designatedOnScreen", """{ "sequence": 7, "at": "2026-12-14T09:00:05.0000000+00:00", "type": "workDesignated", "workId": "W-1", "recipe": "R1", "by": "screen" }""")]
    [InlineData("designationRefused", """{ "sequence": 7, "at": "2026-12-14T09:00:05.0000000+00:00", "type": "designationRefused", "commandId": "D-1", "workId": "W-1", "reason": "inputFormMismatch" }""")]
    [InlineData("stepStarted", """{ "sequence": 7, "at": "2026-12-14T09:00:05.0000000+00:00", "type": "processStep", "workId": "W-1", "step": 1, "device": "FR0001", "state": "started" }""")]
    [InlineData("stepFinished", """{ "sequence": 7, "at": "2026-12-14T09:00:05.0000000+00:00", "type": "processStep", "workId": "W-1", "step": 2, "device": "DC0001", "state": "finished" }""")]
    [InlineData("readyToExit", """{ "sequence": 7, "at": "2026-12-14T09:00:05.0000000+00:00", "type": "workReadyToExit", "workId": "W-1", "loader": "LD0001" }""")]
    [InlineData("takenOut", """{ "sequence": 7, "at": "2026-12-14T09:00:05.0000000+00:00", "type": "workTakenOut", "workId": "W-1" }""")]
    [InlineData("renamed", """{ "sequence": 7, "at": "2026-12-14T09:00:05.0000000+00:00", "type": "workRenamed", "previousWorkId": "TMP-000001", "workId": "W-1" }""")]
    [InlineData("cellTransport", """{ "sequence": 7, "at": "2026-12-14T09:00:05.0000000+00:00", "type": "cellTransport", "transportId": 12, "workId": "W-1", "progress": "unloaded" }""")]
    [InlineData("needsCheck", """{ "sequence": 7, "at": "2026-12-14T09:00:05.0000000+00:00", "type": "alarm", "alarm": "workNeedsCheck", "detail": "ワーク W-1 が、要確認になりました。" }""")]
    [InlineData("lost", """{ "sequence": 7, "at": "2026-12-14T09:00:05.0000000+00:00", "type": "alarm", "alarm": "workLost", "detail": "ワーク W-1 が、所在不明になりました。" }""")]
    public async Task セルとしての報告も連番と時刻つきのJSONにしてPOSTする(string kind, string expected)
    {
        var (receiver, sink) = await StartAsync();
        using var disposing = sink;

        await sink.SendAsync(new HostReport(7, At, ContentOf(kind)), Token);

        AssertJson(expected, Assert.Single(receiver.Received).Body);
    }

    [Theory]
    [InlineData("accepted", """{ "sequence": 7, "at": "2026-12-14T09:00:05.0000000+00:00", "type": "transportProgress", "commandId": "C-1", "progress": "accepted" }""")]
    [InlineData("waiting", """{ "sequence": 7, "at": "2026-12-14T09:00:05.0000000+00:00", "type": "transportProgress", "commandId": "C-1", "progress": "waiting", "waiting": "noAgvForCarrier" }""")]
    [InlineData("location", """{ "sequence": 7, "at": "2026-12-14T09:00:05.0000000+00:00", "type": "workLocation", "workId": "W-1", "before": { "kind": "loader", "serialNumber": "LD0001" }, "after": { "kind": "agv" } }""")]
    [InlineData("mismatch", """{ "sequence": 7, "at": "2026-12-14T09:00:05.0000000+00:00", "type": "idMismatch", "commandId": "C-1", "expectedWorkId": "W-1", "reportedWorkId": "W-9" }""")]
    [InlineData("alarm", """{ "sequence": 7, "at": "2026-12-14T09:00:05.0000000+00:00", "type": "alarm", "alarm": "agvContactLost", "detail": "AG0001 から 60 秒、何も来ません。" }""")]
    [InlineData("holdLimit", """{ "sequence": 7, "at": "2026-12-14T09:00:05.0000000+00:00", "type": "alarm", "alarm": "holdLimitPassed", "detail": "コマンド C-1：待たせる期限を過ぎたので、運びます。" }""")]
    [InlineData("operation", """{ "sequence": 7, "at": "2026-12-14T09:00:05.0000000+00:00", "type": "operation", "state": "stopped" }""")]
    public async Task 報告を連番と時刻つきのJSONにして上位のURLへPOSTする(string kind, string expected)
    {
        var (receiver, sink) = await StartAsync();
        using var disposing = sink;

        await sink.SendAsync(new HostReport(7, At, ContentOf(kind)), Token);

        var (body, key) = Assert.Single(receiver.Received);
        AssertJson(expected, body);
        Assert.Null(key); // 窓口のキーは、上位へ送らない
    }

    [Theory]
    [InlineData(HostTransportProgress.AgvAssigned, "agvAssigned")]
    [InlineData(HostTransportProgress.Loaded, "loaded")]
    [InlineData(HostTransportProgress.Unloaded, "unloaded")]
    [InlineData(HostTransportProgress.Completed, "completed")]
    [InlineData(HostTransportProgress.Interrupted, "interrupted")]
    [InlineData(HostTransportProgress.Canceled, "canceled")]
    public async Task 進み具合の名前(HostTransportProgress progress, string written)
    {
        var (receiver, sink) = await StartAsync();
        using var disposing = sink;

        await sink.SendAsync(new HostReport(1, At, new HostTransportProgressReport(C1, progress)), Token);

        Assert.Equal(written, JsonNode.Parse(Assert.Single(receiver.Received).Body)!["progress"]!.GetValue<string>());
    }

    [Theory]
    [InlineData(HostAlarm.TransferOverdue, "transferOverdue")]
    [InlineData(HostAlarm.TransferNotGranted, "transferNotGranted")]
    [InlineData(HostAlarm.TransferGrantFailed, "transferGrantFailed")]
    [InlineData(HostAlarm.AgvError, "agvError")]
    [InlineData(HostAlarm.AgvEmergencyStopped, "agvEmergencyStopped")]
    public async Task 警報の名前(HostAlarm alarm, string written)
    {
        var (receiver, sink) = await StartAsync();
        using var disposing = sink;

        await sink.SendAsync(new HostReport(1, At, new HostAlarmReport(alarm, "わけ")), Token);

        Assert.Equal(written, JsonNode.Parse(Assert.Single(receiver.Received).Body)!["alarm"]!.GetValue<string>());
    }

    [Fact]
    public async Task 中身のない確かめは連番を付けずに今の時刻でPOSTする()
    {
        var (receiver, sink) = await StartAsync();
        using var disposing = sink;

        await sink.CheckAsync(Token);

        AssertJson("""{ "type": "check", "at": "2026-12-14T09:30:00.0000000+00:00" }""", Assert.Single(receiver.Received).Body);
    }

    [Theory]
    [InlineData(StatusCodes.Status200OK)]
    [InlineData(StatusCodes.Status202Accepted)]
    [InlineData(StatusCodes.Status204NoContent)]
    public async Task 成功の状態コードなら届いたとする(int status)
    {
        var (receiver, sink) = await StartAsync();
        using var disposing = sink;
        receiver.Status = status;

        await sink.SendAsync(new HostReport(1, At, new HostOperationReport(HostOperationState.Started)), Token);
        await sink.CheckAsync(Token);

        Assert.Equal(2, receiver.Received.Count);
    }

    [Theory]
    [InlineData(StatusCodes.Status400BadRequest)]
    [InlineData(StatusCodes.Status401Unauthorized)]
    [InlineData(StatusCodes.Status500InternalServerError)]
    [InlineData(StatusCodes.Status503ServiceUnavailable)]
    public async Task 成功でない状態コードなら届かなかったとして例外にする(int status)
    {
        var (receiver, sink) = await StartAsync();
        using var disposing = sink;
        receiver.Status = status;

        var report = await Assert.ThrowsAsync<HttpRequestException>(() => sink.SendAsync(new HostReport(1, At, new HostOperationReport(HostOperationState.Started)), Token));
        var check = await Assert.ThrowsAsync<HttpRequestException>(() => sink.CheckAsync(Token));

        Assert.Contains(status.ToString(System.Globalization.CultureInfo.InvariantCulture), report.Message, StringComparison.Ordinal);
        Assert.Contains(status.ToString(System.Globalization.CultureInfo.InvariantCulture), check.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 上位につながらなければ例外にする()
    {
        var (receiver, sink) = await StartAsync();
        using var disposing = sink;
        await receiver.DisposeAsync(); // 上位が止まっている
        _receiver = null;

        await Assert.ThrowsAsync<HttpRequestException>(() => sink.CheckAsync(Token));
    }

    [Fact]
    public async Task 上位が返事をしなければ待つ時間で切って例外にする()
    {
        var (receiver, sink) = await StartAsync();
        using var disposing = sink;
        receiver.Silent = true;

        var sending = sink.SendAsync(new HostReport(1, At, new HostOperationReport(HostOperationState.Started)), Token);
        while (receiver.Received.Count == 0)
        {
            await Task.Delay(10, Token); // 上位に届く（待つ時間のタイマーは、もう掛かっている）のを待つ
        }

        _time.Advance(TimeSpan.FromSeconds(10));

        var exception = await Assert.ThrowsAsync<TimeoutException>(() => sending);
        Assert.Contains("10", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 呼んだ側が取りやめたら取りやめとして終える()
    {
        var (receiver, sink) = await StartAsync();
        using var disposing = sink;
        receiver.Silent = true;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);

        var sending = sink.CheckAsync(cancellation.Token);
        while (receiver.Received.Count == 0)
        {
            await Task.Delay(10, Token);
        }

        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sending);
    }

    [Theory]
    [InlineData("ftp://mes.example/flowhub")]
    [InlineData("/flowhub/reports")]
    public void 上位のURLはhttpかhttpsの絶対のURLだけを受け付ける(string url)
    {
        Assert.Throws<ArgumentException>(() => new HttpHostReportSink(new Uri(url, UriKind.RelativeOrAbsolute), TimeSpan.FromSeconds(10), _time));
    }

    [Fact]
    public void 待つ時間は0より長くする()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new HttpHostReportSink(new Uri("http://mes.example/flowhub"), TimeSpan.Zero, _time));
    }
}
