using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using FlowHub.Notifications.Contracts;

namespace FlowHub.Api.Hosting;

/// <summary>
/// 画面の HTTPS の証明書（製品化の P7。docs/domain/system.md「セキュリティ」）。設定した場所を1時間に1回読み直し、新しい証明書があれば、止めずに切り替える。
/// 期限の30日前から、1日に1回知らせる。
/// </summary>
/// <remarks>
/// 設定は、ASP.NET Core の書き方（<c>Kestrel:Endpoints:（名前）:Certificate</c>）をそのまま読む：Windows の証明書の置き場所（<c>Subject</c>・<c>Store</c>・<c>Location</c>）か、
/// ファイル（<c>Path</c>・<c>Password</c>・<c>KeyPath</c>）。証明書を書いた口が2つ以上あれば、はじめのものを、すべての HTTPS の口で使う。
/// </remarks>
internal sealed partial class ServerCertificates : IDisposable
{
    /// <summary>読み直す間隔（推奨で決定。2026-12-22。覆せます）。</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    /// <summary>期限のこの長さだけ前から知らせる。</summary>
    public static readonly TimeSpan WarnBefore = TimeSpan.FromDays(30);

    private static readonly TimeSpan NoticeInterval = TimeSpan.FromDays(1);

    /// <summary>「サーバーの証明書として使ってよい」の印。</summary>
    private const string ServerAuthentication = "1.3.6.1.5.5.7.3.1";

    private readonly Func<IReadOnlyList<X509Certificate2>> _load;
    private readonly TimeProvider _timeProvider;
    private volatile X509Certificate2 _current;
    private DateTimeOffset? _noticedAt;
    private ITimer? _timer;
    private int _checking;

    private ServerCertificates(Func<IReadOnlyList<X509Certificate2>> load, TimeProvider timeProvider)
    {
        _load = load;
        _timeProvider = timeProvider;
        // はじめに読めなければ、起動を止める（画面を開けないまま動かさない）。期限が切れていても、読めれば使い、知らせる（AGV と上位の口は動かすため）
        var loaded = load();
        _current = Newest(loaded, timeProvider.GetUtcNow()) ?? loaded.Where(CanServe).MaxBy(certificate => certificate.NotAfter)
            ?? throw new InvalidOperationException("画面の HTTPS の証明書が見つかりません。設定の Kestrel:Endpoints の Certificate と、秘密キーを読む権限を確かめてください（docs/service.md）。");
    }

    /// <summary>今使っている証明書。</summary>
    public X509Certificate2 Current => _current;

    /// <summary>設定に書いた証明書を読む。書いていなければ null。</summary>
    /// <exception cref="InvalidOperationException">書いてあるのに、使える証明書がないとき。</exception>
    public static ServerCertificates? Read(IConfiguration configuration, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(timeProvider);
        var written = configuration.GetSection("Kestrel:Endpoints").GetChildren()
            .Select(endpoint => endpoint.GetSection("Certificate"))
            .FirstOrDefault(certificate => certificate.Exists());
        if (written is null)
        {
            return null;
        }

        return new ServerCertificates(written["Path"] is { Length: > 0 } path ? () => [FromFile(path, written)] : () => FromStore(written), timeProvider);
    }

    /// <summary>すべての HTTPS の口で、つなぎに来るたびに、今の証明書を渡す。</summary>
    public void Use(IWebHostBuilder webHost) =>
        webHost.ConfigureKestrel(kestrel => kestrel.ConfigureHttpsDefaults(https => https.ServerCertificateSelector = (_, _) => _current));

    /// <summary>見張り始める。すぐに1回確かめ、そのあと <see cref="Interval"/> ごとに確かめる。</summary>
    /// <param name="notice">画面で知らせる（題と中身）。</param>
    public void Watch(ILogger logger, Func<LocalizedText, LocalizedText, Task> notice)
    {
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(notice);
        _timer = _timeProvider.CreateTimer(_ => _ = CheckAsync(logger, notice), null, TimeSpan.Zero, Interval);
    }

    public void Dispose() => _timer?.Dispose();

    /// <summary>今使える（期限の中で、秘密キーがあり、サーバーに使ってよい）もののうち、期限がいちばん先のもの。なければ null。</summary>
    public static X509Certificate2? Newest(IEnumerable<X509Certificate2> certificates, DateTimeOffset now) =>
        certificates
            .Where(certificate => CanServe(certificate) && certificate.NotBefore <= now.LocalDateTime && now.LocalDateTime < certificate.NotAfter)
            .MaxBy(certificate => certificate.NotAfter);

    private static bool CanServe(X509Certificate2 certificate)
    {
        var usages = certificate.Extensions.OfType<X509EnhancedKeyUsageExtension>().ToArray();
        return certificate.HasPrivateKey
            && (usages.Length == 0 || usages.Any(usage => usage.EnhancedKeyUsages.Cast<Oid>().Any(oid => oid.Value == ServerAuthentication)));
    }

