namespace FlowHub.AgvSimulator.Tests;

public sealed class AgvWireTests
{
    [Fact]
    public void コマンドの応答を読む()
    {
        const string json = """
            { "commands": [
              { "number": 12, "type": "motion", "steps": [
                { "action": "forward", "distanceMm": 800, "panel": "B" },
                { "action": "backward_special", "distanceMm": 600, "panel": "S" },
                { "action": "rotate", "heading": 90 },
                { "action": "rotate_free", "heading": 45 },
                { "action": "rotate_special", "heading": 180 }
              ] },
              { "number": 13, "type": "emergencyStop" },
              { "number": 14, "type": "alarmClear" },
              { "number": 15, "type": "positionReset", "panel": "A", "heading": 270 },
              { "number": 16, "type": "lowerCarrier" },
              { "number": 17, "type": "lowerCarrier", "heightMm": 80 },
              { "number": 18, "type": "raiseCarrier" }
            ] }
            """;

        var batch = AgvWire.ReadCommands(json);

        Assert.Equal(18, batch.LastNumber);
        Assert.Empty(batch.Warnings);
        Assert.Equal(7, batch.Commands.Count);
        var motion = Assert.IsType<MotionCommand>(batch.Commands[0]);
        Assert.Equal(
            [new MoveStep(MoveDirection.Forward, 800, "B"), new MoveStep(MoveDirection.Backward, 600, "S"), new RotateStep(90), new RotateStep(45), new RotateStep(180)],
            motion.Steps);
        Assert.Equal(
            [new EmergencyStopCommand(13), new AlarmClearCommand(14), new PositionResetCommand(15, "A", 270), new LowerCarrierCommand(16, null), new LowerCarrierCommand(17, 80), new RaiseCarrierCommand(18)],
            batch.Commands.Skip(1));
    }

    [Fact]
    public void 空の応答は番号を進めない()
    {
        var batch = AgvWire.ReadCommands("""{ "commands": [] }""");

        Assert.Empty(batch.Commands);
        Assert.Null(batch.LastNumber);
    }

    [Fact]
    public void 知らないコマンドや動作は警告を残して飛ばし番号は進める()
    {
        const string json = """
            { "commands": [
              { "number": 3, "type": "dance" },
              { "number": 4, "type": "motion", "steps": [ { "action": "jump" } ] },
              { "number": 5, "type": "raiseCarrier" }
            ] }
            """;

        var batch = AgvWire.ReadCommands(json);

        Assert.Equal([new RaiseCarrierCommand(5)], batch.Commands);
        Assert.Equal(5, batch.LastNumber);
        Assert.Equal(2, batch.Warnings.Count);
    }

    [Fact]
    public void 位置の応答を読む()
    {
        Assert.Equal(new AgvPosition("A", 90), AgvWire.ReadPosition("""{ "panel": "A", "heading": 90 }"""));
    }

    [Theory]
    [InlineData("moved")]
    [InlineData("battery")]
    [InlineData("error")]
    public void 通知はcamelCaseで使わない項目を出さずに書く(string type)
    {
        var (notification, expected) = type switch
        {
            "moved" => (AgvNotification.Moved(12, MoveDirection.Forward, "B"), """{"type":"moved","number":12,"direction":"forward","panel":"B"}"""),
            "battery" => (AgvNotification.Battery(57, Charging: true), """{"type":"battery","percent":57,"charging":true}"""),
            "error" => (AgvNotification.Error(AgvErrorKind.ServerRequestedStop), """{"type":"error","kind":"serverRequestedStop"}"""),
            _ => throw new ArgumentOutOfRangeException(nameof(type)),
        };

        Assert.Equal(expected, AgvWire.Write(notification));
    }
}
