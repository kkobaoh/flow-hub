using FlowHub.Identity.Contracts;
using FlowHub.Identity.Domain;

namespace FlowHub.Identity.Application;

/// <summary>残してある利用者。</summary>
/// <param name="Version">読んだときの版。書き換えるときに、読んだあとに変わっていないかを確かめる。</param>
internal sealed record StoredUser(
    string Id,
    string RoleId,
    string PasswordHash,
    bool MustChangePassword,
    long? LastLoginTicks,
    int Failures,
    long LockedUntilTicks,
    long LockGeneration,
    long Version)
{
    /// <summary>本人が選んだ、画面の言語。</summary>
    public DisplayLanguage Language { get; init; }
}

/// <summary>残してあるロール（パーミッションの名前を含む）。</summary>
internal sealed record StoredRole(string Id, string Name, bool IsDefault, long IdleTimeoutTicks, IReadOnlyList<string> Permissions);

/// <summary>利用者と、そのロールの名前とパーミッション。</summary>
internal sealed record StoredAccount(StoredUser User, string RoleName, IReadOnlyList<string> Permissions);

/// <summary>初期設定のログインの失敗の数え方と、その版。</summary>
internal sealed record StoredSetupLogin(LoginAttempts State, long Version);

/// <summary>サーバーに残したログイン。</summary>
/// <param name="LastSeenTicks">最後に使った時刻（UTC の tick。1分ごとに書く）。</param>
internal sealed record StoredSession(string Id, string UserId, long LastSeenTicks);

/// <summary>セッションと、その利用者のロールのログインしておける時間（片付けの判断に使う）。</summary>
internal sealed record StoredSessionExpiry(string Id, long LastSeenTicks, long IdleTimeoutTicks);

/// <summary>
/// 利用者とロールの保存先。1つずつの読み書きと、利用者とロールの管理の作業（<see cref="IIdentityWork"/>）を始める入り口。
/// </summary>
internal interface IIdentityRepository
{
    /// <summary>
    /// 利用者とロールの管理の作業を始める。管理者のロールを押さえ、管理者の確かめから書き込みまでを、ほかの管理の作業と重ならないようにする。
    /// 書いたものは <see cref="IIdentityWork.CommitAsync"/> で確定し、確定しないまま閉じたら捨てる。
    /// </summary>
    Task<IIdentityWork> BeginAdministrationAsync(CancellationToken token);

    Task<StoredUser?> FindUserAsync(string userId, CancellationToken token);

    /// <summary>利用者と、そのロールの名前とパーミッション。利用者がいなければ null。</summary>
    Task<StoredAccount?> FindAccountAsync(string userId, CancellationToken token);

    /// <summary>利用者のロールの、操作がないままログインしておける時間（tick）。</summary>
    Task<long> IdleTimeoutTicksAsync(string userId, CancellationToken token);

    Task<IReadOnlyList<StoredUser>> ListUsersAsync(CancellationToken token);

    Task<IReadOnlyList<StoredRole>> ListRolesAsync(CancellationToken token);

    /// <summary>
    /// 利用者を書き換える（<paramref name="next"/> の版は、読んだときの版）。読んだあとにほかで書き換わっていれば、書かずに false。
    /// </summary>
    Task<bool> TryUpdateUserAsync(StoredUser next, CancellationToken token);

    Task<bool> IsSetupCompleteAsync(CancellationToken token);

    Task<StoredSetupLogin> ReadSetupLoginAsync(CancellationToken token);

    /// <summary>初期設定のログインの失敗の数え方を書き換える。読んだあとにほかで書き換わっていれば、書かずに false。</summary>
    Task<bool> TrySaveSetupLoginAsync(LoginAttempts next, long expectedVersion, CancellationToken token);

    /// <summary>最初の管理者を加え、初期設定を終えたことを、いっしょに残す。もう終わっていれば、何も残さずに false。</summary>
    Task<bool> TryCompleteSetupAsync(StoredUser administrator, CancellationToken token);

    Task AddSessionAsync(StoredSession session, CancellationToken token);

    Task<StoredSession?> FindSessionAsync(string id, CancellationToken token);

    /// <summary>最後に使った時刻を書き直す。もうなければ、何もしない。</summary>
    Task TouchSessionAsync(string id, long lastSeenTicks, CancellationToken token);

    /// <summary>すべてのセッションと、その利用者のロールのログインしておける時間（利用者がいなければ 0）。</summary>
    Task<IReadOnlyList<StoredSessionExpiry>> ListSessionExpiriesAsync(CancellationToken token);

    /// <summary>そのセッションたちを消す。もうないものは、とばす。</summary>
    Task DeleteSessionsAsync(IReadOnlyCollection<string> ids, CancellationToken token);
}

/// <summary>
/// 利用者とロールの管理の作業（1つのトランザクション）。読んだものは、確定するまでほかの管理の作業に変えられない。
/// </summary>
internal interface IIdentityWork : IAsyncDisposable
{
    Task<StoredUser?> FindUserAsync(string userId, CancellationToken token);

    Task<StoredRole?> FindRoleAsync(string roleId, CancellationToken token);

    /// <summary>そのロールたち（見つかったものだけ）。</summary>
    Task<IReadOnlyList<StoredRole>> FindRolesAsync(IReadOnlyCollection<string> roleIds, CancellationToken token);

    /// <summary>ほかのロールが、その名前を使っているか。</summary>
    Task<bool> RoleNameTakenAsync(string name, string exceptRoleId, CancellationToken token);

    /// <summary>デフォルトにしてあるロール。</summary>
    Task<IReadOnlyList<string>> DefaultRoleIdsAsync(CancellationToken token);

    /// <summary>そのロールの利用者がいるか（<paramref name="exceptUserId"/> の利用者は数えない）。</summary>
    Task<bool> AnyUserWithRoleAsync(string roleId, string? exceptUserId, CancellationToken token);

    /// <summary>利用者を加える。同じ ID の利用者がもういれば、加えずに false。</summary>
    Task<bool> TryAddUserAsync(StoredUser user, CancellationToken token);

    /// <summary>ロールを加える（パーミッションも）。</summary>
    Task AddRoleAsync(StoredRole role, CancellationToken token);

    /// <summary>ロールの名前と、操作がないままログインしておける時間を書き換える。</summary>
    Task UpdateRoleAsync(string roleId, string name, long idleTimeoutTicks, CancellationToken token);

    /// <summary>ロールのパーミッションを、この並びにそろえる。</summary>
    Task SetPermissionsAsync(string roleId, IReadOnlyCollection<string> permissions, CancellationToken token);

    Task DeleteRoleAsync(string roleId, CancellationToken token);

    /// <summary>デフォルトのロールを、そのロールだけにする。</summary>
    Task SetDefaultRoleAsync(string roleId, CancellationToken token);

    /// <summary>利用者を書き換える（<paramref name="next"/> の版は、読んだときの版）。読んだあとにほかで書き換わっていれば、書かずに false。</summary>
    Task<bool> TryUpdateUserAsync(StoredUser next, CancellationToken token);

    Task CommitAsync(CancellationToken token);
}
