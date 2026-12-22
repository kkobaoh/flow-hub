using FlowHub.Api.Observability;

namespace FlowHub.Api.Tests;

/// <summary>ログのファイル（P3。日ごとに分け、大きさの上限で次のファイルへ移り、古いものを消す）のテスト。</summary>
public sealed class RollingLogFileTests : IDisposable
{
    private static readonly TimeZoneInfo Utc = TimeZoneInfo.Utc;
    private static readonly DateTimeOffset Day1 = new(2026, 12, 21, 9, 0, 0, TimeSpan.Zero);

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "flowhub-logs-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    private RollingLogFile Open(long maxFileSizeBytes = 1024 * 1024, int retentionDays = 90) =>
        new(new FileLogSettings(_directory, retentionDays, maxFileSizeBytes), Utc);

    private string[] Files() =>
        [.. Directory.GetFiles(_directory).Select(Path.GetFileName).Order(StringComparer.Ordinal).Select(name => name!)];

    [Fact]
    public void その日のファイルに1行ずつ書く()
    {
        using (var file = Open())
        {
            file.Write("{\"a\":1}", Day1);
            file.Write("{\"a\":2}", Day1.AddHours(1));
        }

        Assert.Equal(["flowhub-20261221.log"], Files());
        Assert.Equal(["{\"a\":1}", "{\"a\":2}"], File.ReadAllLines(Path.Combine(_directory, "flowhub-20261221.log")));
    }

    [Fact]
    public void 日が変わったら次の日のファイルに書く()
    {
        using (var file = Open())
        {
            file.Write("day1", Day1);
            file.Write("day2", Day1.AddDays(1));
        }

        Assert.Equal(["flowhub-20261221.log", "flowhub-20261222.log"], Files());
    }

    [Fact]
    public void 日の区切りは指定のタイムゾーンで決める()
    {
        var tokyo = TimeZoneInfo.CreateCustomTimeZone("test+9", TimeSpan.FromHours(9), "test+9", "test+9");
        using (var file = new RollingLogFile(new FileLogSettings(_directory, 90, 1024), tokyo))
        {
            // UTC の 15:00 は、+9 の翌日 0:00
            file.Write("line", new DateTimeOffset(2026, 12, 21, 15, 0, 0, TimeSpan.Zero));
        }

        Assert.Equal(["flowhub-20261222.log"], Files());
    }

    [Fact]
    public void 大きさの上限を超えるなら次のファイルに移る()
    {
        // 1行は「12345」と改行で6バイト。上限12バイトなら2行で満ちる
        using (var file = Open(maxFileSizeBytes: 12))
        {
            for (var i = 0; i < 5; i++)
            {
                file.Write("12345", Day1);
            }
        }

        Assert.Equal(["flowhub-20261221-1.log", "flowhub-20261221-2.log", "flowhub-20261221.log"], Files());
        Assert.Equal(2, File.ReadAllLines(Path.Combine(_directory, "flowhub-20261221.log")).Length);
        Assert.Single(File.ReadAllLines(Path.Combine(_directory, "flowhub-20261221-2.log")));
    }

    [Fact]
    public void 上限より大きい1行も空のファイルには書く()
    {
        using (var file = Open(maxFileSizeBytes: 4))
        {
            file.Write("123456789", Day1);
        }

        Assert.Equal(["flowhub-20261221.log"], Files());
    }

    [Fact]
    public void 起動し直したらその日の最後のファイルに続けて書く()
    {
        using (var file = Open(maxFileSizeBytes: 12))
        {
            file.Write("12345", Day1);
            file.Write("12345", Day1);
            file.Write("12345", Day1);
        }

        using (var file = Open(maxFileSizeBytes: 12))
        {
            file.Write("abcde", Day1);
        }

        Assert.Equal(["flowhub-20261221-1.log", "flowhub-20261221.log"], Files());
        Assert.Equal(["12345", "abcde"], File.ReadAllLines(Path.Combine(_directory, "flowhub-20261221-1.log")));
    }

    [Fact]
    public void 残す日数より古いファイルを消しちょうどの日のファイルは残す()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(Path.Combine(_directory, "flowhub-20260921.log"), "old");   // 91日前
        File.WriteAllText(Path.Combine(_directory, "flowhub-20260921-1.log"), "old"); // 91日前
        File.WriteAllText(Path.Combine(_directory, "flowhub-20260922.log"), "keep");  // ちょうど90日前
        File.WriteAllText(Path.Combine(_directory, "other.txt"), "keep");             // ログではないもの

        using (var file = Open(retentionDays: 90))
        {
            file.Write("line", Day1);
        }

        Assert.Equal(["flowhub-20260922.log", "flowhub-20261221.log", "other.txt"], Files());
    }

    [Fact]
    public void 日が変わったときにも古いファイルを消す()
    {
        using (var file = Open(retentionDays: 1))
        {
            file.Write("day1", Day1);
            file.Write("day2", Day1.AddDays(1));
            file.Write("day3", Day1.AddDays(2));
        }

        Assert.Equal(["flowhub-20261222.log", "flowhub-20261223.log"], Files());
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 0)]
    public void 残す日数と大きさの上限は1以上(int retentionDays, long maxFileSizeBytes)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new FileLogSettings(_directory, retentionDays, maxFileSizeBytes));
    }
}
