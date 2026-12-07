using FlowHub.Traffic.Contracts;

namespace FlowHub.Traffic.Tests;

public class AgvSerialNumberTests
{
    [Fact]
    public void 同じ値のIDは等しい()
    {
        Assert.Equal(new AgvSerialNumber("AG0001"), new AgvSerialNumber("AG0001"));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void 空のIDは作れない(string value)
    {
        Assert.Throws<ArgumentException>(() => new AgvSerialNumber(value));
    }

    [Fact]
    public void 文字列にするとIDの値になる()
    {
        Assert.Equal("AG0001", new AgvSerialNumber("AG0001").ToString());
    }
}
