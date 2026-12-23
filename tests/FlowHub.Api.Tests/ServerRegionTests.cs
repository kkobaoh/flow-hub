using FlowHub.Api.Composition;

namespace FlowHub.Api.Tests;

/// <summary>画面へ送る、サーバーの地域の名前のテスト。</summary>
public class ServerRegionTests
{
    [Fact]
    public void IANAの名前はそのまま送る() =>
        Assert.Equal("Asia/Tokyo", ServerRegion.IanaNameOf(TimeZoneInfo.FindSystemTimeZoneById("Asia/Tokyo")));

    [Fact]
    public void Windowsの名前はIANAの名前に変える() =>
        Assert.Equal("Asia/Tokyo", ServerRegion.IanaNameOf(TimeZoneInfo.CreateCustomTimeZone("Tokyo Standard Time", TimeSpan.FromHours(9), "東京", "東京")));

    [Fact]
    public void 変えられない名前はわからないとする() =>
        Assert.Null(ServerRegion.IanaNameOf(TimeZoneInfo.CreateCustomTimeZone("工場の時刻", TimeSpan.FromHours(9), "工場", "工場")));
}
