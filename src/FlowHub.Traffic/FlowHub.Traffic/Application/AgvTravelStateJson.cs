using System.Text.Json;
using FlowHub.Map.Contracts;
using FlowHub.Routing.Contracts;
using FlowHub.Traffic.Domain;

namespace FlowHub.Traffic.Application;

/// <summary>
/// 走行の写し（<see cref="AgvTravelState"/>）と、残す先（<see cref="Contracts.IAgvTravelStore"/>）に置く文字列（JSON）の間の写し。
/// 文字列の形は、ここだけで決める。
/// </summary>
internal static class AgvTravelStateJson
{
    private static readonly JsonSerializerOptions Options = new() { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };

    public static string Write(AgvTravelState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        var dto = new TravelDto
        {
            Position = state.Position is { } position ? PoseDto.Of(position) : null,
            Reserved = [.. state.Reserved.Select(panel => panel.Value)],
            Active = state.Active is { } active
                ? new ActiveDto
                {
                    Number = active.Number,
                    Commands = [.. active.Section.Commands.Select(CommandDto.Of)],
                    Panels = [.. active.Section.Panels.Select(panel => panel.Value)],
                    End = PoseDto.Of(active.Section.End),
                    Remaining = [.. active.Remaining.Select(CommandDto.Of)],
                }
                : null,
            StaleBelow = state.StaleBelow,
            LastAccepted = state.LastAccepted is { } last
                ? new CompletionDto { Number = last.Number, Direction = last.Direction?.ToString(), Arrived = last.Arrived?.Value }
                : null,
        };
        return JsonSerializer.Serialize(dto, Options);
    }

    /// <exception cref="InvalidOperationException">読めない文字列のとき（残す先が壊れている）。</exception>
    public static AgvTravelState Read(string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);
        var dto = JsonSerializer.Deserialize<TravelDto>(json, Options) ?? throw new InvalidOperationException("残しておいた走行を読めません。");
        return new AgvTravelState(
            dto.Position?.ToPose(),
            [.. dto.Reserved.Select(panel => new PanelId(panel))],
            dto.Active is { } active
                ? new ActiveSectionState(
                    active.Number,
                    new TravelSection([.. active.Commands.Select(c => c.ToCommand())], [.. active.Panels.Select(panel => new PanelId(panel))], active.End.ToPose()),
                    [.. active.Remaining.Select(c => c.ToCommand())])
                : null,
            dto.StaleBelow,
            dto.LastAccepted is { } last
                ? new CompletedStep(last.Number, last.Direction is { } direction ? Enum.Parse<MoveDirection>(direction) : null, last.Arrived is { } arrived ? new PanelId(arrived) : null)
                : null);
    }

    private sealed class TravelDto
    {
        public PoseDto? Position { get; set; }

        public List<string> Reserved { get; set; } = [];

        public ActiveDto? Active { get; set; }

        public long StaleBelow { get; set; }

        public CompletionDto? LastAccepted { get; set; }
    }

    private sealed class PoseDto
    {
        public string Node { get; set; } = string.Empty;

        public int Heading { get; set; }

        public static PoseDto Of(Pose pose) => new() { Node = pose.NodeId, Heading = pose.Heading };

        public Pose ToPose() => new(Node, Heading);
    }

    private sealed class ActiveDto
    {
        public long Number { get; set; }

        public List<CommandDto> Commands { get; set; } = [];

        public List<string> Panels { get; set; } = [];

        public PoseDto End { get; set; } = new();

        public List<CommandDto> Remaining { get; set; } = [];
    }

    private sealed class CompletionDto
    {
        public long Number { get; set; }

        public string? Direction { get; set; }

        public string? Arrived { get; set; }
    }

    private sealed class CommandDto
    {
        public string Kind { get; set; } = string.Empty;

        public int? DistanceMm { get; set; }

        public string? To { get; set; }

        public bool? Special { get; set; }

        public int? Heading { get; set; }

        public static CommandDto Of(TravelCommand command) => command switch
        {
            ForwardCommand forward => new() { Kind = "forward", DistanceMm = forward.DistanceMm, To = forward.To.Value, Special = forward.Special },
            BackwardCommand backward => new() { Kind = "backward", DistanceMm = backward.DistanceMm, To = backward.To.Value, Special = backward.Special },
            RotateCommand rotate => new() { Kind = "rotate", Heading = rotate.Heading },
            FreeRotateCommand free => new() { Kind = "freeRotate", Heading = free.Heading },
            RotateSpecialCommand special => new() { Kind = "rotateSpecial", Heading = special.Heading },
            _ => throw new InvalidOperationException($"想定していない走行のコマンドです：{command}"),
        };

        public TravelCommand ToCommand() => Kind switch
        {
            "forward" => new ForwardCommand(Required(DistanceMm), new PanelId(Required(To)), Special ?? false),
            "backward" => new BackwardCommand(Required(DistanceMm), new PanelId(Required(To)), Special ?? false),
            "rotate" => new RotateCommand(Required(Heading)),
            "freeRotate" => new FreeRotateCommand(Required(Heading)),
            "rotateSpecial" => new RotateSpecialCommand(Required(Heading)),
            _ => throw new InvalidOperationException($"残しておいた走行のコマンドの種類を読めません：{Kind}"),
        };

        private T Required<T>(T? value)
            where T : struct =>
            value ?? throw new InvalidOperationException($"残しておいた走行のコマンド（{nameof(Kind)}={Kind}）に、要る値がありません。");

        private string Required(string? value) =>
            value ?? throw new InvalidOperationException($"残しておいた走行のコマンド（{nameof(Kind)}={Kind}）に、要る値がありません。");
    }
}
