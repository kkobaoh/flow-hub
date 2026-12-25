using FlowHub.Api.Composition;
using FlowHub.Api.Composition.Screens;
using FlowHub.Identity.Contracts;
using FlowHub.Notifications;
using FlowHub.Notifications.Contracts;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace FlowHub.Api.Tests;

/// <summary>
/// ロールを保存したあと、そのロールを持つ人の画面とのつながりを切るのに失敗したときのテスト
/// （保存は済んでいるので「保存した」を返し、ログと画面で利用者の管理者に知らせる。docs/domain/system.md「外部とのやり取りと、再起動の決まり」。2026-12-12 に決定）。
/// </summary>
public sealed class RoleScreenDisconnectionTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 12, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task 利用者の一覧を読めなければ例外を出さずに管理者に画面で知らせる()
    {
        var clock = new FakeTimeProvider(Start);
        var notices = InMemoryNotices.Create(clock);

        await RoleScreenDisconnection.DisconnectRolesAsync(
            _ => throw new InvalidOperationException("DB が使えない"),
            new ScreenConnections(), ["operator"], notices, NullLogger.Instance, TestContext.Current.CancellationToken);

        var notice = Assert.Single(notices.Recent);
        Assert.Equal("画面とのつながりを切れませんでした", notice.Title.Japanese);
        Assert.Contains("operator", notice.Detail.Japanese, StringComparison.Ordinal);
        Assert.Equal(NoticeAudience.Administrators, notice.Audience);
    }

    [Fact]
    public async Task 利用者の一覧を読めれば知らせない()
    {
        var clock = new FakeTimeProvider(Start);
        var notices = InMemoryNotices.Create(clock);

        await RoleScreenDisconnection.DisconnectRolesAsync(
            _ => Task.FromResult<IReadOnlyList<UserDetails>>([]),
            new ScreenConnections(), ["operator"], notices, NullLogger.Instance, TestContext.Current.CancellationToken);

        Assert.Empty(notices.Recent);
    }
}
