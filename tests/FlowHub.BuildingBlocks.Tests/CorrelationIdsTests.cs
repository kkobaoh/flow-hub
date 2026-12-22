using FlowHub.BuildingBlocks.Contracts;

namespace FlowHub.BuildingBlocks.Tests;

/// <summary>一連の流れの ID（相関 ID）の書き方のテスト。</summary>
public class CorrelationIdsTests
{
    [Fact]
    public void 流れの名前と鍵をコロンでつなぐ()
    {
        Assert.Equal("transport:42", CorrelationIds.Of("transport", 42));
        Assert.Equal("plate:FR0001:A1", CorrelationIds.Of("plate", "FR0001", "A1"));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("has:colon")]
    public void 流れの名前は空やコロンを断る(string flow)
    {
        Assert.ThrowsAny<ArgumentException>(() => CorrelationIds.Of(flow, 1));
    }

    [Fact]
    public void 鍵がないか空の鍵は断る()
    {
        Assert.Throws<ArgumentException>(() => CorrelationIds.Of("transport"));
        Assert.Throws<ArgumentException>(() => CorrelationIds.Of("transport", " "));
        Assert.Throws<ArgumentNullException>(() => CorrelationIds.Of("transport", (object)null!));
    }
}
