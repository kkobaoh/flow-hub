using FlowHub.Dispatching.Contracts;
using FlowHub.Works.Domain;

namespace FlowHub.Works.Tests;

public class CompletedWorkTransfersTests
{
    [Fact]
    public void 完了を受けた搬送は決めた件数まで覚えそれより古いものは忘れる()
    {
        var completed = new CompletedWorkTransfers(capacity: 2);

        completed.Add(new TransportId(1));
        completed.Add(new TransportId(2));
        completed.Add(new TransportId(2)); // 重ねて覚えても、1件
        Assert.True(completed.Contains(new TransportId(1)));

        completed.Add(new TransportId(3));

        Assert.False(completed.Contains(new TransportId(1)));
        Assert.True(completed.Contains(new TransportId(2)));
        Assert.True(completed.Contains(new TransportId(3)));
    }

    [Fact]
    public void 覚える件数は1以上にする()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new CompletedWorkTransfers(0));
    }
}