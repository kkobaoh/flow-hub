using FlowHub.Identity.Application;
using FlowHub.Identity.Domain;

namespace FlowHub.Identity.Tests;

/// <summary>
/// メモリーに置く保存先（偽物）。利用者とロールの管理の作業は、確定したときだけ書いたものを残す。
/// セッションと初期設定も持つ。「読んだあとにほかで書き換わっていた」場面を、回数を決めて作れる。
/// </summary>
internal sealed class MemoryIdentityRepository : IIdentityRepository
{
    private long _setupLoginVersion;

    public Dictionary<string, StoredUser> Users { get; } = [];

    public Dictionary<string, StoredRole> Roles { get; } = [];

    public Dictionary<string, StoredSession> Sessions { get; } = [];

    /// <summary>初期設定のログインの失敗の数え方。</summary>
    public SetupLoginState SetupLogin { get; private set; } = new(0, 0);

    /// <summary>初期設定を終えたか。</summary>
    public bool SetupComplete { get; private set; }

    /// <summary>この回数だけ、利用者の書き換えを「ほかで書き換わっていた」として断る。</summary>
    public int ConflictsToSimulate { get; set; }

    /// <summary>
    /// この回数だけ、初期設定のログインの失敗を書く直前に、ほかの人の失敗が1回先に書かれたことにする（書き込みは、版が合わずに断られる）。
    /// </summary>
    public int ConcurrentSetupFailuresToSimulate { get; set; }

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

    public Task<bool> IsSetupCompleteAsync(CancellationToken token) => Task.FromResult(SetupComplete);

    public Task<StoredSetupLogin> ReadSetupLoginAsync(CancellationToken token) => Task.FromResult(new StoredSetupLogin(SetupLogin, _setupLoginVersion));

    public Task<bool> TrySaveSetupLoginAsync(SetupLoginState next, long expectedVersion, CancellationToken token)
    {
        if (ConcurrentSetupFailuresToSimulate > 0)
        {
            ConcurrentSetupFailuresToSimulate--;
            SetupLogin = SetupLogin with { Failures = SetupLogin.Failures + 1 };
            _setupLoginVersion++;
        }

        if (expectedVersion != _setupLoginVersion)
        {
            return Task.FromResult(false);
        }

        SetupLogin = next;
        _setupLoginVersion++;
        return Task.FromResult(true);
    }

    public Task<bool> TryCompleteSetupAsync(StoredUser administrator, CancellationToken token)
    {
        if (SetupComplete)
        {
            return Task.FromResult(false);
        }

        Users.Add(administrator.Id, administrator);
        SetupComplete = true;
        return Task.FromResult(true);
    }

    public Task AddSessionAsync(StoredSession session, CancellationToken token)
    {
        Sessions.Add(session.Id, session);
        return Task.CompletedTask;
    }

    public Task<StoredSession?> FindSessionAsync(string id, CancellationToken token) => Task.FromResult(Sessions.GetValueOrDefault(id));

    public Task TouchSessionAsync(string id, long lastSeenTicks, CancellationToken token)
    {
        if (Sessions.TryGetValue(id, out var session))
        {
            Sessions[id] = session with { LastSeenTicks = lastSeenTicks };
        }

        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<StoredSessionExpiry>> ListSessionExpiriesAsync(CancellationToken token) =>
        Task.FromResult<IReadOnlyList<StoredSessionExpiry>>(
            [.. Sessions.Values.Select(s => new StoredSessionExpiry(s.Id, s.LastSeenTicks, Users.TryGetValue(s.UserId, out var user) ? Roles[user.RoleId].IdleTimeoutTicks : 0))]);

    public Task DeleteSessionsAsync(IReadOnlyCollection<string> ids, CancellationToken token)
    {
        foreach (var id in ids)
        {
            Sessions.Remove(id);
        }

        return Task.CompletedTask;
    }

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

    private sealed class Work(MemoryIdentityRepository store) : IIdentityWork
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
