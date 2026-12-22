using System.Net;
using System.Text.Json.Nodes;
using FlowHub.Map;
using FlowHub.Map.Contracts;
using FlowHub.Traffic;
using FlowHub.Traffic.Contracts;
using FlowHub.Gateway.Agv;

namespace FlowHub.Gateway.Tests;

/// <summary>
/// AGV との通信の HTTP の窓口（docs/agv-protocol.md）のテスト。ローカルにサーバーを立てて、HTTP で確かめる。
/// 交通整理は偽物（<see cref="FakeAgvLink"/>）にして、窓口だけの分岐と、通信の形の写しを確かめる。待つ時間は、手で進める時計で確かめる。
/// </summary>
public sealed class AgvEndpointsTests : IAsyncDisposable
{
    private static readonly AgvSerialNumber Agv = new("AG0001");
    private static readonly PanelId A = new("A");
    private static readonly PanelId B = new("B");
    private static readonly PanelId T = new("T");
    private static readonly DateTimeOffset Start = new(2026, 12, 10, 9, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan CommandWait = TimeSpan.FromSeconds(25);
    private static readonly CancellationToken None = CancellationToken.None;

    private readonly FakeAgvLink _traffic = new();
    private readonly WaitingClock _clock = new(Start);
    private readonly RecordingAlerts _alerts = new();
    private AgvEndpointHost? _host;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        if (_host is not null)
        {
            await _host.DisposeAsync();
        }
    }

    /// <summary>
    /// サーバーを立てる。コマンドがないときに待つ時間は25秒で、時計を進めないかぎり過ぎない。
    /// </summary>
    private async Task<AgvEndpointHost> StartAsync()
    {
        _host = await AgvEndpointHost.StartAsync(_traffic, CommandWait, _clock, _alerts);
        return _host;
    }

    private static void AssertJson(string expected, JsonNode? actual) => AgvEndpointHost.AssertJson(expected, actual);

    // ---- コマンドを取りに来る ----

    [Theory]
    [InlineData("/agv/%20/commands?lastReceived=-1", "GET")]
    [InlineData("/agv/%20/position", "GET")]
    [InlineData("/agv/%20/notifications", "POST")]
    public async Task URLのAGVのシリアルナンバーが空白だけなら形の誤りとして400で断る(string path, string method)
    {
        var host = await StartAsync();
        using var request = new HttpRequestMessage(new HttpMethod(method), new Uri(path, UriKind.Relative))
        {
            Content = method == "POST" ? new StringContent("""{ "type": "battery", "percent": 50 }""", System.Text.Encoding.UTF8, "application/json") : null,
        };

        using var response = await host.Client.SendAsync(request, Token);

        Assert.Equal(System.Net.HttpStatusCode.BadRequest, response.StatusCode); // 例外の 500 にしない（推奨で決定 2026-12-17）
        Assert.Empty(_traffic.Contacts);
    }

    [Fact]
    public async Task 位置リセットのコマンドを番号とパネルと角度で返す()
    {
        var host = await StartAsync();
        _traffic.Offer(new AgvPositionResetCommand(1, A, new Heading(90)));

        var commands = await host.CommandsAsync(-1);

        AssertJson("""[{ "number": 1, "type": "positionReset", "panel": "A", "heading": 90 }]""", commands);
    }

    [Fact]
    public async Task 前回受け取った番号を交通整理に渡してそのAGVのコマンドを取り出す()
    {
        var host = await StartAsync();
        _traffic.Offer(new AgvEmergencyStopCommand(4), new AgvAlarmClearCommand(5));

        var commands = await host.CommandsAsync(4);

        AssertJson("""[{ "number": 5, "type": "alarmClear" }]""", commands);
        Assert.Equal([Agv], _traffic.Contacts);
        Assert.Equal([(Agv, 4L)], _traffic.Taken);
    }

    [Fact]
    public async Task コマンドがなければ待ってから空の配列を返す()
    {
        var host = await StartAsync();

        var polling = host.CommandsAsync(1);
        await _clock.WaitStartedAsync(Token);
        _clock.Advance(CommandWait - TimeSpan.FromSeconds(1));
        var beforeDeadline = polling.IsCompleted;
        var takenBeforeDeadline = _traffic.Taken.Count;
        _clock.Advance(TimeSpan.FromSeconds(1));
        var commands = await polling;

        Assert.False(beforeDeadline); // 期限までは返さない
        Assert.Equal(1, takenBeforeDeadline);
        AssertJson("[]", commands);
        Assert.Equal([(Agv, 1L), (Agv, 1L)], _traffic.Taken); // 期限が来たら、もう一度だけ確かめて、空を返す
    }

