using System.Text.Json;
using FlowHub.Map.Contracts;
using FlowHub.Routing.Contracts;
using FlowHub.Traffic.Contracts;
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
            Halt = state.Stage.Halt.ToString(),
            AwaitingAlarmClear = state.Stage.AwaitingAlarmClear,
            AwaitingPositionReset = state.Stage.AwaitingPositionReset,
            Carrier = state.Carrier.State.ToString(),
            CarrierInFlight = state.Carrier.InFlight is { } inFlight ? AgvCommandDto.Of(inFlight) : null,
            CarrierToReissue = state.Carrier.ToReissue is { } reissue ? AgvCommandDto.Of(reissue) : null,
            Pending = [.. state.Pending.Select(PendingDto.Of)],
            PendingControl = state.PendingControl?.ToString(),
        };
        return JsonSerializer.Serialize(dto, Options);
    }

    /// <exception cref="InvalidOperationException">読めない文字列のとき（残す先が壊れている）。</exception>
    public static AgvTravelState Read(string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);
        var dto = JsonSerializer.Deserialize<TravelDto>(json, Options) ?? throw new InvalidOperationException("残しておいた走行を読めません。");
        var active = dto.Active is { } a
            ? new ActiveSectionState(
                a.Number,
                new TravelSection([.. a.Commands.Select(c => c.ToCommand())], [.. a.Panels.Select(panel => new PanelId(panel))], a.End.ToPose()),
                [.. a.Remaining.Select(c => c.ToCommand())])
            : null;
        return new AgvTravelState(
            dto.Position?.ToPose(),
            [.. dto.Reserved.Select(panel => new PanelId(panel))],
            active,
            dto.StaleBelow,
            dto.LastAccepted is { } last
                ? new CompletedStep(last.Number, last.Direction is { } direction ? Enum.Parse<MoveDirection>(direction) : null, last.Arrived is { } arrived ? new PanelId(arrived) : null)
                : null,
            new TravelStageState(dto.Halt is { } halt ? ParseEnum<TravelHalt>(halt) : TravelHalt.None, dto.AwaitingAlarmClear, dto.AwaitingPositionReset),
            new CarrierMemory(dto.Carrier is { } carrier ? ParseEnum<CarrierState>(carrier) : CarrierState.Raised, dto.CarrierInFlight?.ToCommand(), dto.CarrierToReissue?.ToCommand()),
            dto.Pending is { } pending ? [.. pending.Select(p => p.ToPending())] : LegacyPending(active),
            dto.PendingControl is { } control ? ParseEnum<ControlStatus>(control) : null);
    }

    /// <summary>
    /// 待っているコマンドを残す前の形（2026-12-11 より前）で残した走行の、待っているコマンド。
    /// その形では、渡した区間を、AGV に渡したものとして戻していた（AGV が受け取っていなければ、次に取りに来たときに渡す）。
    /// </summary>
    private static IReadOnlyList<PendingCommand> LegacyPending(ActiveSectionState? active) =>
        active is null ? [] : [new PendingCommand(new MotionCommand(active.Number, active.Section.Commands), HandedOut: true, false, false, false)];

    private static T ParseEnum<T>(string value)
        where T : struct, Enum =>
        Enum.TryParse<T>(value, out var parsed) && Enum.IsDefined(parsed)
            ? parsed
            : throw new InvalidOperationException($"残しておいた走行の値を読めません：{value}");

    private sealed class TravelDto
    {
        public PoseDto? Position { get; set; }

        public List<string> Reserved { get; set; } = [];

        public ActiveDto? Active { get; set; }

        public long StaleBelow { get; set; }

        public CompletionDto? LastAccepted { get; set; }

        /// <summary>止まっているか。ない（前の形）なら、止まっていない。</summary>
        public string? Halt { get; set; }

        public long? AwaitingAlarmClear { get; set; }

        public long? AwaitingPositionReset { get; set; }

        /// <summary>キャリアの状態。ない（前の形）なら、上がっている。</summary>
        public string? Carrier { get; set; }

        public AgvCommandDto? CarrierInFlight { get; set; }

        public AgvCommandDto? CarrierToReissue { get; set; }

        /// <summary>待っているコマンド。ない（前の形）なら、<see cref="LegacyPending"/>。</summary>
        public List<PendingDto>? Pending { get; set; }

        /// <summary>切り離しから切り替える先。ない（待っていない、または前の形）なら null。</summary>
        public string? PendingControl { get; set; }
    }

    private sealed class PendingDto
    {
        public AgvCommandDto Command { get; set; } = new();

        public bool HandedOut { get; set; }

        public bool WithdrawIfNotReceived { get; set; }

        public bool ReissueOnWithdraw { get; set; }

        public bool ReleaseOnWithdraw { get; set; }

        public static PendingDto Of(PendingCommand pending) => new()
        {
            Command = AgvCommandDto.Of(pending.Command),
            HandedOut = pending.HandedOut,
            WithdrawIfNotReceived = pending.WithdrawIfNotReceived,
            ReissueOnWithdraw = pending.ReissueOnWithdraw,
            ReleaseOnWithdraw = pending.ReleaseOnWithdraw,
        };

        public PendingCommand ToPending() => new(Command.ToCommand(), HandedOut, WithdrawIfNotReceived, ReissueOnWithdraw, ReleaseOnWithdraw);
    }

    /// <summary>AGV へ渡すコマンド。</summary>
    private sealed class AgvCommandDto
    {
        public string Kind { get; set; } = string.Empty;

        public long Number { get; set; }

        public List<CommandDto>? Steps { get; set; }

        public PoseDto? Position { get; set; }

        public int? HeightMm { get; set; }

        public static AgvCommandDto Of(AgvCommand command) => command switch
        {
            MotionCommand motion => new() { Kind = "motion", Number = motion.Number, Steps = [.. motion.Steps.Select(CommandDto.Of)] },
            EmergencyStopCommand => new() { Kind = "emergencyStop", Number = command.Number },
            AlarmClearCommand => new() { Kind = "alarmClear", Number = command.Number },
            PositionResetCommand reset => new() { Kind = "positionReset", Number = reset.Number, Position = PoseDto.Of(reset.Position) },
            LowerCarrierCommand lower => new() { Kind = "lowerCarrier", Number = lower.Number, HeightMm = lower.HeightMm },
            RaiseCarrierCommand => new() { Kind = "raiseCarrier", Number = command.Number },
            _ => throw new InvalidOperationException($"想定していない AGV へのコマンドです：{command}"),
        };

        public AgvCommand ToCommand() => Kind switch
        {
            "motion" => new MotionCommand(Number, [.. (Steps ?? throw Missing()).Select(c => c.ToCommand())]),
            "emergencyStop" => new EmergencyStopCommand(Number),
            "alarmClear" => new AlarmClearCommand(Number),
            "positionReset" => new PositionResetCommand(Number, (Position ?? throw Missing()).ToPose()),
            "lowerCarrier" => new LowerCarrierCommand(Number, HeightMm),
            "raiseCarrier" => new RaiseCarrierCommand(Number),
            _ => throw new InvalidOperationException($"残しておいた AGV へのコマンドの種類を読めません：{Kind}"),
        };

        private InvalidOperationException Missing() =>
            new($"残しておいた AGV へのコマンド（{nameof(Kind)}={Kind}）に、要る値がありません。");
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
