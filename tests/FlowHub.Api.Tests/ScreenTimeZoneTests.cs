using FlowHub.Api.Composition;

namespace FlowHub.Api.Tests;

/// <summary>画面の時刻を出す時間帯の名前のテスト。</summary>
public class ScreenTimeZoneTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 0, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("Asia/Tokyo", "Asia/Tokyo")]
    [InlineData("Tokyo Standard Time", "Asia/Tokyo")] // Windows の名前
    public void 時間帯の名前をブラウザーが読めるIANAの名前にする(string id, string expected) =>
        Assert.Equal(expected, ScreenTimeZone.NameOf(TimeZoneInfo.FindSystemTimeZoneById(id), Now));

    [Theory]
    [InlineData(9, 0, "+09:00")]
    [InlineData(-3, -30, "-03:30")]
    [InlineData(0, 0, "+00:00")]
    public void 名前のない時間帯なら今の時差にする(int hours, int minutes, string expected) =>
        Assert.Equal(expected, ScreenTimeZone.NameOf(TimeZoneInfo.CreateCustomTimeZone("現場", new TimeSpan(hours, minutes, 0), "現場", "現場"), Now));
}
