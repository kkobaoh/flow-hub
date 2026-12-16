using System.Text.Json;
using System.Text.Json.Nodes;
using FlowHub.Map;
using FlowHub.Map.Contracts;
using FlowHub.Traffic;
using FlowHub.Traffic.Contracts;

namespace FlowHub.Gateway.Agv;

/// <summary>
/// AGV とやり取りする JSON の形式（docs/agv-protocol.md）への変換と読み取り。
/// </summary>
internal static class AgvMessages
{
    private static readonly Dictionary<string, AgvReportedError> ErrorKinds = new(StringComparer.Ordinal)
    {
        ["crossMissed"] = AgvReportedError.CrossMissed,
        ["crossFalselyDetected"] = AgvReportedError.CrossFalselyDetected,
        ["bumperPressed"] = AgvReportedError.BumperPressed,
        ["communicationLost"] = AgvReportedError.CommunicationLost,
        ["batteryDepleted"] = AgvReportedError.BatteryDepleted,
        ["motorDriverError"] = AgvReportedError.MotorDriverError,
        ["hardwareError"] = AgvReportedError.HardwareError,
        ["serverRequestedStop"] = AgvReportedError.ServerRequestedStop,
    };

    /// <summary>コマンドを取りに来た GET への応答。</summary>
    public static JsonObject Commands(IEnumerable<AgvOutgoingCommand> commands) =>
        new() { ["commands"] = new JsonArray([.. commands.Select(Command)]) };

    /// <summary>位置を取りに来た GET への応答。</summary>
    public static JsonObject Position(AgvLinkPosition position) =>
        new() { ["panel"] = position.Panel.Value, ["heading"] = position.Heading.Degrees };

    private static JsonObject Command(AgvOutgoingCommand command)
    {
        var json = new JsonObject { ["number"] = command.Number };
        switch (command)
        {
            case AgvMotionCommand motion:
                json["type"] = "motion";
                json["steps"] = new JsonArray([.. motion.Steps.Select(Step)]);
                break;
            case AgvEmergencyStopCommand:
                json["type"] = "emergencyStop";
                break;
            case AgvAlarmClearCommand:
                json["type"] = "alarmClear";
                break;
            case AgvPositionResetCommand reset:
                json["type"] = "positionReset";
                json["panel"] = reset.Panel.Value;
                json["heading"] = reset.Heading.Degrees;
                break;
            case AgvLowerCarrierCommand lower:
                json["type"] = "lowerCarrier";
                if (lower.Height is LowerCarrierTo { HeightMm: var height })
                {
                    json["heightMm"] = height;
                }

                break;
            case AgvRaiseCarrierCommand:
                json["type"] = "raiseCarrier";
                break;
            default:
                throw new InvalidOperationException($"未知のコマンドです：{command.GetType().Name}");
        }

        return json;
    }

    private static JsonObject Step(AgvStep step) => step switch
    {
        AgvForwardStep forward => new JsonObject { ["action"] = forward.Special ? "forward_special" : "forward", ["distanceMm"] = forward.DistanceMm, ["panel"] = forward.To.Value },
        AgvBackwardStep backward => new JsonObject { ["action"] = backward.Special ? "backward_special" : "backward", ["distanceMm"] = backward.DistanceMm, ["panel"] = backward.To.Value },
        AgvRotateStep rotate => new JsonObject { ["action"] = "rotate", ["heading"] = rotate.Heading.Degrees },
        AgvFreeRotateStep free => new JsonObject { ["action"] = "rotate_free", ["heading"] = free.Heading.Degrees },
        AgvRotateSpecialStep special => new JsonObject { ["action"] = "rotate_special", ["heading"] = special.Heading.Degrees },
        _ => throw new InvalidOperationException($"未知の動作です：{step.GetType().Name}"),
    };

    /// <summary>
    /// 通知の JSON を読み取る。形式が読めない（知らない種類、項目が足りない、壊れた内容）ときは null。
    /// </summary>
    public static AgvReport? ParseNotification(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            return document.RootElement.ValueKind == JsonValueKind.Object ? ParseNotification(document.RootElement) : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static AgvReport? ParseNotification(JsonElement json)
    {
        // 連番は、どの通知にも添えられる（添えていなければ、連番なし。添えてあって読めなければ、通知ごと読めない）
        if (SequenceOf(json) is not { } sequence)
        {
            return null;
        }

        var type = String(json, "type");
        AgvReport? report = type switch
        {
            "error" => String(json, "kind") is { } kind && ErrorKinds.TryGetValue(kind, out var errorKind) ? new AgvErrorReport(errorKind) : null,
            "battery" => Int(json, "percent") is { } percent && percent is >= 0 and <= 100 && ChargingOf(json) is { } charging ? new AgvBatteryReport(percent) { Charging = charging } : null,
            _ => Long(json, "number") is { } number ? ParseCompletion(json, type, number) : null,
        };
        return report is null ? null : report with { Sequence = sequence };
    }

    /// <summary>通知の連番（<c>sequence</c>。1 以上の整数）。なければ連番なし、添えてあって読めなければ null。</summary>
    private static AgvReportSequence? SequenceOf(JsonElement json)
    {
        if (!json.TryGetProperty("sequence", out var value))
        {
            return AgvReportSequence.NotNumbered;
        }

        return value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number) && number >= 1 ? AgvReportSequence.Of(number) : null;
    }

    private static AgvReport? ParseCompletion(JsonElement json, string? type, long number) => type switch
    {
        "motionReceived" => new AgvMotionReceivedReport(number),
        "moved" => Direction(String(json, "direction")) is { } direction && String(json, "panel") is { } panel && !string.IsNullOrWhiteSpace(panel)
            ? new AgvMovedReport(number, direction, new PanelId(panel))
            : null,
        "rotated" => Int(json, "heading") is { } heading && heading is >= 0 and < 360 ? new AgvRotatedReport(number, new Heading(heading)) : null,
        "carrierLowered" => new AgvCarrierLoweredReport(number),
        "carrierRaised" => new AgvCarrierRaisedReport(number),
        "carrierHeightMeasured" => Int(json, "heightMm") is { } height && height > 0 ? new AgvCarrierHeightMeasuredReport(number, height) : null,
        "alarmCleared" => new AgvAlarmClearedReport(number),
        "positionResetCompleted" => new AgvPositionResetCompletedReport(number),
        _ => null,
    };

    private static AgvMoveDirection? Direction(string? direction) => direction switch
    {
        "forward" => AgvMoveDirection.Forward,
        "backward" => AgvMoveDirection.Backward,
        _ => null,
    };

    private static string? String(JsonElement json, string name) =>
        json.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static long? Long(JsonElement json, string name) =>
        json.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number) ? number : null;

    private static int? Int(JsonElement json, string name) =>
        json.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) ? number : null;

    /// <summary>充電残量の通知に添えた、充電しているか（省略できる。真偽でなければ読めない＝null）。</summary>
    private static AgvChargingReport? ChargingOf(JsonElement json) =>
        !json.TryGetProperty("charging", out var value) ? AgvChargingReport.NotReported
        : value.ValueKind switch
        {
            JsonValueKind.True => AgvChargingReport.Charging,
            JsonValueKind.False => AgvChargingReport.NotCharging,
            _ => null,
        };
}
