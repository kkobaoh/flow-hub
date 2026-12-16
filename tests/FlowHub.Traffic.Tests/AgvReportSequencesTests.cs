using FlowHub.Traffic.Contracts;
using FlowHub.Traffic.Domain;

namespace FlowHub.Traffic.Tests;

/// <summary>
/// 通知の連番の覚え（docs/agv-protocol.md「通知の連番」）の判断の表。
/// </summary>
public sealed class AgvReportSequencesTests
{
    private static AgvReportSequence Seq(long value) => AgvReportSequence.Of(value);

    [Fact]
    public void 充電残量は新しい連番だけを受け同じ連番は重なり古い連番は古いとする()
    {
        var (first, after) = AgvReportSequences.None.JudgeBattery(Seq(5));

        Assert.Equal(SequenceVerdict.Accepted, first);
        Assert.Equal(SequenceVerdict.Duplicate, after.JudgeBattery(Seq(5)).Verdict);
        Assert.Equal(SequenceVerdict.Stale, after.JudgeBattery(Seq(4)).Verdict);
        Assert.Equal(SequenceVerdict.Accepted, after.JudgeBattery(Seq(6)).Verdict);
    }

    [Fact]
    public void エラーを解いた通知より前に送られたエラーは古いとする()
    {
        var cleared = AgvReportSequences.None.JudgeError(Seq(3)).Next.Cleared(Seq(7));

        Assert.Equal(SequenceVerdict.Stale, cleared.JudgeError(Seq(6)).Verdict);
        Assert.Equal(SequenceVerdict.Duplicate, cleared.JudgeError(Seq(3)).Verdict);
        Assert.Equal(SequenceVerdict.Accepted, cleared.JudgeError(Seq(8)).Verdict);
    }

    [Fact]
    public void 連番のない通知はいつも受け覚えを変えない()
    {
        var current = AgvReportSequences.None.JudgeBattery(Seq(5)).Next;

        Assert.Equal((SequenceVerdict.Accepted, current), current.JudgeBattery(AgvReportSequence.NotNumbered));
        Assert.Equal((SequenceVerdict.Accepted, current), current.JudgeError(AgvReportSequence.NotNumbered));
        Assert.Equal(current, current.Cleared(AgvReportSequence.NotNumbered));
    }

    [Fact]
    public void 連番が1の通知はAGVが数え直したとして覚えを捨てて受ける()
    {
        var current = AgvReportSequences.None.JudgeBattery(Seq(300)).Next.Cleared(Seq(301));

        var (battery, afterBattery) = current.JudgeBattery(Seq(1));
        Assert.Equal(SequenceVerdict.Accepted, battery);
        Assert.Equal(new AgvReportSequences(1, 0, 0), afterBattery);
        Assert.Equal(SequenceVerdict.Accepted, current.JudgeError(Seq(1)).Verdict);
    }
}
