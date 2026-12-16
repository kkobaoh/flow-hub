using System.Text.Json;
using System.Text.Json.Serialization;

namespace FlowHub.AgvSimulator;

/// <summary>システムが把握していた AGV の位置。</summary>
internal sealed record AgvPosition(string Panel, int Heading);

/// <summary>
/// コマンドの応答を読んだもの。読めたコマンドと、応答の中で一番大きい番号（読めなかったコマンドも含める。次に取りに行くときに渡す）、読めなかったわけ。
/// </summary>
internal sealed record CommandBatch(IReadOnlyList<AgvCommand> Commands, long? LastNumber, IReadOnlyList<string> Warnings);

/// <summary>
/// AGV との通信の JSON（docs/agv-protocol.md）を読み書きする。読めないコマンドと動作は、警告を残して飛ばす（AGV は止まらない）。
/// </summary>
internal static class AgvWire
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static CommandBatch ReadCommands(string json)
    {
        var response = JsonSerializer.Deserialize<CommandsResponse>(json, Json)
            ?? throw new JsonException("コマンドの応答が空です。");
        var commands = new List<AgvCommand>();
        var warnings = new List<string>();
        long? last = null;
        foreach (var dto in response.Commands ?? [])
        {
            last = Math.Max(last ?? long.MinValue, dto.Number);
            if (ToCommand(dto) is { } command)
            {
                commands.Add(command);
            }
            else
            {
                warnings.Add($"コマンド {dto.Number}（{dto.Type}）を読めないので、飛ばします。");
            }
        }

        return new CommandBatch(commands, last, warnings);
    }

    public static AgvPosition ReadPosition(string json)
    {
        var dto = JsonSerializer.Deserialize<PositionDto>(json, Json);
        return dto is { Panel: { } panel, Heading: { } heading }
            ? new AgvPosition(panel, heading)
            : throw new JsonException($"位置の応答を読めません（{json}）。");
    }

    public static string Write(AgvNotification notification) => JsonSerializer.Serialize(notification, Json);

    /// <summary>通知に、連番（<c>sequence</c>）を添えて書く（docs/agv-protocol.md「通知の連番」）。</summary>
    public static string Write(AgvNotification notification, long sequence)
    {
        var json = JsonSerializer.SerializeToNode(notification, Json)!.AsObject();
        json["sequence"] = sequence;
        return json.ToJsonString(Json);
    }

    private static AgvCommand? ToCommand(CommandDto dto) => dto.Type switch
    {
        "motion" when dto.Steps is { } steps && steps.Select(ToStep).ToArray() is var read && read.All(s => s is not null) =>
            new MotionCommand(dto.Number, [.. read.OfType<MotionStep>()]),
        "emergencyStop" => new EmergencyStopCommand(dto.Number),
        "alarmClear" => new AlarmClearCommand(dto.Number),
        "positionReset" when dto is { Panel: { } panel, Heading: { } heading } => new PositionResetCommand(dto.Number, panel, heading),
        "lowerCarrier" => new LowerCarrierCommand(dto.Number, dto.HeightMm),
        "raiseCarrier" => new RaiseCarrierCommand(dto.Number),
        _ => null,
    };

    private static MotionStep? ToStep(StepDto dto) => dto switch
    {
        { Action: "forward" or "forward_special", DistanceMm: { } distance, Panel: { } panel } => new MoveStep(MoveDirection.Forward, distance, panel),
        { Action: "backward" or "backward_special", DistanceMm: { } distance, Panel: { } panel } => new MoveStep(MoveDirection.Backward, distance, panel),
        { Action: "rotate" or "rotate_free" or "rotate_special", Heading: { } heading } => new RotateStep(heading),
        _ => null,
    };

    private sealed record CommandsResponse(IReadOnlyList<CommandDto>? Commands);

    private sealed record CommandDto(long Number, string? Type, IReadOnlyList<StepDto>? Steps, string? Panel, int? Heading, int? HeightMm);

    private sealed record StepDto(string? Action, int? DistanceMm, string? Panel, int? Heading);

    private sealed record PositionDto(string? Panel, int? Heading);
}
