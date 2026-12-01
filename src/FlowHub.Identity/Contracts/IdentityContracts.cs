namespace FlowHub.Identity.Contracts;

public sealed record UserSession(string UserId, string CredentialStamp, bool MustChangePassword);
public sealed record CurrentAccount(string UserId, string RoleName, IReadOnlyList<string> Permissions);

public enum RoleChangeResult { Changed, Forbidden, NotFound, LastAdministrator }

public enum UnlockResult { Unlocked, Forbidden, NotFound, LockChanged }

public sealed record UserDetails(string Id, string Role, bool MustChangePassword, DateTimeOffset? LockedUntil, DateTimeOffset? LastLogin, string? LockToken);

public abstract class AddUserResult
{
    private AddUserResult() { }
    public sealed class Created(string temporaryPassword) : AddUserResult
    {
        public string TemporaryPassword { get; } = temporaryPassword;
    }
    public sealed class Forbidden : AddUserResult;
    public sealed class Duplicate : AddUserResult;
    public sealed class InvalidId : AddUserResult;
}

public abstract class PasswordResetResult
{
    private PasswordResetResult() { }
    public sealed class Issued(string temporaryPassword) : PasswordResetResult
    {
        public string TemporaryPassword { get; } = temporaryPassword;
    }
    public sealed class Forbidden : PasswordResetResult;
    public sealed class NotFound : PasswordResetResult;
}

public abstract record PasswordChangeResult
{
    private PasswordChangeResult() { }
    public sealed record TooShort : PasswordChangeResult;
    public sealed record Unchanged : PasswordChangeResult;
    public sealed record Incorrect : PasswordChangeResult;
    public sealed record Locked : PasswordChangeResult;
    public sealed record Expired : PasswordChangeResult;
    public sealed record Changed(UserSession Session) : PasswordChangeResult;
}

public abstract record UserLoginResult
{
    private UserLoginResult() { }
    public sealed record Denied : UserLoginResult;
    public sealed record Locked : UserLoginResult;
    public sealed record Accepted(UserSession Session) : UserLoginResult;
}

public abstract class FirstAdministratorResult
{
    private FirstAdministratorResult() { }

    public sealed class Created(string temporaryPassword) : FirstAdministratorResult
    {
        public string TemporaryPassword { get; } = temporaryPassword;
    }

    public sealed class AlreadyCompleted : FirstAdministratorResult;
}

public sealed record RoleDetails(string Id, string Name, bool Fixed, bool IsDefault, TimeSpan IdleTimeout, IReadOnlyList<string> Permissions)
{
    public long IdleTimeoutMinutes => IdleTimeout.Ticks / TimeSpan.TicksPerMinute;
}

public enum DefaultRoleResult { Changed, Administrator, NotFound, Forbidden }

public enum SaveRoleResult { Saved, InvalidName, InvalidTimeout, InvalidPermissions, Duplicate, NotFound, Forbidden }

public sealed record PermissionChange(string RoleId, string Permission, [property: System.Text.Json.Serialization.JsonRequired] bool Enabled);
public enum SavePermissionsResult { Saved, Invalid, NotFound, Forbidden }

public enum DeleteRoleResult { Deleted, NotFound, Protected, Forbidden }

/// <summary>利用者のログイン、利用者とロールの管理の窓口。</summary>
public interface IUserLogins
{
    Task<CurrentAccount?> GetCurrentAccountAsync(UserSession session, CancellationToken token);

    Task<TimeSpan> GetIdleTimeoutAsync(string userId, CancellationToken token);

    Task<AddUserResult> AddAsync(UserSession actor, string userId, CancellationToken token);

    Task<SaveRoleResult> SaveRoleAsync(UserSession actor, string? roleId, string? name, string? minutes, DateTimeOffset now, CancellationToken token, IReadOnlyList<string>? permissions = null);

    Task<SavePermissionsResult> SavePermissionsAsync(UserSession actor, IReadOnlyList<PermissionChange> changes, CancellationToken token);

    Task<DeleteRoleResult> DeleteRoleAsync(UserSession actor, string roleId, CancellationToken token);

    Task<DefaultRoleResult> SetDefaultRoleAsync(UserSession actor, string roleId, CancellationToken token);

    Task<RoleChangeResult> ChangeRoleAsync(UserSession actor, string userId, string roleId, CancellationToken token);

    Task<PasswordResetResult> ResetPasswordAsync(UserSession actor, string userId, CancellationToken token);

    Task<IReadOnlyList<UserDetails>> ListAsync(DateTimeOffset now, CancellationToken token);

    Task<UnlockResult> UnlockAsync(UserSession actor, string userId, string lockToken, DateTimeOffset now, CancellationToken token);

    Task<UserLoginResult> LoginAsync(string userId, string password, DateTimeOffset now, int limit, TimeSpan lockDuration, CancellationToken token);

    Task<bool> IsCurrentAsync(UserSession session, CancellationToken token);

    Task<PasswordChangeResult> ChangeOwnPasswordAsync(UserSession session, string current, string password,
        int minimumLength, DateTimeOffset now, int limit, TimeSpan lockDuration, CancellationToken token);

    Task<PasswordChangeResult> ChangeInitialPasswordAsync(UserSession session, string password, int minimumLength, CancellationToken token);
}

/// <summary>ロールの一覧の窓口。</summary>
public interface IRoleDirectory
{
    Task<IReadOnlyList<RoleDetails>> ListAsync(CancellationToken token);
}

/// <summary>最初の管理者を作るときの窓口（セットアップのログインと、最初の管理者の作成）。</summary>
public interface IFirstAdministrator
{
    Task<SetupLoginResult> CheckLoginAsync(bool matches, DateTimeOffset now, int failureLimit, TimeSpan lockDuration, CancellationToken cancellationToken);

    Task<bool> IsSetupCompleteAsync(CancellationToken cancellationToken);

    Task<FirstAdministratorResult> CreateAsync(string userId, CancellationToken cancellationToken);
}
