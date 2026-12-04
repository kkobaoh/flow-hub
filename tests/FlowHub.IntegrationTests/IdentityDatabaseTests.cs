using FlowHub.Api.Database;
using FlowHub.Identity.Contracts;
using FlowHub.Identity.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace FlowHub.IntegrationTests;

public class IdentityDatabaseTests
{
    private static readonly string[] MigratedPlannerPermissions = [
        "viewConsumableConfig", "mapEdit", "mapPublish",
        "processTypeAdd", "processTypeDelete", "kindEdit", "plateTypeAdd", "plateTypeEdit", "plateTypeDelete", "varietyAdd", "varietyEdit", "varietyDelete",
        "deviceAdd", "deviceEdit", "deviceDelete", "stationAdd", "stationEdit", "stationDelete", "stationSelection", "arrivalAdd", "arrivalRemove"
    ];

    [Fact]
    public async Task PostgreSQLで旧構成権限を持つロールにだけ分割後の権限を付与する()
    {
        var token = TestContext.Current.CancellationToken;
        var database = LocalPostgres.Options();
        await LocalPostgres.DropSchemaAsync(database, IdentityDatabase.Schema, token);
        void Configure(DbContextOptionsBuilder builder) => Databases.Configure(builder, database, IdentityDatabase.Schema);
        await IdentityDatabase.OpenAsync(Configure, async (context, ct) =>
        {
            await context.Database.MigrateAsync("20261130030000_MapValidationAndHeightPermissions", ct);
            await context.Database.ExecuteSqlRawAsync("""
                INSERT INTO identity.roles ("Id", "Name", "IsDefault", "IdleTimeoutTicks", "IdleTimeoutInitialized")
                VALUES ('planner', '構成担当', false, 288000000000, true), ('reader', '閲覧担当', false, 288000000000, true);
                INSERT INTO identity.role_permissions ("RoleId", "Permission")
                VALUES ('planner', 'configure'), ('planner', 'viewConsumableConfig'), ('reader', 'viewConsumableConfig');
                """, ct);
            await Databases.InitializeAsync(context, database, ct);
        }, token);
        var roles = await IdentityDatabase.OpenRoles(Configure).ListAsync(token);
        var planner = Assert.Single(roles, r => r.Id == "planner");
        Assert.Equal(MigratedPlannerPermissions.Order(StringComparer.Ordinal),
            planner.Permissions.Order(StringComparer.Ordinal));
        Assert.Equal(["viewConsumableConfig"], Assert.Single(roles, r => r.Id == "reader").Permissions);
    }

    [Fact]
    public async Task PostgreSQLで初期設定からパスワードの変更まで保存できる()
    {
        var token = TestContext.Current.CancellationToken;
        var database = LocalPostgres.Options();
        await LocalPostgres.DropSchemaAsync(database, IdentityDatabase.Schema, token);
        var setup = await IdentityDatabase.OpenAsync(b => Databases.Configure(b, database, IdentityDatabase.Schema),
            (context, ct) => Databases.InitializeAsync(context, database, ct), TimeSpan.FromHours(3), token);
        var created = Assert.IsType<FirstAdministratorResult.Created>(await setup.CreateAsync("first", token));
        var roles = await IdentityDatabase.OpenRoles(b => Databases.Configure(b, database, IdentityDatabase.Schema)).ListAsync(token);
        Assert.Equal("admin", Assert.Single(roles, role => role.Fixed).Id);
        Assert.Equal("viewer", Assert.Single(roles, role => role.IsDefault).Id);
        Assert.True(await setup.IsSetupCompleteAsync(token));
        var logins = IdentityDatabase.OpenUserLogins(b => Databases.Configure(b, database, IdentityDatabase.Schema));
        var login = Assert.IsType<UserLoginResult.Accepted>(await logins.LoginAsync("first", created.TemporaryPassword,
            DateTimeOffset.UnixEpoch, 5, TimeSpan.FromMinutes(15), token));
        var changed = Assert.IsType<PasswordChangeResult.Changed>(await logins.ChangeInitialPasswordAsync(login.Session, "local-test-password", 8, token));
        Assert.True(await logins.IsCurrentAsync(changed.Session, token));
        Assert.False(await logins.IsCurrentAsync(login.Session, token));
        var now = DateTimeOffset.UnixEpoch;
        var admin = Assert.Single(roles, r => r.Fixed);
        Assert.Equal(TimeSpan.FromHours(3), await logins.GetIdleTimeoutAsync("first", token));
        Assert.Equal(SaveRoleResult.Saved, await logins.SaveRoleAsync(changed.Session, RoleSaveTarget.Existing(admin.Id), admin.Name, "17", PermissionSelection.NotGiven, now, token));
        await IdentityDatabase.OpenAsync(b => Databases.Configure(b, database, IdentityDatabase.Schema),
            (context, ct) => Databases.InitializeAsync(context, database, ct), TimeSpan.FromHours(4), token);
        Assert.Equal(TimeSpan.FromMinutes(17), await logins.GetIdleTimeoutAsync("first", token));
        Assert.IsType<AddUserResult.Created>(await logins.AddAsync(changed.Session, "new-user", token));
        Assert.IsType<UserLoginResult.Locked>(await logins.LoginAsync("new-user", "wrong", now, 1, TimeSpan.FromMinutes(15), token));
        var locked = Assert.Single(await logins.ListAsync(now, token), user => user.Id == "new-user");
        Assert.IsType<LockedUntil>(locked.Lock);
        Assert.Equal(UnlockResult.Unlocked, await logins.UnlockAsync(changed.Session, locked.Id, ((LockedUntil)locked.Lock).Token, now, token));
        Assert.Equal(UserLock.None, Assert.Single(await logins.ListAsync(now, token), user => user.Id == locked.Id).Lock);
    }
}
