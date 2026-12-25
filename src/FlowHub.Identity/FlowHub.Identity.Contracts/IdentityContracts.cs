namespace FlowHub.Identity.Contracts;

public sealed record UserSession(string UserId, string CredentialStamp, bool MustChangePassword);

/// <summary>
/// サーバーに残したログイン（セッション）の番号。ログインの Cookie に入れ、ログアウトで消す（docs/screens.md「パスワードとログインの決まり」）。
/// 32桁の16進数。
/// </summary>
public sealed record LoginSessionId
{
    public LoginSessionId(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value.Length != 32 || !value.All(char.IsAsciiHexDigit))
        {
            throw new ArgumentException("セッションの番号は、32桁の16進数です。", nameof(value));
        }

        Value = value;
    }

    public string Value { get; }

    public override string ToString() => Value;
}

/// <summary>ログインしている人。</summary>
/// <param name="Language">その人が選んだ、画面の言語。</param>
public sealed record CurrentAccount(string UserId, string RoleName, IReadOnlyList<string> Permissions, DisplayLanguage Language);

/// <summary>画面の言語（利用者ごとに選ぶ。docs/screens.md「言語」）。</summary>
public enum DisplayLanguage
{
    /// <summary>まだ選んでいない（どの言語で出すかは、画面が決める）。</summary>
    NotChosen,

    Japanese,

    English,
}

public enum ChooseLanguageResult { Chosen, Expired }

public enum RoleChangeResult { Changed, Forbidden, NotFound, LastAdministrator }

public enum UnlockResult { Unlocked, Forbidden, NotFound, LockChanged }

/// <param name="Lock">ログインのロック（かかっていれば、期限と、画面で見たロックを見分ける印）。</param>
/// <param name="LastLogin">最後にログインした日時（まだなら、ログインしていない）。</param>
public sealed record UserDetails(string Id, string Role, bool MustChangePassword, UserLock Lock, LastLogin LastLogin);

/// <summary>ログインのロック。</summary>
public abstract record UserLock
{
    public static UserLock None { get; } = new NotLocked();
}

/// <summary>ロックはかかっていない。</summary>
public sealed record NotLocked : UserLock;

/// <summary>期限までロックがかかっている。</summary>
/// <param name="Token">画面で見たロックを見分ける印（解くときに渡す）。</param>
public sealed record LockedUntil(DateTimeOffset Until, string Token) : UserLock;

/// <summary>最後にログインした日時。</summary>
public abstract record LastLogin
{
    public static LastLogin Never { get; } = new NeverLoggedIn();
}

/// <summary>まだログインしていない。</summary>
public sealed record NeverLoggedIn : LastLogin;

/// <summary>最後にログインした日時。</summary>
public sealed record LoggedInAt(DateTimeOffset At) : LastLogin;

/// <summary>ロールを保存する先（新しいロールか、今あるロールか）。</summary>
public abstract record RoleSaveTarget
{
    public static RoleSaveTarget New { get; } = new NewRole();

    public static RoleSaveTarget Existing(string roleId) => new ExistingRole(roleId);
}

/// <summary>新しいロールを加える。</summary>
public sealed record NewRole : RoleSaveTarget;

/// <summary>今あるロールを直す。</summary>
public sealed record ExistingRole(string RoleId) : RoleSaveTarget;

/// <summary>ロールを保存するときのパーミッション（新しいロールにだけ付けられる）。</summary>
public abstract record PermissionSelection
{
    /// <summary>パーミッションを指定しない。</summary>
    public static PermissionSelection NotGiven { get; } = new PermissionsNotGiven();

    public static PermissionSelection Of(IReadOnlyList<string> permissions) => new PermissionsGiven(permissions);
}

/// <summary>パーミッションを指定しない。</summary>
public sealed record PermissionsNotGiven : PermissionSelection;

/// <summary>このパーミッションを付ける。</summary>
public sealed record PermissionsGiven(IReadOnlyList<string> Permissions) : PermissionSelection;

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

    /// <summary>ID が空か、初期設定専用の setup なので、作らない。</summary>
    public sealed class InvalidId : FirstAdministratorResult;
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

    /// <summary>本人が、画面の言語を選ぶ（どの端末でも、その言語で出す）。</summary>
    Task<ChooseLanguageResult> ChooseLanguageAsync(UserSession session, DisplayLanguage language, CancellationToken token);

    Task<TimeSpan> GetIdleTimeoutAsync(string userId, CancellationToken token);

    Task<AddUserResult> AddAsync(UserSession actor, string userId, CancellationToken token);

    /// <param name="name">ロールの名前（前後の空白は除く）。</param>
    /// <param name="minutes">操作がないままログインしておける時間（分。画面で入れた文字のまま）。</param>
    Task<SaveRoleResult> SaveRoleAsync(UserSession actor, RoleSaveTarget target, string name, string minutes, PermissionSelection permissions, DateTimeOffset now, CancellationToken token);

    Task<SavePermissionsResult> SavePermissionsAsync(UserSession actor, IReadOnlyList<PermissionChange> changes, CancellationToken token);

    Task<DeleteRoleResult> DeleteRoleAsync(UserSession actor, string roleId, CancellationToken token);

    Task<DefaultRoleResult> SetDefaultRoleAsync(UserSession actor, string roleId, CancellationToken token);

    Task<RoleChangeResult> ChangeRoleAsync(UserSession actor, string userId, string roleId, CancellationToken token);

    Task<PasswordResetResult> ResetPasswordAsync(UserSession actor, string userId, CancellationToken token);

    Task<IReadOnlyList<UserDetails>> ListAsync(DateTimeOffset now, CancellationToken token);

    Task<UnlockResult> UnlockAsync(UserSession actor, string userId, string lockToken, DateTimeOffset now, CancellationToken token);

    Task<UserLoginResult> LoginAsync(string userId, string password, DateTimeOffset now, int limit, TimeSpan lockDuration, CancellationToken token);

    Task<bool> IsCurrentAsync(UserSession session, CancellationToken token);

    /// <summary>
    /// ログインしたので、セッションを残して番号を返す。あわせて、ログインしたままの時間を過ぎたセッションをまとめて消す。
    /// </summary>
    Task<LoginSessionId> StartSessionAsync(string userId, DateTimeOffset now, CancellationToken token);

    /// <summary>
    /// そのセッションが残っていて、その利用者のものか（ログアウトしていないか）。使ったので、最後に使った時刻を残す（1分ごと）。
    /// </summary>
    Task<bool> IsSessionActiveAsync(LoginSessionId session, string userId, DateTimeOffset now, CancellationToken token);

    /// <summary>ログアウトしたので、そのセッションだけを消す（ほかの端末のログインはそのまま）。もうなければ、何もしない。</summary>
    Task EndSessionAsync(LoginSessionId session, CancellationToken token);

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
