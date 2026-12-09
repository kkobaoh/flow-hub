using FlowHub.Identity.Application;
using FlowHub.Identity.Contracts;
using FlowHub.Identity.Infrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace FlowHub.Identity.Tests;

public class RoleDirectoryTests
{
    [Fact]
    public async Task ロール削除は管理権限と現在の割り当てを確認し未使用のロールだけ消す()
    {
        var token = TestContext.Current.CancellationToken;
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        var options = new DbContextOptionsBuilder<IdentityDbContext>().UseSqlite(connection)
            .ConfigureWarnings(warnings => warnings.Ignore(SqliteEventId.SchemaConfiguredWarning)).Options;
        await using var db = new IdentityDbContext(options);
        await db.Database.EnsureCreatedAsync(token);
        await IdentityDatabase.InitializeRolesAsync(db, token);
        var first = Assert.IsType<FirstAdministratorResult.Created>(await new FirstAdministratorService(new DbIdentityRepository(options)).CreateAsync("first", token));
        var users = new UserLoginService(new DbIdentityRepository(options));
        var initial = Assert.IsType<UserLoginResult.Accepted>(await users.LoginAsync("first", first.TemporaryPassword,
            DateTimeOffset.UnixEpoch, 5, TimeSpan.FromMinutes(15), token));
        var admin = Assert.IsType<PasswordChangeResult.Changed>(await users.ChangeInitialPasswordAsync(initial.Session, "permanent", 8, token));
        Task<DeleteRoleResult> Delete(string role) => users.DeleteRoleAsync(admin.Session, role, token);
        Assert.Equal(DeleteRoleResult.Forbidden, await users.DeleteRoleAsync(initial.Session, "operator", token));
        Assert.Equal(DeleteRoleResult.Protected, await Delete("admin"));
        Assert.Equal(DeleteRoleResult.Protected, await Delete("viewer"));
        Assert.IsType<AddUserResult.Created>(await users.AddAsync(admin.Session, "target", token));
        Assert.Equal(RoleChangeResult.Changed, await users.ChangeRoleAsync(admin.Session, "target", "operator", token));
        Assert.Equal(DeleteRoleResult.Protected, await Delete("operator"));
        Assert.Equal(RoleChangeResult.Changed, await users.ChangeRoleAsync(admin.Session, "target", "viewer", token));
        Assert.Equal(DeleteRoleResult.Deleted, await Delete("operator"));
        Assert.False(await db.Set<RolePermissionRow>().AnyAsync(p => p.RoleId == "operator", token));
        await IdentityDatabase.InitializeRolesAsync(db, token);
        Assert.DoesNotContain(await new RoleDirectoryService(new DbIdentityRepository(options)).ListAsync(token), r => r.Id == "operator");
    }

    [Fact]
    public async Task あとから足したパーミッションは起動のときに管理者のロールにだけ足す()
    {
        var token = TestContext.Current.CancellationToken;
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        var options = new DbContextOptionsBuilder<IdentityDbContext>().UseSqlite(connection)
            .ConfigureWarnings(warnings => warnings.Ignore(SqliteEventId.SchemaConfiguredWarning)).Options;
        await using (var db = new IdentityDbContext(options))
        {
            await db.Database.EnsureCreatedAsync(token);
            await IdentityDatabase.InitializeRolesAsync(db, token);

            // 前の版の DB：このパーミッションが、まだなかった
            await db.Set<RolePermissionRow>().Where(p => p.Permission == "workProcessingRetry").ExecuteDeleteAsync(token);
        }

        await using (var db = new IdentityDbContext(options))
        {
            await IdentityDatabase.InitializeRolesAsync(db, token);
            await IdentityDatabase.InitializeRolesAsync(db, token); // 何度起動しても、重ねて足さない
        }

        await using var read = new IdentityDbContext(options);
        var holders = await read.Set<RolePermissionRow>().Where(p => p.Permission == "workProcessingRetry").Select(p => p.RoleId).ToListAsync(token);
        Assert.Equal(["admin"], holders); // ほかのロール（運用、保守）は、管理者が画面で決めるので足さない
    }

