using FlowHub.Api.Hosting;
using Microsoft.Extensions.Configuration;

namespace FlowHub.Api.Tests;

/// <summary>現場ごとの設定と秘密のファイル（製品化の P6）のテスト。</summary>
public sealed class SiteSettingsTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("flowhub-site-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void 場所は引数と環境変数と既定の順に決める()
    {
        Assert.Equal(new SiteSettingsPlace.Chosen("D:/a"), SiteSettings.PlaceOf(["--settings", "D:/a"], "D:/b", "C:/default"));
        Assert.Equal(new SiteSettingsPlace.Chosen("D:/b"), SiteSettings.PlaceOf(["--migrate"], "D:/b", "C:/default"));
        Assert.Equal(new SiteSettingsPlace.Default("C:/default"), SiteSettings.PlaceOf([], " ", "C:/default"));
        Assert.Equal(new SiteSettingsPlace.None(), SiteSettings.PlaceOf([], null, null));
    }

    [Theory]
    [InlineData("--settings")]
    [InlineData("--settings", "--migrate")]
    [InlineData("--settings", "")]
    public void 引数に場所がなければ断る(params string[] args) =>
        Assert.Throws<ArgumentException>(() => SiteSettings.PlaceOf(args, "D:/b", "C:/default"));

    [Fact]
    public void 場所の引数を除いた残りを設定へ渡す() =>
        Assert.Equal(["--Urls", "http://x"], SiteSettings.WithoutPlace(["--Urls", "--settings", "D:/a", "http://x"]));

    [Fact]
    public void プログラムの設定より現場の設定を現場の設定より秘密を環境変数と引数をそれより優先する()
    {
        File.WriteAllText(Path.Combine(_directory, "program.json"), """{"A":"program","B":"program","C":"program","D":"program"}""");
        File.WriteAllText(Path.Combine(_directory, "appsettings.json"), """{"B":"site","C":"site","D":"site"}""");
        File.WriteAllText(Path.Combine(_directory, "secrets.json"), """{"C":"secret","D":"secret"}""");
        using var configuration = new ConfigurationManager();
        configuration.AddJsonFile(Path.Combine(_directory, "program.json"));
        configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["D"] = "argument" });

        SiteSettings.AddTo(configuration, new SiteSettingsPlace.Chosen(_directory));

        Assert.Equal(["program", "site", "secret", "argument"], "ABCD".Select(key => configuration[key.ToString()]));
    }

    [Fact]
    public void 決めた場所がなければ断り既定の場所はなくてもよい()
    {
        using var configuration = new ConfigurationManager();
        var missing = Path.Combine(_directory, "missing");

        var refused = Assert.Throws<InvalidOperationException>(() => SiteSettings.AddTo(configuration, new SiteSettingsPlace.Chosen(missing)));
        Assert.Contains(missing, refused.Message, StringComparison.Ordinal);

        SiteSettings.AddTo(configuration, new SiteSettingsPlace.Default(missing)); // まだ用意していない現場。落ちない
        SiteSettings.AddTo(configuration, new SiteSettingsPlace.None());
    }

    [Fact]
    public void 決めた場所にファイルがなくてもプログラムの設定で動く()
    {
        using var configuration = new ConfigurationManager();
        configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["A"] = "program" });

        SiteSettings.AddTo(configuration, new SiteSettingsPlace.Chosen(_directory));

        Assert.Equal("program", configuration["A"]);
    }
}
