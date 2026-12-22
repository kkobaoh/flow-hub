using FlowHub.HostLink.Contracts;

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

    [Fact]
    public void モードを書かなければ今までどおりで上位の役の決まりは既定の3通りの遅れと素朴と賢いの両方()
    {
        Assert.True(Arguments.TryParse(["a.json"], out var arguments));

        Assert.Empty(arguments.WorkModes);
        Assert.Equal([0, 5, 30], arguments.HostDelaySeconds);
        Assert.Equal([false, true], arguments.HostChecksVacancy);
        Assert.Equal((null, null, null), (arguments.Seed, arguments.WarmUpMinutes, arguments.MeasureMinutes));
    }

    [Fact]
    public void ワークの搬送のモードと上位の役の決まりと種と時間を読む()
    {
        Assert.True(Arguments.TryParse(
            ["--work-mode", "compare", "--host-delay", "0,12.5", "--host", "smart", "--seed", "7", "--warm-up", "45", "--measure", "480", "a.json"], out var arguments));

        Assert.Equal([HostLinkMode.Standard, HostLinkMode.Connected], arguments.WorkModes);
        Assert.Equal([0, 12.5], arguments.HostDelaySeconds);
        Assert.Equal([true], arguments.HostChecksVacancy);
        Assert.Equal((7, 45, 480), (arguments.Seed, arguments.WarmUpMinutes, arguments.MeasureMinutes));
        Assert.Equal(["a.json"], arguments.Paths);

        Assert.True(Arguments.TryParse(["a.json", "--work-mode", "connected", "--host", "naive,smart"], out var one));
        Assert.Equal([HostLinkMode.Connected], one.WorkModes);
        Assert.Equal([false, true], one.HostChecksVacancy);
        Assert.True(Arguments.TryParse(["a.json", "--work-mode", "integrated", "--host", "both"], out var integrated));
        Assert.Empty(integrated.WorkModes);
    }

    [Theory]
    [InlineData("--work-mode", "stage1")]
    [InlineData("--host-delay", "-1")]
    [InlineData("--host-delay", "5,x")]
    [InlineData("--host", "clever")]
    [InlineData("--seed", "1.5")]
    [InlineData("--warm-up", "-1")]
    [InlineData("--measure", "0")]
    [InlineData("--growth", "0")]
    public void 読めない値は読めない(string option, string value)
    {
        Assert.False(Arguments.TryParse(["a.json", option, value], out _));
        Assert.False(Arguments.TryParse(["a.json", option], out _));
    }

    [Fact]
    public void 引数で書いた種と時間をシナリオに当て書かなかったものはシナリオのまま()
    {
        var scenario = new Scenario { Seed = 1, WarmUpMinutes = 30, MeasureMinutes = 240 };
        Assert.True(Arguments.TryParse(["a.json", "--seed", "9", "--measure", "60"], out var arguments));

        var applied = arguments.Apply(scenario);

        Assert.Equal((9, 30, 60), (applied.Seed, applied.WarmUpMinutes, applied.MeasureMinutes));
    }

    [Fact]
    public void 負荷試験の台数と測る間隔を読む()
    {
        Assert.True(Arguments.TryParse(["--load", "100"], out var arguments));
        Assert.Equal(100, arguments.LoadSize);
        Assert.Equal(60, arguments.GrowthMinutes);

        Assert.True(Arguments.TryParse(["--load", "20", "--growth", "15"], out arguments));
        Assert.Equal(15, arguments.GrowthMinutes);
    }

    [Fact]
    public void 負荷試験はシナリオのファイルやモードの比べと一緒には書けない()
    {
        Assert.False(Arguments.TryParse(["--load", "0"], out _));
        Assert.False(Arguments.TryParse(["--load", "100", "a.json"], out _));
        Assert.False(Arguments.TryParse(["--load", "100", "--work-mode", "standard"], out _));
    }
}
