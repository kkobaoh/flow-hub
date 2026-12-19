using FlowHub.Routing.Contracts;
using FlowHub.Traffic.Contracts;

namespace FlowHub.Traffic.Application;

/// <summary>
/// 交通整理の公開の形の速さ（<see cref="AgvMotion"/>）を、ルーティングに頼むときの形に写す（ルーティングの型は、交通整理の中だけで使う）。
/// </summary>
internal static class AgvMotionMapping
{
    public static MotionProfile ToMotionProfile(this AgvMotion motion)
    {
        ArgumentNullException.ThrowIfNull(motion);
        return new MotionProfile(motion.ForwardSpeedMmPerSecond, motion.BackwardSpeedMmPerSecond, motion.RotationSpeedDegreesPerSecond);
    }
}
