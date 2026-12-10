using FlowHub.Identity.Application;
using FlowHub.Identity.Contracts;
using FlowHub.Identity.Infrastructure;

namespace FlowHub.Identity.Tests;

/// <summary>サーバーに残すログイン（セッション）のテスト（plan.md LO-1）。</summary>
public sealed class LoginSessionTests : IDisposable
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 6, 9, 0, 0, TimeSpan.Zero);
    private readonly SqliteIdentity _database = SqliteIdentity.CreateWithRolesAsync(CancellationToken.None).GetAwaiter().GetResult();
    private readonly UserLoginService _logins;
    private readonly TimeSpan _idle;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public LoginSessionTests()
    {
        var store = new DbIdentityRepository(_database.Options);
        Assert.IsType<FirstAdministratorResult.Created>(new FirstAdministratorService(store).CreateAsync("Admin", CancellationToken.None).GetAwaiter().GetResult());
        _logins = new UserLoginService(store);
        _idle = _logins.GetIdleTimeoutAsync("Admin", CancellationToken.None).GetAwaiter().GetResult();
    }

    public void Dispose() => _database.Dispose();

    [Fact]
    public async Task ログインごとにセッションを残しログアウトしたらそのセッションだけ使えなくなる()
    {
        var pc = await _logins.StartSessionAsync("Admin", T0, Token);
        var phone = await _logins.StartSessionAsync("Admin", T0, Token);

        await _logins.EndSessionAsync(pc, Token);

        Assert.False(await _logins.IsSessionActiveAsync(pc, "Admin", T0, Token)); // ログアウトしたあとに出し直された Cookie も使えない
        Assert.True(await _logins.IsSessionActiveAsync(phone, "Admin", T0, Token)); // ほかの端末はそのまま
        Assert.NotEqual(pc, phone);
        await _logins.EndSessionAsync(pc, Token); // もうなければ何もしない
    }

    [Fact]
    public async Task ほかの利用者のセッションの番号では使えない()
    {
        var session = await _logins.StartSessionAsync("Admin", T0, Token);

        Assert.False(await _logins.IsSessionActiveAsync(session, "someone-else", T0, Token));
        Assert.False(await _logins.IsSessionActiveAsync(new LoginSessionId(new string('a', 32)), "Admin", T0, Token));
    }

    [Fact]
    public async Task ログインしたままの時間を過ぎたセッションは誰かがログインしたときに片付ける()
    {
        var idle = await _logins.StartSessionAsync("Admin", T0, Token);
        var used = await _logins.StartSessionAsync("Admin", T0, Token);
        Assert.True(await _logins.IsSessionActiveAsync(used, "Admin", T0 + _idle, Token)); // 使い続けているので、最後に使った時刻を残す

        await _logins.StartSessionAsync("Admin", T0 + _idle + TimeSpan.FromMinutes(2), Token);

        Assert.False(await _logins.IsSessionActiveAsync(idle, "Admin", T0 + _idle + TimeSpan.FromMinutes(2), Token));
        Assert.True(await _logins.IsSessionActiveAsync(used, "Admin", T0 + _idle + TimeSpan.FromMinutes(2), Token));
    }

    [Fact]
    public void セッションの番号は32桁の16進数()
    {
        Assert.Throws<ArgumentException>(() => new LoginSessionId("short"));
        Assert.Throws<ArgumentException>(() => new LoginSessionId(new string('z', 32)));
        Assert.Equal(new string('A', 32), new LoginSessionId(new string('A', 32)).Value);
    }
}