    [Fact]
    public async Task 待っている間にコマンドができたらすぐに返す()
    {
        var host = await StartAsync();

        var polling = host.CommandsAsync(1);
        await _clock.WaitStartedAsync(Token);
        _traffic.Offer(new AgvMotionCommand(2, [new AgvForwardStep(800, B, Special: false)]));
        var commands = await polling;

        AssertJson("""[{ "number": 2, "type": "motion", "steps": [{ "action": "forward", "distanceMm": 800, "panel": "B" }] }]""", commands);
        Assert.Equal(Start, _clock.GetUtcNow()); // 時計は進めていない（期限を待たずに返した）
    }

    [Fact]
    public async Task 待っている間に変化があってもコマンドがなければ期限まで待ち続ける()
    {
        var host = await StartAsync();

        var polling = host.CommandsAsync(1);
        await _clock.WaitStartedAsync(Token);
        _clock.Advance(TimeSpan.FromSeconds(10));
        _traffic.Offer(); // 変化はあったが、渡すコマンドはない
        await _clock.WaitStartedAsync(Token);
        _clock.Advance(TimeSpan.FromSeconds(14));
        var beforeDeadline = polling.IsCompleted;
        _clock.Advance(TimeSpan.FromSeconds(1));
        var commands = await polling;

        Assert.False(beforeDeadline); // 待ち直しても、期限は最初に決めた25秒のまま
        AssertJson("[]", commands);
    }

    [Fact]
    public async Task 種類の決まっていないAGVにはコマンドを取り出さず待つ時間を過ぎたら空の配列を返す()
    {
        _traffic.Contact = AgvLinkContact.Unconfigured;
        _traffic.Offer(new AgvEmergencyStopCommand(1));
        var host = await StartAsync();

        var polling = host.CommandsAsync(-1);
        await _clock.WaitStartedAsync(Token);
        _clock.Advance(CommandWait - TimeSpan.FromSeconds(1));
        var beforeDeadline = polling.IsCompleted;
        _clock.Advance(TimeSpan.FromSeconds(1));
        var commands = await polling;

        Assert.False(beforeDeadline);
        AssertJson("[]", commands);
        Assert.Equal([Agv], _traffic.Contacts);
        Assert.Empty(_traffic.Taken);
    }

    [Fact]
    public async Task 後退の動作を返す()
    {
        var host = await StartAsync();
        _traffic.Offer(new AgvMotionCommand(2, [new AgvBackwardStep(800, A, Special: false)]));

        var commands = await host.CommandsAsync(1);

        AssertJson("""[{ "number": 2, "type": "motion", "steps": [{ "action": "backward", "distanceMm": 800, "panel": "A" }] }]""", commands);
    }

    [Fact]
    public async Task 回転の動作を返す()
    {
        var host = await StartAsync();
        _traffic.Offer(new AgvMotionCommand(2, [new AgvRotateStep(new Heading(0))]));

        var commands = await host.CommandsAsync(1);

        AssertJson("""[{ "number": 2, "type": "motion", "steps": [{ "action": "rotate", "heading": 0 }] }]""", commands);
    }

    [Fact]
    public async Task 角度を指定した回転の動作を返す()
    {
        var host = await StartAsync();
        _traffic.Offer(new AgvMotionCommand(2, [new AgvFreeRotateStep(new Heading(45))]));

        var commands = await host.CommandsAsync(1);

        AssertJson("""[{ "number": 2, "type": "motion", "steps": [{ "action": "rotate_free", "heading": 45 }] }]""", commands);
    }

