using FlowHub.Identity.Application;
using FlowHub.Identity.Contracts;
using FlowHub.Identity.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace FlowHub.Identity.Tests;

public class FirstAdministratorTests
{
    [Fact]
    public async Task 最初の管理者と完了記録を保存し再試行では仮パスワードを返さない()
    {
        var token = TestContext.Current.CancellationToken;
        using var database = await SqliteIdentity.CreateAsync(token);
        var options = database.Options;
        await using var db = database.NewContext();

        var created = Assert.IsType<FirstAdministratorResult.Created>(
            await new FirstAdministratorService(new DbIdentityRepository(options)).CreateAsync("  Admin01　", token));
        Assert.IsType<FirstAdministratorResult.AlreadyCompleted>(
            await new FirstAdministratorService(new DbIdentityRepository(options)).CreateAsync("another", token));
        var admin = await db.Users.SingleAsync(token);
        Assert.Equal("Admin01", admin.Id);
        Assert.Equal("admin", admin.RoleId);
        Assert.True(admin.MustChangePassword);
        Assert.Equal(PasswordVerificationResult.Success,
            new PasswordHasher<UserRow>().VerifyHashedPassword(admin, admin.PasswordHash, created.TemporaryPassword));
        Assert.Equal(1, await db.SetupCompletions.CountAsync(token));
    }

    [Theory]
    [InlineData("setup")]
    [InlineData("　")]
    public async Task 使えないIDは結果で断り初期設定を完了しない(string userId)
    {
        var token = TestContext.Current.CancellationToken;
        using var database = await SqliteIdentity.CreateAsync(token);
        var service = new FirstAdministratorService(new DbIdentityRepository(database.Options));

        Assert.IsType<FirstAdministratorResult.InvalidId>(await service.CreateAsync(userId, token));
        Assert.False(await service.IsSetupCompleteAsync(token));
    }

    [Fact]
    public async Task 管理者の保存が失敗した場合は初期設定を完了しない()
    {
        var token = TestContext.Current.CancellationToken;
        using var database = await SqliteIdentity.CreateAsync(token);
        var options = database.Options;
        await using var db = database.NewContext();
        await db.Database.ExecuteSqlRawAsync(
            "CREATE TRIGGER fail_insert BEFORE INSERT ON users BEGIN SELECT RAISE(ABORT, 'test'); END", token);
        await Assert.ThrowsAsync<DbUpdateException>(() => new FirstAdministratorService(new DbIdentityRepository(options)).CreateAsync("first", token));
        Assert.False(await db.SetupCompletions.AnyAsync(token));
        Assert.False(await db.Users.AnyAsync(token));
    }
}
