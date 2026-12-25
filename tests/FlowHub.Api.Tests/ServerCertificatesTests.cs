using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using FlowHub.Api.Hosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace FlowHub.Api.Tests;

/// <summary>画面の HTTPS の証明書を、止めずに切り替え、期限を知らせる部品（製品化の P7）のテスト。</summary>
public sealed class ServerCertificatesTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 9, 0, 0, TimeSpan.Zero);

    private readonly string _directory = Directory.CreateTempSubdirectory("flowhub-cert-").FullName;
    private readonly FakeTimeProvider _time = new(Now);
    private readonly RecordingLoggerProvider _logs = new();
    private readonly List<X509Certificate2> _made = [];

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _made.ForEach(certificate => certificate.Dispose());
        _logs.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    private X509Certificate2 Make(DateTimeOffset from, DateTimeOffset until, string usage = "1.3.6.1.5.5.7.3.1")
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid(usage)], critical: false));
        var certificate = request.CreateSelfSigned(from, until);
        _made.Add(certificate);
        return certificate;
    }

    private string Save(X509Certificate2 certificate)
    {
        var path = Path.Combine(_directory, "server.pfx");
        File.WriteAllBytes(path, certificate.Export(X509ContentType.Pkcs12, "pw"));
        return path;
    }

    private static IConfiguration Settings(string path) => new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["Kestrel:Endpoints:Https:Url"] = "https://127.0.0.1:0",
        ["Kestrel:Endpoints:Https:Certificate:Path"] = path,
        ["Kestrel:Endpoints:Https:Certificate:Password"] = "pw",
    }).Build();

    private ServerCertificates Open(string path) =>
        ServerCertificates.Read(Settings(path), _time) ?? throw new InvalidOperationException("証明書の設定を読めません。");

    [Fact]
    public void 今使えるもののうち期限がいちばん先のものを選ぶ()
    {
        var old = Make(Now.AddDays(-300), Now.AddDays(5));
        var renewed = Make(Now.AddDays(-1), Now.AddDays(365));
        var future = Make(Now.AddDays(1), Now.AddDays(800));
        var forClients = Make(Now.AddDays(-1), Now.AddDays(900), "1.3.6.1.5.5.7.3.2");
        using var withoutKey = X509CertificateLoader.LoadCertificate(Make(Now.AddDays(-1), Now.AddDays(900)).RawData);

        Assert.Same(renewed, ServerCertificates.Newest([old, future, renewed, forClients, withoutKey], Now));
        Assert.Null(ServerCertificates.Newest([future, Make(Now.AddDays(-10), Now.AddDays(-1))], Now));
    }

    [Fact]
    public void 証明書を書いていなければ何もしない() =>
        Assert.Null(ServerCertificates.Read(new ConfigurationBuilder().Build(), _time));

    [Fact]
    public async Task 置き換えたファイルを1時間のうちに読み直して新しいつなぎから使う()
    {
        var first = Make(Now.AddDays(-1), Now.AddDays(100));
        var second = Make(Now.AddDays(-1), Now.AddDays(400));
        var path = Save(first);
        using var certificates = Open(path);
        var builder = WebApplication.CreateBuilder(); // 本番と同じ組み立て（HTTPS の設定を読む）
        builder.Configuration.AddConfiguration(Settings(path));
        certificates.Use(builder.WebHost);
        await using var app = builder.Build();
        await app.StartAsync(Token);
        var address = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First());
        certificates.Watch(_logs.CreateLogger("c"), (_, _) => Task.CompletedTask);

        Assert.Equal(first.Thumbprint, await PresentedAsync(address));
        Save(second);
        Assert.Equal(first.Thumbprint, await PresentedAsync(address));
        _time.Advance(TimeSpan.FromHours(1));

        Assert.Equal(second.Thumbprint, await PresentedAsync(address));
        Assert.Contains(_logs.Entries, entry => entry.Message.Contains("切り替えました", StringComparison.Ordinal));
    }

    [Fact]
    public void 読めなくなっても今の証明書を使い続けて知らせる()
    {
        var first = Make(Now.AddDays(-1), Now.AddDays(100));
        var path = Save(first);
        using var certificates = Open(path);
        certificates.Watch(_logs.CreateLogger("c"), (_, _) => Task.CompletedTask);

        File.WriteAllText(path, "壊れたファイル");
        _time.Advance(TimeSpan.FromHours(1));

        Assert.Equal(first.Thumbprint, certificates.Current.Thumbprint);
        Assert.Contains(_logs.Entries, entry => entry.Level == LogLevel.Error);
    }

    [Fact]
    public void 期限の30日前から1日に1回知らせる()
    {
        var noticed = new List<string>();
        using var certificates = Open(Save(Make(Now.AddDays(-1), Now.AddDays(31))));
        certificates.Watch(_logs.CreateLogger("c"), (title, _) =>
        {
            noticed.Add(title.Japanese);
            return Task.CompletedTask;
        });

        Assert.Empty(noticed); // 31日前
        _time.Advance(TimeSpan.FromDays(1));
        Assert.Single(noticed); // ちょうど30日前
        _time.Advance(TimeSpan.FromHours(23));
        Assert.Single(noticed);
        _time.Advance(TimeSpan.FromHours(1));
        Assert.Equal(2, noticed.Count);
        _time.Advance(TimeSpan.FromDays(30));
        Assert.Contains("切れました", noticed[^1], StringComparison.Ordinal);
    }

    [Fact]
    public void 知らせに失敗しても見張りを続ける()
    {
        using var certificates = Open(Save(Make(Now.AddDays(-1), Now.AddDays(10))));
        var tried = 0;
        certificates.Watch(_logs.CreateLogger("c"), (_, _) =>
        {
            tried++;
            return Task.FromException(new InvalidOperationException("DB が止まっている"));
        });
        _time.Advance(TimeSpan.FromHours(1)); // 知らせられなかったので、次の回にまた試す

        Assert.Equal(2, tried);
        Assert.Contains(_logs.Entries, entry => entry.Level == LogLevel.Error);
    }

    private async Task<string> PresentedAsync(Uri address)
    {
        using var client = new System.Net.Sockets.TcpClient();
        await client.ConnectAsync(address.Host, address.Port, Token);
        string? thumbprint = null;
        await using var stream = new SslStream(client.GetStream(), leaveInnerStreamOpen: false, (_, presented, _, _) =>
        {
            thumbprint = presented?.GetCertHashString();
            return _made.Any(made => made.Thumbprint == thumbprint); // 自分で作ったものだけを受け入れる
        });
        await stream.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = "localhost" }, Token);
        return thumbprint!;
    }
}