    [Fact]
    public void 特殊な前進と後退と回転の動作の形()
    {
        var steps = new AgvStep[] { new AgvForwardStep(800, B, Special: true), new AgvBackwardStep(800, T, Special: true), new AgvRotateSpecialStep(new Heading(215)) };

        var json = AgvMessages.Commands([new AgvMotionCommand(5, steps)]);

        AssertJson(
            """[{ "number": 5, "type": "motion", "steps": [{ "action": "forward_special", "distanceMm": 800, "panel": "B" }, { "action": "backward_special", "distanceMm": 800, "panel": "T" }, { "action": "rotate_special", "heading": 215 }] }]""",
            json["commands"]);
    }

    [Fact]
    public async Task キャリアと緊急停止とアラームクリアのコマンドを返す()
    {
        var host = await StartAsync();

        _traffic.Offer(new AgvLowerCarrierCommand(2, CarrierLowering.To(120)));
        AssertJson("""[{ "number": 2, "type": "lowerCarrier", "heightMm": 120 }]""", await host.CommandsAsync(1));

        _traffic.Offer(new AgvEmergencyStopCommand(3));
        AssertJson("""[{ "number": 3, "type": "emergencyStop" }]""", await host.CommandsAsync(2));

        _traffic.Offer(new AgvAlarmClearCommand(4));
        AssertJson("""[{ "number": 4, "type": "alarmClear" }]""", await host.CommandsAsync(3));
    }

    [Fact]
    public async Task 高さが決まっていなければキャリアを下げるコマンドに高さを入れずキャリアを上げるコマンドも返す()
    {
        var host = await StartAsync();

        _traffic.Offer(new AgvLowerCarrierCommand(2, CarrierLowering.Measure));
        AssertJson("""[{ "number": 2, "type": "lowerCarrier" }]""", await host.CommandsAsync(1));

        _traffic.Offer(new AgvRaiseCarrierCommand(3));
        AssertJson("""[{ "number": 3, "type": "raiseCarrier" }]""", await host.CommandsAsync(2));
    }

    [Theory]
    [InlineData("")]
    [InlineData("?lastReceived=abc")]
    [InlineData("?lastReceived=-2")]
    public async Task 前回受け取った番号がないか読めなければ400を返す(string query)
    {
        var host = await StartAsync();

        using var response = await host.Client.GetAsync(new Uri($"/agv/AG0001/commands{query}", UriKind.Relative), None);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(_traffic.Contacts); // 交通整理には、来たことも伝えない
        Assert.Empty(_traffic.Taken);
    }

    // ---- 位置を取りに来る ----

    [Fact]
    public async Task 最後に把握していた位置を返す()
    {
        _traffic.Position = new AgvLinkPositionAnswer.Known(new AgvLinkPosition(B, new Heading(180)));
        var host = await StartAsync();

        using var response = await host.PositionAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        AssertJson("""{ "panel": "B", "heading": 180 }""", JsonNode.Parse(await response.Content.ReadAsStringAsync(None)));
        Assert.Equal([Agv], _traffic.Contacts);
        Assert.Equal([Agv], _traffic.PositionsAsked);
    }

    [Fact]
    public async Task 位置がわからなければ204を返す()
    {
        _traffic.Position = AgvLinkPositionAnswer.Unknown;
        var host = await StartAsync();

        using var response = await host.PositionAsync();

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal([Agv], _traffic.PositionsAsked);
    }

    [Fact]
    public async Task 種類の決まっていないAGVの位置は問い合わせずに204を返す()
    {
        _traffic.Contact = AgvLinkContact.Unconfigured;
        _traffic.Position = new AgvLinkPositionAnswer.Known(new AgvLinkPosition(B, new Heading(180)));
        var host = await StartAsync();

        using var response = await host.PositionAsync();

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal([Agv], _traffic.Contacts);
        Assert.Empty(_traffic.PositionsAsked);
    }

    // ---- 通知 ----

    [Fact]
    public async Task 登録されていないAGVの通知には404を返す()
    {
        _traffic.SenderKind = AgvLinkSender.Unknown;
        var host = await StartAsync();

        using var notification = await host.NotifyAsync("""{ "type": "battery", "percent": 50 }""", agv: "AGV-X");

        Assert.Equal(HttpStatusCode.NotFound, notification.StatusCode);
        Assert.Empty(_traffic.Reports);
        Assert.Empty(_traffic.Contacts); // 通知では、登録しない
    }

