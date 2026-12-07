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
    public async Task 既存DBに初期ロールを用意し再起動時に保存済みの設定を上書きしない()
    {
        var token = TestContext.Current.CancellationToken;
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        using var legacy = connection.CreateCommand();
        legacy.CommandText = "CREATE TABLE setup_completion (Id INTEGER PRIMARY KEY)";
        legacy.ExecuteNonQuery();
        void Configure(DbContextOptionsBuilder builder) => builder.UseSqlite(connection)
            .ConfigureWarnings(warnings => warnings.Ignore(SqliteEventId.SchemaConfiguredWarning));
        Task Open(int hours) => IdentityDatabase.OpenAsync(Configure, (db, ct) => db.Database.EnsureCreatedAsync(ct), TimeSpan.FromHours(hours), token);
        await Open(3);
        var roles = await IdentityDatabase.OpenRoles(Configure).ListAsync(token);
        Assert.Equal(4, roles.Count);
        var viewer = Assert.Single(roles, r => r.IsDefault);
        Assert.Equal("閲覧のみ", viewer.Name);
        Assert.Equal(TimeSpan.FromDays(7), viewer.IdleTimeout);
        Assert.Equal(9, viewer.Permissions.Count);
        Assert.Contains("viewUsers", viewer.Permissions);
        var admin = Assert.Single(roles, r => r.Fixed);
        Assert.Equal("admin", admin.Id);
        Assert.Equal(TimeSpan.FromHours(3), admin.IdleTimeout);
        Assert.Contains("userAdmin", admin.Permissions);
        Assert.All(roles.Where(r => !r.Fixed), r => Assert.DoesNotContain("userAdmin", r.Permissions));
        // 旧形式で作成された独自ロールにも、一度だけ全ページを付与する。
        legacy.CommandText = """
            INSERT INTO roles (Id, Name, IsDefault, IdleTimeoutTicks, IdleTimeoutInitialized)
            VALUES ('night', '夜勤', 0, 288000000000, 1);
            INSERT INTO role_permissions VALUES ('night', 'operation');
            INSERT INTO role_permissions VALUES ('night', 'consumableOps');
            INSERT INTO role_permissions VALUES ('night', 'stockEdit');
            INSERT INTO role_permissions VALUES ('night', 'manual');
            INSERT INTO role_permissions VALUES ('night', 'recovery');
            INSERT INTO role_permissions VALUES ('night', 'configure');
            PRAGMA user_version = 0;
            """;
        legacy.ExecuteNonQuery();
        await Open(3);
        var migrated = Assert.Single(await IdentityDatabase.OpenRoles(Configure).ListAsync(token), r => r.Id == "night").Permissions;
        Assert.Equal(52, migrated.Count);
        Assert.Contains("stationSelection", migrated);
        Assert.Contains("mapEdit", migrated);
        Assert.Contains("mapPublish", migrated);
        Assert.Contains("mapValidate", migrated);
        Assert.Contains("carrierHeight", migrated);
        Assert.Contains("agvTypeAdd", migrated);
        Assert.Contains("agvTypeEdit", migrated);
        Assert.Contains("agvTypeDelete", migrated);
        Assert.DoesNotContain("configure", migrated);
        Assert.Contains("processTypeAdd", migrated);
        Assert.DoesNotContain("processTypeEdit", migrated);
        Assert.Contains("kindEdit", migrated);
        Assert.Contains("plateTypeAdd", migrated);
        Assert.Contains("plateTypeEdit", migrated);
        Assert.Contains("plateTypeDelete", migrated);
        Assert.Contains("processTypeDelete", migrated);
        Assert.Contains("varietyAdd", migrated);
        Assert.Contains("varietyEdit", migrated);
        Assert.Contains("varietyDelete", migrated);
        Assert.Contains("deviceAdd", migrated);
        Assert.Contains("deviceEdit", migrated);
        Assert.Contains("deviceDelete", migrated);
        Assert.Contains("stationAdd", migrated);
        Assert.Contains("stationEdit", migrated);
        Assert.Contains("stationDelete", migrated);
        Assert.Contains("arrivalAdd", migrated);
        Assert.Contains("arrivalRemove", migrated);
        Assert.Contains("agvAdd", migrated);
        Assert.Contains("agvEdit", migrated);
        Assert.Contains("agvDelete", migrated);
        Assert.Contains("agvAlign", migrated);
        Assert.Contains("alarmClear", migrated);
        Assert.Contains("positionReset", migrated);
        Assert.DoesNotContain("recovery", migrated);
        Assert.Contains("manualMove", migrated);
        Assert.Contains("manualStep", migrated);
        Assert.Contains("manualCarrier", migrated);
        Assert.DoesNotContain("manual", migrated);
        Assert.Contains("stockCreate", migrated);
        Assert.Contains("stockUpdate", migrated);
        Assert.Contains("stockDelete", migrated);
        Assert.DoesNotContain("stockEdit", migrated);
        Assert.Contains("consumableShip", migrated);
        Assert.Contains("consumableCorrect", migrated);
        Assert.Contains("designate", migrated);
        Assert.Contains("cancelDesignation", migrated);
        Assert.DoesNotContain("consumableOps", migrated);
        Assert.Contains("systemStart", migrated);
        Assert.Contains("systemStop", migrated);
        Assert.DoesNotContain("operation", migrated);
        var migratedViewer = Assert.Single(await IdentityDatabase.OpenRoles(Configure).ListAsync(token), r => r.IsDefault);
        Assert.Equal(viewer.Permissions.Order(StringComparer.Ordinal), migratedViewer.Permissions.Order(StringComparer.Ordinal));
        legacy.CommandText = "UPDATE roles SET Name = '夜間運用' WHERE Id = 'operator'; DELETE FROM role_permissions WHERE RoleId = 'viewer' AND Permission = 'viewUsers'; DELETE FROM role_permissions WHERE RoleId = 'night' AND Permission IN ('agvDelete', 'agvTypeDelete', 'arrivalRemove')";
        legacy.ExecuteNonQuery();
        await Open(4);
        var reopened = Assert.Single(await IdentityDatabase.OpenRoles(Configure).ListAsync(token), r => r.Id == "night");
        Assert.DoesNotContain("arrivalRemove", reopened.Permissions);
        Assert.Contains("arrivalAdd", reopened.Permissions);
        Assert.DoesNotContain("agvTypeDelete", Assert.Single(await IdentityDatabase.OpenRoles(Configure).ListAsync(token), r => r.Id == "night").Permissions);
        Assert.DoesNotContain("agvDelete", Assert.Single(await IdentityDatabase.OpenRoles(Configure).ListAsync(token), r => r.Id == "night").Permissions);
        Assert.DoesNotContain("viewUsers", Assert.Single(await IdentityDatabase.OpenRoles(Configure).ListAsync(token), r => r.IsDefault).Permissions);
        Assert.Equal(TimeSpan.FromHours(3), Assert.Single(await IdentityDatabase.OpenRoles(Configure).ListAsync(token), r => r.Fixed).IdleTimeout);
        Assert.Contains(await IdentityDatabase.OpenRoles(Configure).ListAsync(token), r => r.Name == "夜間運用");
    }
}
