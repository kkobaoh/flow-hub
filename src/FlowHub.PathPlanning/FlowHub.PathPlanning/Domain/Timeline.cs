using FlowHub.PathPlanning.Contracts;

namespace FlowHub.PathPlanning.Domain;

/// <summary>動作の並びに時刻を付けることと、動作のあとの姿勢。</summary>
internal static class Timeline
{
    /// <summary>すでに渡した動作に、時刻を付ける（すぐに続けて行うものとする）。</summary>
    /// <exception cref="ArgumentException">動作が、AGV の位置からつながっていない。</exception>
    public static List<TimedStep> Schedule(AgentPose start, long startTime, IReadOnlyList<AgentAction> actions, AgentMotion motion)
    {
        var steps = new List<TimedStep>();
        var pose = start;
        var time = startTime;
        foreach (var action in actions)
        {
            if (action is MoveAction move && move.From != pose.NodeId || action is RotateAction rotate && rotate.NodeId != pose.NodeId)
            {
                throw new ArgumentException($"すでに渡した動作が、AGV の位置（{pose.NodeId}）からつながっていません。", nameof(actions));
            }

            var end = time + MotionGraph.DurationTicks(action, pose.Heading, motion);
            var step = new TimedStep(action, time, end);
            steps.Add(step);
            pose = After(pose, step);
            time = end;
        }

        return steps;
    }

    /// <summary>動作のあとの姿勢。移動なら行き先のノード（向きはそのまま）、回転なら回転した向き。</summary>
    public static AgentPose After(AgentPose pose, TimedStep step) => step.Action switch
    {
        MoveAction move => new AgentPose(move.To, pose.Heading),
        RotateAction rotate => new AgentPose(rotate.NodeId, rotate.ToHeading),
        _ => throw new InvalidOperationException($"知らない動作です（{step.Action}）。"), // 足し忘れを黙って通さない
    };
}
