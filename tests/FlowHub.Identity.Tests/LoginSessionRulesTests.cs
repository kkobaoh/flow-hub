using FlowHub.Identity.Domain;

namespace FlowHub.Identity.Tests;

/// <summary>
/// サーバーに残すログイン（セッション）の決まりの、ちょうどの値のテスト（最後に使った時刻の書き直しと、片付け）。
/// </summary>
public class LoginSessionRulesTests
{
    private static readonly DateTimeOffset LastSeen = new(2026, 12, 10, 9, 0, 0, TimeSpan.Zero);

    private static readonly TimeSpan IdleTimeout = TimeSpan.FromHours(8);

    [Theory]
    [InlineData(0, false)] // 書いた時刻のまま
    [InlineData(TimeSpan.TicksPerMinute - 1, false)] // 1分に 1 tick 足りない
    [InlineData(TimeSpan.TicksPerMinute, true)] // ちょうど1分
    [InlineData(TimeSpan.TicksPerMinute + 1, true)]
    [InlineData(-TimeSpan.TicksPerMinute, false)] // 時計が戻った
    public void 最後に使った時刻は前に書いてから1分以上たっていたら書き直す(long elapsedTicks, bool expected)
    {
        Assert.Equal(expected, LoginSessions.ShouldTouch(LastSeen.UtcTicks, LastSeen.AddTicks(elapsedTicks)));
    }

    [Theory]
    [InlineData(-TimeSpan.TicksPerMinute, false)] // ログインしておける時間ちょうどでは、まだ片付けない
    [InlineData(-1, false)] // 書き直す間隔（1分）を足した時刻に 1 tick 足りない
    [InlineData(0, true)] // ログインしておける時間 ＋ 1分 ちょうど
    [InlineData(1, true)]
    public void セッションはログインしておける時間に書き直す間隔を足した時間がたったら片付ける(long ticksFromLimit, bool expected)
    {
        var now = LastSeen + IdleTimeout + LoginSessions.TouchInterval + TimeSpan.FromTicks(ticksFromLimit);

        Assert.Equal(expected, LoginSessions.IsExpired(LastSeen.UtcTicks, IdleTimeout.Ticks, now));
    }

    [Fact]
    public void 時刻はUTCにそろえて比べる()
    {
        var tokyo = LastSeen.ToOffset(TimeSpan.FromHours(9)).Add(LoginSessions.TouchInterval);

        Assert.True(LoginSessions.ShouldTouch(LastSeen.UtcTicks, tokyo));
        Assert.False(LoginSessions.IsExpired(LastSeen.UtcTicks, IdleTimeout.Ticks, tokyo));
    }

    [Fact]
    public void 書き直す間隔は1分()
    {
        Assert.Equal(TimeSpan.FromMinutes(1), LoginSessions.TouchInterval);
    }
}
