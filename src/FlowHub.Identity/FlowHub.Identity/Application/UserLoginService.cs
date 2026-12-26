using FlowHub.Identity.Contracts;

namespace FlowHub.Identity.Application;

/// <summary>
/// 利用者のログインと、利用者とロールの管理の窓口（<see cref="IUserLogins"/>）。中身は、役割ごとのクラスに振り分けるだけ。
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><see cref="UserAuthentication"/>：ログインとセッション、本人が選ぶ画面の言語。</item>
/// <item><see cref="PasswordChanges"/>：本人がパスワードを変える。</item>
/// <item><see cref="UserAdministration"/>：利用者の管理。</item>
/// <item><see cref="RoleAdministration"/>：ロールの管理。</item>
/// </list>
/// DB とのやり取りは、どれも同じ <see cref="IIdentityRepository"/> を通す。
/// </remarks>
internal sealed class UserLoginService(IIdentityRepository repository) : IUserLogins
{
    private readonly UserAuthentication _authentication = new(repository);
    private readonly PasswordChanges _passwords = new(repository);
    private readonly UserAdministration _users = new(repository);
    private readonly RoleAdministration _roles = new(repository);

    public Task<CurrentAccount?> GetCurrentAccountAsync(UserSession session, CancellationToken token) =>
        _authentication.GetCurrentAccountAsync(session, token);

    public Task<ChooseLanguageResult> ChooseLanguageAsync(UserSession session, DisplayLanguage language, CancellationToken token) =>
        _authentication.ChooseLanguageAsync(session, language, token);

    public Task<TimeSpan> GetIdleTimeoutAsync(string userId, CancellationToken token) =>
        _authentication.GetIdleTimeoutAsync(userId, token);

    public Task<UserLoginResult> LoginAsync(string userId, string password, DateTimeOffset now, int limit, TimeSpan lockDuration, CancellationToken token) =>
        _authentication.LoginAsync(userId, password, now, limit, lockDuration, token);

    public Task<LoginSessionId> StartSessionAsync(string userId, DateTimeOffset now, CancellationToken token) =>
        _authentication.StartSessionAsync(userId, now, token);

    public Task<bool> IsSessionActiveAsync(LoginSessionId session, string userId, DateTimeOffset now, CancellationToken token) =>
        _authentication.IsSessionActiveAsync(session, userId, now, token);

    public Task EndSessionAsync(LoginSessionId session, CancellationToken token) =>
        _authentication.EndSessionAsync(session, token);

    public Task<bool> IsCurrentAsync(UserSession session, CancellationToken token) =>
        _authentication.IsCurrentAsync(session, token);

    public Task<PasswordChangeResult> ChangeOwnPasswordAsync(UserSession session, string current, string password,
        int minimumLength, DateTimeOffset now, int limit, TimeSpan lockDuration, CancellationToken token) =>
        _passwords.ChangeOwnPasswordAsync(session, current, password, minimumLength, now, limit, lockDuration, token);

    public Task<PasswordChangeResult> ChangeInitialPasswordAsync(UserSession session, string password, int minimumLength, CancellationToken token) =>
        _passwords.ChangeInitialPasswordAsync(session, password, minimumLength, token);

    public Task<AddUserResult> AddAsync(UserSession actor, string userId, CancellationToken token) =>
        _users.AddAsync(actor, userId, token);

    public Task<RoleChangeResult> ChangeRoleAsync(UserSession actor, string userId, string roleId, CancellationToken token) =>
        _users.ChangeRoleAsync(actor, userId, roleId, token);

    public Task<PasswordResetResult> ResetPasswordAsync(UserSession actor, string userId, CancellationToken token) =>
        _users.ResetPasswordAsync(actor, userId, token);

    public Task<IReadOnlyList<UserDetails>> ListAsync(DateTimeOffset now, CancellationToken token) =>
        _users.ListAsync(now, token);

    public Task<UnlockResult> UnlockAsync(UserSession actor, string userId, string lockToken, DateTimeOffset now, CancellationToken token) =>
        _users.UnlockAsync(actor, userId, lockToken, now, token);

    public Task<SaveRoleResult> SaveRoleAsync(UserSession actor, RoleSaveTarget target, string name, string minutes, PermissionSelection permissions, DateTimeOffset now, CancellationToken token) =>
        _roles.SaveRoleAsync(actor, target, name, minutes, permissions, now, token);

    public Task<SavePermissionsResult> SavePermissionsAsync(UserSession actor, IReadOnlyList<PermissionChange> changes, CancellationToken token) =>
        _roles.SavePermissionsAsync(actor, changes, token);

    public Task<DeleteRoleResult> DeleteRoleAsync(UserSession actor, string roleId, CancellationToken token) =>
        _roles.DeleteRoleAsync(actor, roleId, token);

    public Task<DefaultRoleResult> SetDefaultRoleAsync(UserSession actor, string roleId, CancellationToken token) =>
        _roles.SetDefaultRoleAsync(actor, roleId, token);
}
