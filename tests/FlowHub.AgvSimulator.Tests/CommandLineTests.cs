namespace FlowHub.AgvSimulator.Tests;

public sealed class CommandLineTests
{
    [Fact]
    public void 引数がなければ既定の設定にする()
    {
        var options = CommandLine.Parse([], readFile: _ => throw new InvalidOperationException());

        Assert.Equal(new Uri("http://localhost:5020"), options.Server);
        Assert.Equal(["AG0001"], options.Agvs);
        Assert.Equal(500, options.SpeedMmPerSecond);
    }

    [Fact]
    public void 設定ファイルを読んでから引数で上書きする()
    {
        const string json = """
            { "server": "http://flowhub:8080", "agvs": ["X"], "speedMmPerSecond": 1000, "chargePanels": ["C1", "C2"] }
            """;

        var options = CommandLine.Parse(["--config", "sim.json", "--agvs", "AG0001,AG0002", "--charge-panels", "C9"], readFile: path => path == "sim.json" ? json : throw new FileNotFoundException(path));

        Assert.Equal(new Uri("http://flowhub:8080"), options.Server);
        Assert.Equal(["AG0001", "AG0002"], options.Agvs);
        Assert.Equal(1000, options.SpeedMmPerSecond);
        Assert.Equal(["C9"], options.ChargePanels);
    }

    [Fact]
    public void サーバーを引数で指定する()
    {
        var options = CommandLine.Parse(["--server", "http://127.0.0.1:5199"], readFile: _ => throw new InvalidOperationException());

        Assert.Equal(new Uri("http://127.0.0.1:5199"), options.Server);
    }

    [Theory]
    [InlineData("--unknown")]
    [InlineData("--server")]
    public void 知らない引数か値のない引数は断る(string argument)
    {
        Assert.Throws<ArgumentException>(() => CommandLine.Parse([argument], readFile: _ => "{}"));
    }

    [Fact]
    public void 範囲の外の設定は断る()
    {
        Assert.Throws<ArgumentException>(() => CommandLine.Parse(["--config", "x.json"], readFile: _ => """{ "speedMmPerSecond": 0 }"""));
    }
}
