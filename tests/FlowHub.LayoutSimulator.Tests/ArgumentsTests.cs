namespace FlowHub.LayoutSimulator.Tests;

public sealed class ArgumentsTests
{
    [Fact]
    public void シナリオのファイルと報告のフォルダとログの指定を読む()
    {
        Assert.True(Arguments.TryParse(["a.json", "--out", "reports", "--verbose", "b.json"], out var arguments));

        Assert.Equal(["a.json", "b.json"], arguments.Paths);
        Assert.Equal("reports", arguments.OutputDirectory);
        Assert.True(arguments.Verbose);
    }

    [Fact]
    public void 報告のフォルダを書かなければ今のフォルダにする()
    {
        Assert.True(Arguments.TryParse(["a.json"], out var arguments));

        Assert.Equal(".", arguments.OutputDirectory);
        Assert.False(arguments.Verbose);
    }

    [Fact]
    public void シナリオがないかフォルダのないoutか知らない引数なら読めない()
    {
        Assert.False(Arguments.TryParse([], out _));
        Assert.False(Arguments.TryParse(["--verbose"], out _));
        Assert.False(Arguments.TryParse(["a.json", "--out"], out _));
        Assert.False(Arguments.TryParse(["a.json", "--fast"], out _));
    }
}
