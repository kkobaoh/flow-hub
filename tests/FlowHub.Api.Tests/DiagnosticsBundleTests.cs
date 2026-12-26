using System.IO.Compression;
using FlowHub.Api.Diagnostics;
using FlowHub.Api.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Time.Testing;

namespace FlowHub.Api.Tests;

/// <summary>診断の材料の持ち出し（docs/domain/system.md）のテスト。</summary>
public sealed class DiagnosticsBundleTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("flowhub-diagnostics-").FullName;
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 26, 3, 0, 0, TimeSpan.Zero));

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static IConfiguration Settings(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.Select(v => KeyValuePair.Create(v.Key, (string?)v.Value))).Build();

    private async Task<Dictionary<string, string>> CollectAsync(IConfiguration settings)
    {
        var path = await DiagnosticsBundle.WriteAsync(Path.Combine(_root, "out"), settings, new SiteSettingsPlace.None(), _root, _time, Token);
        await using var zip = await ZipFile.OpenReadAsync(path, Token);
        var contents = new Dictionary<string, string>();
        foreach (var entry in zip.Entries)
        {
            using var reader = new StreamReader(await entry.OpenAsync(Token));
            contents[entry.FullName] = await reader.ReadToEndAsync(Token);
        }

        return contents;
    }

    private void Log(string name, string text)
    {
        Directory.CreateDirectory(Path.Combine(_root, "logs"));
        File.WriteAllText(Path.Combine(_root, "logs", name), text);
    }

    [Fact]
    public void 秘密は値を出さず書いてあるかだけを出す()
    {
        var text = PublicSettings.Describe(Settings(
            ("Database:ConnectionString", "Host=db1;Database=flowhub;Username=flowhub;Password=hidden-1"),
            ("HostLink:ApiKey", "hidden-2"), ("HostLink:PreviousApiKey", ""), ("HostLink:WorkMode", "Connected"),
            ("HostLink:HostUrl", "http://user:hidden-3@mes:8080/flowhub?token=hidden-4"),
            ("Identity:SetupPassword", "hidden-5"),
            ("Kestrel:Endpoints:Https:Certificate:Password", "hidden-6"), ("Kestrel:Endpoints:Https:Url", "https://*:5443"),
            ("AWS_SOMETHING", "hidden-7"))).ToJsonString(new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });

        Assert.DoesNotContain("hidden", text, StringComparison.Ordinal);
        Assert.DoesNotContain("AWS_SOMETHING", text, StringComparison.Ordinal);
        Assert.Contains("Host=db1;Port=5432;Database=flowhub;Username=flowhub", text, StringComparison.Ordinal);
        Assert.Contains($"\"ApiKey\":\"{PublicSettings.Written}\"", text, StringComparison.Ordinal);
        Assert.Contains($"\"PreviousApiKey\":\"{PublicSettings.Empty}\"", text, StringComparison.Ordinal);
        Assert.Contains("\"WorkMode\":\"Connected\"", text, StringComparison.Ordinal);
        Assert.Contains("http://mes:8080/flowhub", text, StringComparison.Ordinal);
        Assert.Contains("https://*:5443", text, StringComparison.Ordinal);
    }

    [Fact]
    public void 読めない接続文字列はそのまま出さない()
    {
        var text = PublicSettings.Describe(Settings(("Database:ConnectionString", "hidden=1;Pass word=hidden")));

        Assert.Equal(PublicSettings.Unreadable, text["Database"]!["ConnectionString"]!.GetValue<string>());
    }

    [Fact]
    public async Task 今日を含めて7日ぶんのログを入れる()
    {
        Log("flowhub-20261219.log", "7日前");
        Log("flowhub-20261220.log", "6日前");
        Log("flowhub-20261226.log", "今日");
        Log("flowhub-20261226-1.log", "今日の続き");
        Log("other.log", "ほかのもの");
        Directory.CreateDirectory(Path.Combine(_root, "data"));
        await File.WriteAllTextAsync(Path.Combine(_root, "data", "map.db"), "12345", Token);

        var contents = await CollectAsync(Settings(("Database:Provider", "Sqlite")));

        Assert.Equal(
            ["database.json", "logs/flowhub-20261220.log", "logs/flowhub-20261226-1.log", "logs/flowhub-20261226.log", "machine.json", "settings.json"],
            contents.Keys.Order(StringComparer.Ordinal));
        Assert.Equal("今日", contents["logs/flowhub-20261226.log"]);
        Assert.Contains("map.db", contents["database.json"], StringComparison.Ordinal);
    }

    [Fact]
    public async Task 書いている途中のログも読める()
    {
        Log("flowhub-20261226.log", "");
        await using var writing = new FileStream(Path.Combine(_root, "logs", "flowhub-20261226.log"), FileMode.Append, FileAccess.Write, FileShare.Read);
        writing.Write("途中"u8);
        await writing.FlushAsync(Token);

        Assert.Equal("途中", (await CollectAsync(Settings(("Database:Provider", "Sqlite"))))["logs/flowhub-20261226.log"]);
    }

    [Fact]
    public async Task 集められないものがあってもわけを書いて残りを集める()
    {
        // DB につながらず、ログのフォルダーもない
        var contents = await CollectAsync(Settings(("Database:ConnectionString", "Host=127.0.0.1;Port=1;Password=hidden;Timeout=1")));

        Assert.Equal(["failures.txt", "machine.json", "settings.json"], contents.Keys.Order(StringComparer.Ordinal));
        Assert.Contains("database.json：", contents["failures.txt"], StringComparison.Ordinal);
        Assert.Contains("logs：DirectoryNotFoundException", contents["failures.txt"], StringComparison.Ordinal);
        Assert.All(contents.Values, text => Assert.DoesNotContain("hidden", text, StringComparison.Ordinal));
    }

    [Fact]
    public void 置くフォルダーを引数から読む()
    {
        Assert.Null(DiagnosticsBundle.FolderOf(["--migrate"]));
        Assert.Equal("D:\\out", DiagnosticsBundle.FolderOf(["--settings", "D:\\config", "--diagnostics", "D:\\out"]));
        Assert.Throws<ArgumentException>(() => DiagnosticsBundle.FolderOf(["--diagnostics"]));
        Assert.Throws<ArgumentException>(() => DiagnosticsBundle.FolderOf(["--diagnostics", "--settings", "D:\\config"]));
    }
}