    [Fact]
    public async Task デフォルトの切り替えは既存ユーザーを変えず新規ユーザーだけに反映する()
    {
        var token = TestContext.Current.CancellationToken;
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        var options = new DbContextOptionsBuilder<IdentityDbContext>().UseSqlite(connection)
            .ConfigureWarnings(warnings => warnings.Ignore(SqliteEventId.SchemaConfiguredWarning)).Options;
        await using var db = new IdentityDbContext(options);
        await db.Database.EnsureCreatedAsync(token);
        await IdentityDatabase.InitializeRolesAsync(db, token);
        var first = Assert.IsType<FirstAdministratorResult.Created>(await new FirstAdministratorService(new DbIdentityRepository(options)).CreateAsync("first", token));
        var users = new UserLoginService(new DbIdentityRepository(options));
        var now = DateTimeOffset.UnixEpoch;
        var initial = Assert.IsType<UserLoginResult.Accepted>(await users.LoginAsync("first", first.TemporaryPassword, now, 5, TimeSpan.FromMinutes(15), token));
        var admin = Assert.IsType<PasswordChangeResult.Changed>(await users.ChangeInitialPasswordAsync(initial.Session, "permanent", 8, token));
        Assert.IsType<AddUserResult.Created>(await users.AddAsync(admin.Session, "before", token));
        Assert.Equal(DefaultRoleResult.Administrator, await users.SetDefaultRoleAsync(admin.Session, "admin", token));
        Assert.Equal(DefaultRoleResult.NotFound, await users.SetDefaultRoleAsync(admin.Session, "unknown", token));
        Assert.Equal("viewer", Assert.Single(await new RoleDirectoryService(new DbIdentityRepository(options)).ListAsync(token), r => r.IsDefault).Id);
        Assert.Equal(DefaultRoleResult.Changed, await users.SetDefaultRoleAsync(admin.Session, "operator", token));
        Assert.IsType<AddUserResult.Created>(await users.AddAsync(admin.Session, "after", token));
        var roles = await new RoleDirectoryService(new DbIdentityRepository(options)).ListAsync(token);
        Assert.Equal("operator", Assert.Single(roles, r => r.IsDefault).Id);
        var directory = await users.ListAsync(now, token);
        Assert.Equal("viewer", Assert.Single(directory, u => u.Id == "before").Role);
        Assert.Equal("operator", Assert.Single(directory, u => u.Id == "after").Role);
    }

    [Fact]
    public async Task 初めて開いたときに初期ロールを用意し再起動時に保存済みの設定を上書きしない()
    {
        var token = TestContext.Current.CancellationToken;
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        void Configure(DbContextOptionsBuilder builder) => builder.UseSqlite(connection)
            .ConfigureWarnings(warnings => warnings.Ignore(SqliteEventId.SchemaConfiguredWarning));
        Task Open(int hours) => IdentityDatabase.OpenAsync(Configure, (db, ct) => db.Database.EnsureCreatedAsync(ct), TimeSpan.FromHours(hours), token);

        await Open(3);

        var roles = await IdentityDatabase.OpenRoles(Configure).ListAsync(token);
        Assert.Equal(4, roles.Count);
        var viewer = Assert.Single(roles, r => r.IsDefault);
        Assert.Equal("閲覧のみ", viewer.Name);
        Assert.Equal(TimeSpan.FromDays(7), viewer.IdleTimeout);
        Assert.Equal(10, viewer.Permissions.Count);
        Assert.Contains("viewUsers", viewer.Permissions);
        Assert.Contains("viewWorks", viewer.Permissions);
        var admin = Assert.Single(roles, r => r.Fixed);
        Assert.Equal("admin", admin.Id);
        Assert.Equal(TimeSpan.FromHours(3), admin.IdleTimeout);
        Assert.Contains("userAdmin", admin.Permissions);
        Assert.All(roles.Where(r => !r.Fixed), r => Assert.DoesNotContain("userAdmin", r.Permissions));

        // 保存してある設定を変えてから、もう一度開く（管理者のログインしておける時間の最初の値も、別の値で渡す）
        using var change = connection.CreateCommand();
        change.CommandText = "UPDATE roles SET Name = '夜間運用' WHERE Id = 'operator'; DELETE FROM role_permissions WHERE RoleId = 'viewer' AND Permission = 'viewUsers';";
        change.ExecuteNonQuery();
        await Open(4);

        var reopened = await IdentityDatabase.OpenRoles(Configure).ListAsync(token);
        Assert.Equal(4, reopened.Count);
        Assert.Contains(reopened, r => r.Name == "夜間運用");
        Assert.DoesNotContain("viewUsers", Assert.Single(reopened, r => r.IsDefault).Permissions);
        Assert.Equal(TimeSpan.FromHours(3), Assert.Single(reopened, r => r.Fixed).IdleTimeout); // 最初の値を入れるのは1回だけ
    }
}
