namespace FlowHub.AgvSimulator;

/// <summary>前進か後退か。</summary>
internal enum MoveDirection
{
    Forward,
    Backward,
}

/// <summary>動作コマンドの中の動作（docs/agv-protocol.md「動作」）。</summary>
internal abstract record MotionStep;

/// <summary>前進・後退（特殊なものも含む）。次の十字のラインまでの距離と、移動先のパネル。</summary>
internal sealed record MoveStep(MoveDirection Direction, int DistanceMm, string Panel) : MotionStep;

/// <summary>その場での回転（角度を指定したもの、特殊なものも含む）。回転後の絶対角度。</summary>
internal sealed record RotateStep(int Heading) : MotionStep;

/// <summary>システムから受け取ったコマンド（docs/agv-protocol.md「コマンドの種類」）。</summary>
internal abstract record AgvCommand(long Number);

internal sealed record MotionCommand(long Number, IReadOnlyList<MotionStep> Steps) : AgvCommand(Number);

internal sealed record EmergencyStopCommand(long Number) : AgvCommand(Number);

internal sealed record AlarmClearCommand(long Number) : AgvCommand(Number);

internal sealed record PositionResetCommand(long Number, string Panel, int Heading) : AgvCommand(Number);

internal sealed record LowerCarrierCommand(long Number, int? HeightMm) : AgvCommand(Number);

internal sealed record RaiseCarrierCommand(long Number) : AgvCommand(Number);

/// <summary>AGV のエラーの種類（docs/agv-protocol.md「エラーの通知」のうち、シミュレーターが出すもの）。</summary>
internal enum AgvErrorKind
{
    ServerRequestedStop,
    BatteryDepleted,
}

/// <summary>
/// システムへ送る通知（docs/agv-protocol.md「通知」）。JSON にそのまま書く形で、使わない項目は null（JSON に出さない）。
/// </summary>
internal sealed record AgvNotification(
    string Type,
    long? Number = null,
    string? Direction = null,
    string? Panel = null,
    int? Heading = null,
    int? HeightMm = null,
    string? Kind = null,
    int? Percent = null,
    bool? Charging = null)
{
    public static AgvNotification MotionReceived(long number) => new("motionReceived", number);

    public static AgvNotification Moved(long number, MoveDirection direction, string panel) =>
        new("moved", number, Direction: direction switch
        {
            MoveDirection.Forward => "forward",
            MoveDirection.Backward => "backward",
            _ => throw new ArgumentOutOfRangeException(nameof(direction), direction, "知らない向きです。"),
        }, Panel: panel);

    public static AgvNotification Rotated(long number, int heading) => new("rotated", number, Heading: heading);

    public static AgvNotification CarrierLowered(long number) => new("carrierLowered", number);

    public static AgvNotification CarrierRaised(long number) => new("carrierRaised", number);

    public static AgvNotification CarrierHeightMeasured(long number, int heightMm) => new("carrierHeightMeasured", number, HeightMm: heightMm);

    public static AgvNotification AlarmCleared(long number) => new("alarmCleared", number);

    public static AgvNotification PositionResetCompleted(long number) => new("positionResetCompleted", number);

    public static AgvNotification Error(AgvErrorKind kind) => new("error", Kind: kind switch
    {
        AgvErrorKind.ServerRequestedStop => "serverRequestedStop",
        AgvErrorKind.BatteryDepleted => "batteryDepleted",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "知らないエラーです。"),
    });

    /// <summary>充電残量と、充電しているか（docs/agv-protocol.md「充電残量の通知」）。</summary>
    public static AgvNotification Battery(int percent, bool Charging) => new("battery", Percent: percent, Charging: Charging);
}
