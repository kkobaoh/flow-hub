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

    /// <summary>メモリーに置く保存先。作業は、確定したときだけ書いたものを残す。</summary>
    private sealed class MemoryStore : IIdentityRepository
    {
        public Dictionary<string, StoredUser> Users { get; } = [];

        public Dictionary<string, StoredRole> Roles { get; } = [];

        /// <summary>この回数だけ、利用者の書き換えを「ほかで書き換わっていた」として断る。</summary>
        public int ConflictsToSimulate { get; set; }

        public int Commits { get; private set; }

        public int Works { get; private set; }

        public Task<IIdentityWork> BeginAdministrationAsync(CancellationToken token)
        {
            Works++;
            return Task.FromResult<IIdentityWork>(new Work(this));
        }

        public Task<StoredUser?> FindUserAsync(string userId, CancellationToken token) => Task.FromResult(Users.GetValueOrDefault(userId));

        public Task<StoredAccount?> FindAccountAsync(string userId, CancellationToken token) =>
            Task.FromResult(Users.GetValueOrDefault(userId) is { } user ? new StoredAccount(user, Roles[user.RoleId].Name, Roles[user.RoleId].Permissions) : null);

        public Task<long> IdleTimeoutTicksAsync(string userId, CancellationToken token) => Task.FromResult(Roles[Users[userId].RoleId].IdleTimeoutTicks);

        public Task<IReadOnlyList<StoredUser>> ListUsersAsync(CancellationToken token) => Task.FromResult<IReadOnlyList<StoredUser>>([.. Users.Values]);

        public Task<IReadOnlyList<StoredRole>> ListRolesAsync(CancellationToken token) => Task.FromResult<IReadOnlyList<StoredRole>>([.. Roles.Values]);

        public Task<bool> TryUpdateUserAsync(StoredUser next, CancellationToken token) => Task.FromResult(Update(Users, next));

        public Task<bool> IsSetupCompleteAsync(CancellationToken token) => throw new NotSupportedException();

        public Task<StoredSetupLogin> ReadSetupLoginAsync(CancellationToken token) => throw new NotSupportedException();

        public Task<bool> TrySaveSetupLoginAsync(SetupLoginState next, long expectedVersion, CancellationToken token) => throw new NotSupportedException();

        public Task<bool> TryCompleteSetupAsync(StoredUser administrator, CancellationToken token) => throw new NotSupportedException();

        public Task AddSessionAsync(StoredSession session, CancellationToken token) => throw new NotSupportedException();

        public Task<StoredSession?> FindSessionAsync(string id, CancellationToken token) => throw new NotSupportedException();

        public Task TouchSessionAsync(string id, long lastSeenTicks, CancellationToken token) => throw new NotSupportedException();

        public Task<IReadOnlyList<StoredSessionExpiry>> ListSessionExpiriesAsync(CancellationToken token) => throw new NotSupportedException();

        public Task DeleteSessionsAsync(IReadOnlyCollection<string> ids, CancellationToken token) => throw new NotSupportedException();

        private bool Update(Dictionary<string, StoredUser> users, StoredUser next)
        {
            if (ConflictsToSimulate > 0)
            {
                ConflictsToSimulate--;
                return false;
            }

            if (!users.TryGetValue(next.Id, out var current) || current.Version != next.Version) return false;
            users[next.Id] = next with { Version = next.Version + 1 };
            return true;
        }

        private sealed class Work(MemoryStore store) : IIdentityWork
        {
            private readonly Dictionary<string, StoredUser> _users = new(store.Users);
            private readonly Dictionary<string, StoredRole> _roles = new(store.Roles);

            public Task<StoredUser?> FindUserAsync(string userId, CancellationToken token) => Task.FromResult(_users.GetValueOrDefault(userId));

            public Task<StoredRole?> FindRoleAsync(string roleId, CancellationToken token) => Task.FromResult(_roles.GetValueOrDefault(roleId));

            public Task<IReadOnlyList<StoredRole>> FindRolesAsync(IReadOnlyCollection<string> roleIds, CancellationToken token) =>
                Task.FromResult<IReadOnlyList<StoredRole>>([.. roleIds.Where(_roles.ContainsKey).Select(id => _roles[id])]);

            public Task<bool> RoleNameTakenAsync(string name, string exceptRoleId, CancellationToken token) =>
                Task.FromResult(_roles.Values.Any(r => r.Name == name && r.Id != exceptRoleId));

            public Task<IReadOnlyList<string>> DefaultRoleIdsAsync(CancellationToken token) =>
                Task.FromResult<IReadOnlyList<string>>([.. _roles.Values.Where(r => r.IsDefault).Select(r => r.Id)]);

            public Task<bool> AnyUserWithRoleAsync(string roleId, string? exceptUserId, CancellationToken token) =>
                Task.FromResult(_users.Values.Any(u => u.RoleId == roleId && u.Id != exceptUserId));

            public Task<bool> TryAddUserAsync(StoredUser user, CancellationToken token) => Task.FromResult(_users.TryAdd(user.Id, user));

            public Task AddRoleAsync(StoredRole role, CancellationToken token)
            {
                _roles.Add(role.Id, role);
                return Task.CompletedTask;
            }

            public Task UpdateRoleAsync(string roleId, string name, long idleTimeoutTicks, CancellationToken token)
            {
                _roles[roleId] = _roles[roleId] with { Name = name, IdleTimeoutTicks = idleTimeoutTicks };
                return Task.CompletedTask;
            }

            public Task SetPermissionsAsync(string roleId, IReadOnlyCollection<string> permissions, CancellationToken token)
            {
                _roles[roleId] = _roles[roleId] with { Permissions = [.. permissions] };
                return Task.CompletedTask;
            }

            public Task DeleteRoleAsync(string roleId, CancellationToken token)
            {
                _roles.Remove(roleId);
                return Task.CompletedTask;
            }

            public Task SetDefaultRoleAsync(string roleId, CancellationToken token)
            {
                foreach (var role in _roles.Values.ToArray())
                {
                    _roles[role.Id] = role with { IsDefault = role.Id == roleId };
                }

                return Task.CompletedTask;
            }

            public Task<bool> TryUpdateUserAsync(StoredUser next, CancellationToken token) => Task.FromResult(store.Update(_users, next));

            public Task CommitAsync(CancellationToken token)
            {
                store.Users.Clear();
                foreach (var (id, user) in _users) store.Users[id] = user;
                store.Roles.Clear();
                foreach (var (id, role) in _roles) store.Roles[id] = role;
                store.Commits++;
                return Task.CompletedTask;
            }

            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    /// <summary>管理者 admin1（ロール admin）と、閲覧のみの viewer1。</summary>
    private static (MemoryStore Store, UserLoginService Service, UserSession Admin) Setup()
    {
        var store = new MemoryStore();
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
}