    [Fact]
    public async Task 種類の決まっていないAGVの通知は受けて無視する()
    {
        _traffic.SenderKind = AgvLinkSender.Unconfigured;
        var host = await StartAsync();

        using var notification = await host.NotifyAsync("""{ "type": "battery", "percent": 50 }""");
        using var unreadable = await host.NotifyAsync("not json");

        Assert.Equal(HttpStatusCode.NoContent, notification.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, unreadable.StatusCode); // 中身は読まない
        Assert.Empty(_traffic.Reports);
        Assert.Empty(_alerts.Unreadable);
    }

    /// <summary>通知の JSON と、交通整理に渡す形。</summary>
    public static TheoryData<string, AgvReport> Notifications => new()
    {
        { """{ "type": "motionReceived", "number": 2 }""", new AgvMotionReceivedReport(2) },
        { """{ "type": "moved", "number": 2, "direction": "forward", "panel": "B" }""", new AgvMovedReport(2, AgvMoveDirection.Forward, new PanelId("B")) },
        { """{ "type": "moved", "number": 3, "direction": "backward", "panel": "A" }""", new AgvMovedReport(3, AgvMoveDirection.Backward, new PanelId("A")) },
        { """{ "type": "rotated", "number": 9, "heading": 90 }""", new AgvRotatedReport(9, new Heading(90)) },
        { """{ "type": "carrierLowered", "number": 2 }""", new AgvCarrierLoweredReport(2) },
        { """{ "type": "carrierRaised", "number": 3 }""", new AgvCarrierRaisedReport(3) },
        { """{ "type": "carrierHeightMeasured", "number": 2, "heightMm": 135 }""", new AgvCarrierHeightMeasuredReport(2, 135) },
        { """{ "type": "alarmCleared", "number": 3 }""", new AgvAlarmClearedReport(3) },
        { """{ "type": "positionResetCompleted", "number": 1 }""", new AgvPositionResetCompletedReport(1) },
        { """{ "type": "battery", "percent": 57 }""", new AgvBatteryReport(57) },
        { """{ "type": "battery", "percent": 57, "charging": true }""", new AgvBatteryReport(57) { Charging = AgvChargingReport.Charging } },
        { """{ "type": "battery", "percent": 57, "charging": false }""", new AgvBatteryReport(57) { Charging = AgvChargingReport.NotCharging } },
        { """{ "type": "battery", "percent": 0 }""", new AgvBatteryReport(0) },
        { """{ "type": "battery", "percent": 100 }""", new AgvBatteryReport(100) },
        { """{ "type": "error", "kind": "bumperPressed" }""", new AgvErrorReport(AgvReportedError.BumperPressed) },

        // 通知の連番（2026-12-16）：どの通知にも添えられる。添えていなければ、連番なし
        { """{ "type": "error", "kind": "bumperPressed", "sequence": 7 }""", new AgvErrorReport(AgvReportedError.BumperPressed) { Sequence = AgvReportSequence.Of(7) } },
        { """{ "type": "battery", "percent": 57, "sequence": 8 }""", new AgvBatteryReport(57) { Sequence = AgvReportSequence.Of(8) } },
        { """{ "type": "alarmCleared", "number": 3, "sequence": 9 }""", new AgvAlarmClearedReport(3) { Sequence = AgvReportSequence.Of(9) } },
        { """{ "type": "moved", "number": 2, "direction": "forward", "panel": "B", "sequence": 10 }""", new AgvMovedReport(2, AgvMoveDirection.Forward, new PanelId("B")) { Sequence = AgvReportSequence.Of(10) } },
    };

    [Theory]
    [MemberData(nameof(Notifications))]
    public async Task 通知を種類ごとに交通整理の形に写して渡し204を返す(string json, AgvReport expected)
    {
        var host = await StartAsync();

        using var response = await host.NotifyAsync(json);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal([(Agv, expected)], _traffic.Reports);
        Assert.Empty(_alerts.Unreadable);
    }

    [Theory]
    [InlineData("""{ "type": "battery", "percent": 57, "charging": true }""", AgvChargingReport.Charging)]
    [InlineData("""{ "type": "battery", "percent": 57, "charging": false }""", AgvChargingReport.NotCharging)]
    [InlineData("""{ "type": "battery", "percent": 57 }""", AgvChargingReport.NotReported)]
    public async Task 充電残量の通知に添えた充電しているかを交通整理に渡す(string json, AgvChargingReport expected)
    {
        var host = await StartAsync();

        using var response = await host.NotifyAsync(json);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(expected, Assert.IsType<AgvBatteryReport>(Assert.Single(_traffic.Reports).Report).Charging);
    }

