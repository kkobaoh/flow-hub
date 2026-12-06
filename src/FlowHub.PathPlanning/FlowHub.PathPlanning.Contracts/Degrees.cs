
namespace FlowHub.PathPlanning.Contracts;

/// <summary>
/// 角度（度）の決まり。
/// </summary>
internal static class Degrees
{
    public const int FullCircle = 360;

    public static void ThrowIfOutOfRange(int degrees)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(degrees);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(degrees, FullCircle);
    }
}
