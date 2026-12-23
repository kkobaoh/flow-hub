using System.Security.Cryptography;
using System.Text;

namespace FlowHub.Api.Composition;

/// <summary>
/// ログインと初期設定の設定（appsettings の「Identity」）。書いていないものは既定値。窓口は、設定のキーを直に読まず、ここから受け取る。
/// </summary>
/// <remarks>初期設定のパスワードは秘密なので、値を外に出さず、合っているかだけを答える。設定を書き直したら、次のログインから使う。</remarks>
internal sealed class IdentitySettings
{
    /// <summary>初期設定のパスワードの設定のキー。</summary>
    public const string SetupPasswordKey = "Identity:SetupPassword";

    /// <summary>管理者のロールの、操作がないままログインしておける時間の設定のキー（ロールの最初の値にも使う）。</summary>
    public const string AdministratorIdleTimeoutKey = "Identity:Administrator:IdleTimeout";

    private const string SetupIdleTimeoutKey = "Identity:Setup:IdleTimeout";
    private const string LoginFailureLimitKey = "Identity:LoginFailureLimit";
    private const string LockDurationKey = "Identity:LockDuration";
    private const string MinimumPasswordLengthKey = "Identity:MinimumPasswordLength";

    private static readonly TimeSpan DefaultIdleTimeout = TimeSpan.FromHours(8);

    private readonly IConfiguration _configuration;

    /// <exception cref="ArgumentOutOfRangeException">回数、時間、文字数が 0 以下のとき（設定の誤り）。</exception>
    public IdentitySettings(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        _configuration = configuration;
        LoginFailureLimit = configuration.GetValue(LoginFailureLimitKey, 5);
        LockDuration = configuration.GetValue(LockDurationKey, TimeSpan.FromMinutes(15));
        MinimumPasswordLength = configuration.GetValue(MinimumPasswordLengthKey, 8);
        SetupIdleTimeout = configuration.GetValue(SetupIdleTimeoutKey, DefaultIdleTimeout);
        AdministratorIdleTimeout = configuration.GetValue(AdministratorIdleTimeoutKey, DefaultIdleTimeout);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(LoginFailureLimit, LoginFailureLimitKey);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(LockDuration, TimeSpan.Zero, LockDurationKey);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MinimumPasswordLength, MinimumPasswordLengthKey);
    }

    /// <summary>続けて何回ログインに失敗したら、ロックするか。</summary>
    public int LoginFailureLimit { get; }

    /// <summary>ロックする時間。</summary>
    public TimeSpan LockDuration { get; }

    /// <summary>パスワードの最小の文字数。</summary>
    public int MinimumPasswordLength { get; }

    /// <summary>初期設定で、操作がないままログインしておける時間。</summary>
    public TimeSpan SetupIdleTimeout { get; }

    /// <summary>利用者のログインの Cookie の、最初の期限（ログインしたあとは、ロールごとの時間で決め直す）。</summary>
    public TimeSpan AdministratorIdleTimeout { get; }

    /// <summary>初期設定のパスワードと合っているか（設定に書いていなければ、いつも合わない）。比べる時間から中身がもれないようにする。</summary>
    public bool MatchesSetupPassword(string? password)
    {
        var configured = _configuration[SetupPasswordKey];
        return !string.IsNullOrEmpty(configured)
            && password is not null
            && CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(configured)), SHA256.HashData(Encoding.UTF8.GetBytes(password)));
    }
}