    /// <summary>エラーの通知の kind の名前と、交通整理に渡す種類（docs/agv-protocol.md）。</summary>
    private static readonly (string Kind, AgvReportedError Error)[] ErrorKindTable =
    [
        ("crossMissed", AgvReportedError.CrossMissed),
        ("crossFalselyDetected", AgvReportedError.CrossFalselyDetected),
        ("bumperPressed", AgvReportedError.BumperPressed),
        ("communicationLost", AgvReportedError.CommunicationLost),
        ("batteryDepleted", AgvReportedError.BatteryDepleted),
        ("motorDriverError", AgvReportedError.MotorDriverError),
        ("hardwareError", AgvReportedError.HardwareError),
        ("serverRequestedStop", AgvReportedError.ServerRequestedStop),
    ];

    public static TheoryData<string, AgvReportedError> ErrorKinds => [.. ErrorKindTable.Select(row => (row.Kind, row.Error))];

    [Theory]
    [MemberData(nameof(ErrorKinds))]
    public async Task エラーの通知のkindを名前ごとにエラーの種類に写して渡す(string kind, AgvReportedError expected)
    {
        var host = await StartAsync();

        using var response = await host.NotifyAsync($$"""{ "type": "error", "kind": "{{kind}}" }""");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal([(Agv, new AgvErrorReport(expected))], _traffic.Reports);
    }

    [Fact]
    public void AGVが通知してくるエラーの種類はすべてkindの表にある()
    {
        // 種類を足したら、上の表に行を足す（その行は、通信の形の表に名前がないと落ちる）
        Assert.Equal(Enum.GetValues<AgvReportedError>().Order(), ErrorKindTable.Select(row => row.Error).Order());
        Assert.All(ErrorKindTable, row => Assert.Equal(new AgvErrorReport(row.Error), AgvMessages.ParseNotification($$"""{ "type": "error", "kind": "{{row.Kind}}" }""")));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("""{ "type": "unknown", "number": 1 }""")]
    [InlineData("""{ "number": 1 }""")]
    [InlineData("""{ "type": "moved", "direction": "forward", "panel": "B" }""")]
    [InlineData("""{ "type": "moved", "number": 1, "direction": "sideways", "panel": "B" }""")]
    [InlineData("""{ "type": "moved", "number": 1, "direction": "forward" }""")]
    [InlineData("""{ "type": "moved", "number": 1, "direction": "forward", "panel": "  " }""")]
    [InlineData("""{ "type": "rotated", "number": 1, "heading": 360 }""")]
    [InlineData("""{ "type": "carrierHeightMeasured", "number": 1 }""")]
    [InlineData("""{ "type": "carrierHeightMeasured", "number": 1, "heightMm": 0 }""")]
    [InlineData("""{ "type": "carrierHeightMeasured", "number": 1, "heightMm": -5 }""")]
    [InlineData("""{ "type": "error", "kind": "unknown" }""")]
    [InlineData("""{ "type": "battery", "percent": 101 }""")]
    [InlineData("""{ "type": "battery", "percent": "57" }""")]
    [InlineData("""{ "type": "battery", "percent": 57, "charging": "yes" }""")]
    [InlineData("""{ "type": "battery", "percent": 57, "sequence": 0 }""")]
    [InlineData("""{ "type": "battery", "percent": 57, "sequence": -1 }""")]
    [InlineData("""{ "type": "error", "kind": "bumperPressed", "sequence": "7" }""")]
    [InlineData("""{ "type": "motionReceived", "number": 2, "sequence": 1.5 }""")]
    public async Task 形式が読めない通知には400を返す(string json)
    {
        var host = await StartAsync();

        using var response = await host.NotifyAsync(json);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var alert = Assert.Single(_alerts.Unreadable); // 受け付けず、ログに残して知らせる
        Assert.Equal((new AgvSerialNumber("AG0001"), json), (alert.Agv, alert.Body));
        Assert.Empty(_traffic.Reports); // 交通整理には渡さない
    }
}
