namespace FlowHub.Traffic.Contracts;

/// <summary>
/// AGV の動きの速さ（AGV の種類ごと）。移動にかかる時間の計算に使う。
/// ルーティングの型を交通整理の外へ出さないための、交通整理の自前の型（docs/domain/traffic.md「経路の求め方」。2026-12-17 に決定）。
/// </summary>
public sealed record AgvMotion
{
    public AgvMotion(double ForwardSpeedMmPerSecond, double BackwardSpeedMmPerSecond, double RotationSpeedDegreesPerSecond)
    {
        this.ForwardSpeedMmPerSecond = ForwardSpeedMmPerSecond;
        this.BackwardSpeedMmPerSecond = BackwardSpeedMmPerSecond;
        this.RotationSpeedDegreesPerSecond = RotationSpeedDegreesPerSecond;
    }

    /// <summary>前進の速さ（mm/秒）。正の値。</summary>
    public double ForwardSpeedMmPerSecond { get; init => field = Positive(value); }

    /// <summary>後退の速さ（mm/秒）。正の値。</summary>
    public double BackwardSpeedMmPerSecond { get; init => field = Positive(value); }

    /// <summary>回転の速さ（度/秒）。正の値。</summary>
    public double RotationSpeedDegreesPerSecond { get; init => field = Positive(value); }

    private static double Positive(double value, [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(value))] string? paramName = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value, paramName);
        return value;
    }
}