    private async Task CheckAsync(ILogger logger, Func<LocalizedText, LocalizedText, Task> notice)
    {
        if (Interlocked.Exchange(ref _checking, 1) != 0)
        {
            return; // 前の回がまだ終わっていない
        }

        try
        {
            Reload(logger);
            await NoticeExpiryAsync(logger, notice).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is not OutOfMemoryException)
        {
            LogNoticeFailed(logger, failure); // 次の回に、また試す
        }
        finally
        {
            Volatile.Write(ref _checking, 0);
        }
    }

    private void Reload(ILogger logger)
    {
        try
        {
            if (Newest(_load(), _timeProvider.GetUtcNow()) is { } newest && newest.Thumbprint != _current.Thumbprint)
            {
                _current = newest; // 前のものは、使っているつなぎがあるかもしれないので、Dispose しない
                _noticedAt = null;
                LogSwitched(logger, newest.Subject, newest.NotAfter);
            }
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or CryptographicException or InvalidOperationException)
        {
            LogReloadFailed(logger, failure); // 今の証明書を使い続ける（置き換えている途中かもしれない）
        }
    }

    private async Task NoticeExpiryAsync(ILogger logger, Func<LocalizedText, LocalizedText, Task> notice)
    {
        var now = _timeProvider.GetUtcNow();
        var current = _current;
        var left = current.NotAfter.ToUniversalTime() - now.UtcDateTime;
        if (left > WarnBefore || (_noticedAt is { } last && now - last < NoticeInterval))
        {
            return;
        }

        LogExpiring(logger, current.Subject, current.NotAfter);
        await notice(
            left <= TimeSpan.Zero
                ? new("画面の HTTPS の証明書の期限が切れました", "The HTTPS certificate for the screens has expired")
                : new($"画面の HTTPS の証明書の期限が、あと{Math.Ceiling(left.TotalDays):F0}日で切れます", $"The HTTPS certificate for the screens expires in {Math.Ceiling(left.TotalDays):F0} days"),
            new($"証明書（{current.Subject}）の期限は {current.NotAfter:yyyy-MM-dd HH:mm} です。切れると、画面を開くときに警告が出るか、開けなくなります。新しい証明書を入れてください（FlowHub を止めなくても、1時間のうちに切り替わります。手順は docs/service.md）。", $"The certificate ({current.Subject}) expires at {current.NotAfter:yyyy-MM-dd HH:mm}. After that, browsers will show a warning or refuse to open the screens. Install a new certificate (it takes effect within an hour without stopping FlowHub; see docs/service.md)."))
            .ConfigureAwait(false);
        _noticedAt = now;
    }

    private static X509Certificate2 FromFile(string path, IConfigurationSection written)
    {
        if (written["KeyPath"] is not { Length: > 0 } keyPath)
        {
            return X509CertificateLoader.LoadPkcs12FromFile(path, written["Password"]);
        }

        using var read = written["Password"] is { Length: > 0 } password
            ? X509Certificate2.CreateFromEncryptedPemFile(path, password, keyPath)
            : X509Certificate2.CreateFromPemFile(path, keyPath);
        // Windows は、ファイルから読んだだけの秘密キーを HTTPS に使えないので、読み込み直す
        return X509CertificateLoader.LoadPkcs12(read.Export(X509ContentType.Pkcs12), null);
    }

    private static IReadOnlyList<X509Certificate2> FromStore(IConfigurationSection written)
    {
        var subject = written["Subject"] is { Length: > 0 } name ? name : throw new InvalidOperationException("証明書の設定に、Subject も Path もありません。");
        using var store = new X509Store(
            written["Store"] is { Length: > 0 } storeName ? storeName : nameof(StoreName.My),
            written.GetValue("Location", StoreLocation.CurrentUser),
            OpenFlags.ReadOnly);
        return [.. store.Certificates.Find(X509FindType.FindBySubjectName, subject, validOnly: false)];
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "画面の HTTPS の証明書を切り替えました：{Subject}（期限 {Until}）")]
    private static partial void LogSwitched(ILogger logger, string subject, DateTime until);

    [LoggerMessage(Level = LogLevel.Error, Message = "画面の HTTPS の証明書を読み直せません。今の証明書を使い続けます。")]
    private static partial void LogReloadFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "画面の HTTPS の証明書の期限が近いか、切れています：{Subject}（期限 {Until}）")]
    private static partial void LogExpiring(ILogger logger, string subject, DateTime until);

    [LoggerMessage(Level = LogLevel.Error, Message = "証明書の期限を、画面で知らせられません。1時間後にまた試します。")]
    private static partial void LogNoticeFailed(ILogger logger, Exception exception);
}
