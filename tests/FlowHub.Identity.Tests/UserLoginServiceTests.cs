using FlowHub.Identity.Application;
using FlowHub.Identity.Contracts;
using FlowHub.Identity.Domain;

namespace FlowHub.Identity.Tests;

/// <summary>
/// 利用者とロールの決まりごと（Application）を、DB なしで確かめるテスト。
/// </summary>
public class UserLoginServiceTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>管理者 admin1（ロール admin）と、閲覧のみの viewer1。</summary>
    private static (MemoryIdentityRepository Store, UserLoginService Service, UserSession Admin) Setup()
    {
        var store = new MemoryIdentityRepository();
        store.Roles["admin"] = new StoredRole("admin", "管理者", IsDefault: false, TimeSpan.FromHours(8).Ticks, []);
        store.Roles["viewer"] = new StoredRole("viewer", "閲覧のみ", IsDefault: true, TimeSpan.FromHours(8).Ticks, []);
        store.Users["admin1"] = new StoredUser("admin1", "admin", "hash-a", MustChangePassword: false, null, 0, 0, 0, Version: 0);
        store.Users["viewer1"] = new StoredUser("viewer1", "viewer", "hash-v", MustChangePassword: false, null, 0, 0, 0, Version: 0);
        return (store, new UserLoginService(store), UserSessions.Of("admin1", "hash-a", mustChangePassword: false));
    }

    [Fact]
    public async Task 最後の管理者は管理者のロールから外せず何も確定しない()
    {
        var (store, service, admin) = Setup();

        var result = await service.ChangeRoleAsync(admin, "admin1", "viewer", Token);

        Assert.Equal(RoleChangeResult.LastAdministrator, result);
        Assert.Equal("admin", store.Users["admin1"].RoleId);
        Assert.Equal(0, store.Commits);
    }

    [Fact]
    public async Task 利用者の書き換えがほかと重なったら作業をはじめからやり直す()
    {
        var (store, service, admin) = Setup();
        store.ConflictsToSimulate = 1;

        var result = await service.ChangeRoleAsync(admin, "viewer1", "admin", Token);

        Assert.Equal(RoleChangeResult.Changed, result);
        Assert.Equal(("admin", 1L), (store.Users["viewer1"].RoleId, store.Users["viewer1"].Version));
        Assert.Equal((2, 1), (store.Works, store.Commits));
    }

    [Fact]
    public async Task 画面の言語は本人が選んで残りほかの書き換えと重なったら書き直す()
    {
        var (store, service, admin) = Setup();
        Assert.Equal(DisplayLanguage.NotChosen, (await service.GetCurrentAccountAsync(admin, Token))!.Language);
        store.ConflictsToSimulate = 1;

        var result = await service.ChooseLanguageAsync(admin, DisplayLanguage.English, Token);

        Assert.Equal(ChooseLanguageResult.Chosen, result);
        Assert.Equal(DisplayLanguage.English, (await service.GetCurrentAccountAsync(admin, Token))!.Language); // ログインはそのまま続く
        Assert.Equal(DisplayLanguage.NotChosen, store.Users["viewer1"].Language);
    }

    [Fact]
    public async Task 古いセッションでは画面の言語を変えない()
    {
        var (store, service, _) = Setup();

        var result = await service.ChooseLanguageAsync(UserSessions.Of("admin1", "old-hash", mustChangePassword: false), DisplayLanguage.English, Token);

        Assert.Equal((ChooseLanguageResult.Expired, DisplayLanguage.NotChosen), (result, store.Users["admin1"].Language));
    }

    [Fact]
    public async Task 管理者でないかセッションが古ければ断る()
    {
        var (store, service, _) = Setup();
        var viewer = UserSessions.Of("viewer1", "hash-v", mustChangePassword: false);
        var oldAdmin = UserSessions.Of("admin1", "old-hash", mustChangePassword: false);

        Assert.IsType<AddUserResult.Forbidden>(await service.AddAsync(viewer, "new1", Token));
        Assert.IsType<AddUserResult.Forbidden>(await service.AddAsync(oldAdmin, "new1", Token));
        Assert.Equal(0, store.Commits);
    }

    [Fact]
    public async Task 新しい利用者はデフォルトのロールで仮パスワードにして加える()
    {
        var (store, service, admin) = Setup();

        var created = Assert.IsType<AddUserResult.Created>(await service.AddAsync(admin, "  new1 ", Token));

        var user = store.Users["new1"];
        Assert.Equal(("viewer", true), (user.RoleId, user.MustChangePassword));
        Assert.False(string.IsNullOrEmpty(created.TemporaryPassword));
        Assert.IsType<AddUserResult.Duplicate>(await service.AddAsync(admin, "new1", Token));
    }

    [Fact]
    public async Task 利用者がいるロールとデフォルトのロールと管理者のロールは消さない()
    {
        var (store, service, admin) = Setup();
        store.Roles["night"] = new StoredRole("night", "夜間", IsDefault: false, 1, []);

        Assert.Equal(DeleteRoleResult.Protected, await service.DeleteRoleAsync(admin, "viewer", Token));
        Assert.Equal(DeleteRoleResult.Protected, await service.DeleteRoleAsync(admin, "admin", Token));
        Assert.Equal(DeleteRoleResult.NotFound, await service.DeleteRoleAsync(admin, "unknown", Token));
        Assert.Equal(DeleteRoleResult.Deleted, await service.DeleteRoleAsync(admin, "night", Token));
        Assert.Equal(["admin", "viewer"], store.Roles.Keys.Order());
    }

    // ---- ロールの保存 ----

    private static readonly DateTimeOffset Now = new(2026, 12, 10, 9, 0, 0, TimeSpan.Zero);

    private static Task<SaveRoleResult> SaveRole(
        UserLoginService service, UserSession actor, RoleSaveTarget target, string name, string minutes = "60", PermissionSelection? permissions = null) =>
        service.SaveRoleAsync(actor, target, name, minutes, permissions ?? PermissionSelection.NotGiven, Now, Token);

    [Fact]
    public async Task 管理者でなければロールを保存できない()
    {
        var (store, service, _) = Setup();
        var viewer = UserSessions.Of("viewer1", "hash-v", mustChangePassword: false);

        Assert.Equal(SaveRoleResult.Forbidden, await SaveRole(service, viewer, RoleSaveTarget.New, "夜間"));
        Assert.Equal(0, store.Commits);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("　")]
    public async Task ロールの名前が空なら断る(string name)
    {
        var (store, service, admin) = Setup();

        Assert.Equal(SaveRoleResult.InvalidName, await SaveRole(service, admin, RoleSaveTarget.New, name));
        Assert.Equal(SaveRoleResult.InvalidName, await SaveRole(service, admin, RoleSaveTarget.Existing("viewer"), name));
        Assert.Equal(0, store.Commits);
    }

    [Theory]
    [InlineData("")]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("+5")]
    [InlineData("1.5")]
    [InlineData(" 60")]
    [InlineData("abc")]
    [InlineData("9223372036854775808")]
    public async Task ログインしておける時間が1以上の整数の分でなければ断る(string minutes)
    {
        var (store, service, admin) = Setup();

        Assert.Equal(SaveRoleResult.InvalidTimeout, await SaveRole(service, admin, RoleSaveTarget.New, "夜間", minutes));
        Assert.Equal(0, store.Commits);
    }

    [Fact]
    public async Task ログインしておける時間は1分から今の時刻に足せる長さまで()
    {
        var (store, service, admin) = Setup();
        var longest = (DateTimeOffset.MaxValue - Now).Ticks / TimeSpan.TicksPerMinute;
        string Text(long minutes) => minutes.ToString(System.Globalization.CultureInfo.InvariantCulture);

        Assert.Equal(SaveRoleResult.Saved, await SaveRole(service, admin, RoleSaveTarget.New, "一番短い", "1"));
        Assert.Equal(SaveRoleResult.Saved, await SaveRole(service, admin, RoleSaveTarget.New, "一番長い", Text(longest)));
        Assert.Equal(SaveRoleResult.InvalidTimeout, await SaveRole(service, admin, RoleSaveTarget.New, "長すぎる", Text(longest + 1)));

        Assert.Equal(TimeSpan.TicksPerMinute, store.Roles.Values.Single(r => r.Name == "一番短い").IdleTimeoutTicks);
        Assert.Equal(longest * TimeSpan.TicksPerMinute, store.Roles.Values.Single(r => r.Name == "一番長い").IdleTimeoutTicks);
        Assert.DoesNotContain(store.Roles.Values, r => r.Name == "長すぎる");
    }

    [Fact]
    public async Task ないロールは書き換えられない()
    {
        var (store, service, admin) = Setup();

        Assert.Equal(SaveRoleResult.NotFound, await SaveRole(service, admin, RoleSaveTarget.Existing("unknown"), "夜間"));
        Assert.Equal(0, store.Commits);
    }

    [Fact]
    public async Task ほかのロールと同じ名前では保存できない()
    {
        var (store, service, admin) = Setup();

        Assert.Equal(SaveRoleResult.Duplicate, await SaveRole(service, admin, RoleSaveTarget.New, "閲覧のみ"));
        Assert.Equal(SaveRoleResult.Duplicate, await SaveRole(service, admin, RoleSaveTarget.New, "  閲覧のみ "));
        Assert.Equal(SaveRoleResult.Duplicate, await SaveRole(service, admin, RoleSaveTarget.Existing("viewer"), "管理者"));
        Assert.Equal(0, store.Commits);

        // 自分の名前のままなら、重複ではない
        Assert.Equal(SaveRoleResult.Saved, await SaveRole(service, admin, RoleSaveTarget.Existing("viewer"), "閲覧のみ", "30"));
        Assert.Equal(TimeSpan.FromMinutes(30).Ticks, store.Roles["viewer"].IdleTimeoutTicks);
    }

    [Fact]
    public async Task 管理者のロールは名前を変えられず時間だけ変えられる()
    {
        var (store, service, admin) = Setup();

        Assert.Equal(SaveRoleResult.InvalidName, await SaveRole(service, admin, RoleSaveTarget.Existing("admin"), "えらい人"));
        Assert.Equal(0, store.Commits);

        Assert.Equal(SaveRoleResult.Saved, await SaveRole(service, admin, RoleSaveTarget.Existing("admin"), "管理者", "30"));
        Assert.Equal(("管理者", TimeSpan.FromMinutes(30).Ticks), (store.Roles["admin"].Name, store.Roles["admin"].IdleTimeoutTicks));
    }

    [Fact]
    public async Task 今あるロールの保存ではパーミッションを指定できない()
    {
        var (store, service, admin) = Setup();
        store.Roles["viewer"] = store.Roles["viewer"] with { Permissions = ["viewMap"] };

        Assert.Equal(SaveRoleResult.InvalidPermissions, await SaveRole(service, admin, RoleSaveTarget.Existing("viewer"), "閲覧のみ", permissions: PermissionSelection.Of(["viewAgvs"])));
        Assert.Equal(SaveRoleResult.InvalidPermissions, await SaveRole(service, admin, RoleSaveTarget.Existing("viewer"), "閲覧のみ", permissions: PermissionSelection.Of([])));

        Assert.Equal(["viewMap"], store.Roles["viewer"].Permissions);
        Assert.Equal(0, store.Commits);
    }

    [Theory]
    [InlineData("userAdmin")]
    [InlineData("noSuchPermission")]
    [InlineData("ViewMap")]
    public async Task 新しいロールに付け外しできないパーミッションは指定できない(string permission)
    {
        var (store, service, admin) = Setup();

        Assert.Equal(SaveRoleResult.InvalidPermissions, await SaveRole(service, admin, RoleSaveTarget.New, "夜間", permissions: PermissionSelection.Of(["viewMap", permission])));
        Assert.Equal(2, store.Roles.Count);
    }

    [Fact]
    public async Task 新しいロールは名前の前後の空白を除き指定したパーミッションを重複なく付けて加える()
    {
        var (store, service, admin) = Setup();

        var result = await SaveRole(service, admin, RoleSaveTarget.New, "  夜間 ", "90", PermissionSelection.Of(["viewMap", "viewAgvs", "viewMap"]));

        Assert.Equal(SaveRoleResult.Saved, result);
        var added = store.Roles.Values.Single(r => r.Name == "夜間");
        Assert.Equal((false, TimeSpan.FromMinutes(90).Ticks), (added.IsDefault, added.IdleTimeoutTicks));
        Assert.Equal(["viewMap", "viewAgvs"], added.Permissions);
        Assert.Equal(3, store.Roles.Count); // 番号は新しく振る（今あるロールは書き換えない）
        Assert.Equal(1, store.Commits);
    }

    [Fact]
    public async Task パーミッションを指定しない新しいロールはパーミッションなしで加える()
    {
        var (store, service, admin) = Setup();

        Assert.Equal(SaveRoleResult.Saved, await SaveRole(service, admin, RoleSaveTarget.New, "夜間"));

        Assert.Empty(store.Roles.Values.Single(r => r.Name == "夜間").Permissions);
    }

    [Fact]
    public async Task 今あるロールの保存は名前と時間だけを書き換える()
    {
        var (store, service, admin) = Setup();
        store.Roles["viewer"] = store.Roles["viewer"] with { Permissions = ["viewMap"] };

        Assert.Equal(SaveRoleResult.Saved, await SaveRole(service, admin, RoleSaveTarget.Existing("viewer"), " 見るだけ ", "45"));

        var saved = store.Roles["viewer"];
        Assert.Equal(("viewer", "見るだけ", true, TimeSpan.FromMinutes(45).Ticks), (saved.Id, saved.Name, saved.IsDefault, saved.IdleTimeoutTicks));
        Assert.Equal(["viewMap"], saved.Permissions);
    }

    // ---- パーミッションの保存 ----

    public static TheoryData<PermissionChange[]> InvalidPermissionChanges() => new()
    {
        new[] { new PermissionChange(string.Empty, "viewMap", true) },
        new[] { new PermissionChange("admin", "viewMap", false) }, // 管理者のロールは変えられない
        new[] { new PermissionChange("viewer", "userAdmin", true) }, // 利用者の管理は、付け外しできない
        new[] { new PermissionChange("viewer", "noSuchPermission", true) },
        new[] { new PermissionChange("viewer", "viewMap", true), new PermissionChange("viewer", "viewMap", false) }, // 同じマスを2回
        new[] { new PermissionChange("viewer", "viewMap", true), null! },
    };

    [Theory]
    [MemberData(nameof(InvalidPermissionChanges))]
    public async Task 受け付けられないパーミッションの変更が1つでもあれば何も変えずに断る(PermissionChange[] changes)
    {
        var (store, service, admin) = Setup();

        Assert.Equal(SavePermissionsResult.Invalid, await service.SavePermissionsAsync(admin, changes, Token));

        Assert.Empty(store.Roles["viewer"].Permissions);
        Assert.Equal(0, store.Commits);
    }

    [Fact]
    public async Task ないロールへのパーミッションの変更が1つでもあれば何も変えずに断る()
    {
        var (store, service, admin) = Setup();

        var result = await service.SavePermissionsAsync(admin, [new PermissionChange("viewer", "viewMap", true), new PermissionChange("unknown", "viewMap", true)], Token);

        Assert.Equal(SavePermissionsResult.NotFound, result);
        Assert.Empty(store.Roles["viewer"].Permissions);
        Assert.Equal(0, store.Commits);
    }

    [Fact]
    public async Task 管理者でなければパーミッションを変えられない()
    {
        var (store, service, _) = Setup();
        var viewer = UserSessions.Of("viewer1", "hash-v", mustChangePassword: false);

        Assert.Equal(SavePermissionsResult.Forbidden, await service.SavePermissionsAsync(viewer, [new PermissionChange("viewer", "viewMap", true)], Token));
        Assert.Equal(0, store.Commits);
    }

    [Fact]
    public async Task パーミッションの変更は付けるものを足し外すものを除いてまとめて残す()
    {
        var (store, service, admin) = Setup();
        store.Roles["viewer"] = store.Roles["viewer"] with { Permissions = ["viewMap", "viewAgvs"] };
        store.Roles["night"] = new StoredRole("night", "夜間", IsDefault: false, 1, []);

        var result = await service.SavePermissionsAsync(
            admin,
            [new PermissionChange("viewer", "viewAgvs", false), new PermissionChange("viewer", "viewTransports", true), new PermissionChange("night", "viewMap", true)],
            Token);

        Assert.Equal(SavePermissionsResult.Saved, result);
        Assert.Equal(["viewMap", "viewTransports"], store.Roles["viewer"].Permissions.Order());
        Assert.Equal(["viewMap"], store.Roles["night"].Permissions);
        Assert.Equal(1, store.Commits);
    }
}
