using System.Runtime.Versioning;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting.WindowsServices;
using Microsoft.Extensions.Logging.EventLog;

namespace FlowHub.Api.Hosting;

/// <summary>
/// Windows サービスとして動かすときの組み立て（製品化の P6）。サービスとして起動されていなければ、何もしない（画面から起動したとき、開発のとき、Linux）。
/// </summary>
internal static class WindowsServiceHosting
{
    /// <summary>サービスの名前と、イベントログの発生元の名前（scripts/service/Install-FlowHubService.ps1 と同じ）。</summary>
    public const string ServiceName = "FlowHub";

    /// <summary>
    /// プログラムの設定を読むフォルダー。サービスは、Windows のフォルダーで始まるので、プログラムのあるフォルダーにする。
    /// サービスでなければ、今までどおり（今のフォルダー）。
    /// </summary>
    public static string? ContentRoot => WindowsServiceHelpers.IsWindowsService() ? AppContext.BaseDirectory : null;

    public static void Configure(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (OperatingSystem.IsWindows() && WindowsServiceHelpers.IsWindowsService())
        {
            AddService(services);
        }
    }

    [SupportedOSPlatform("windows")]
    private static void AddService(IServiceCollection services)
    {
        services.Configure<EventLogSettings>(settings => settings.SourceName = ServiceName);
        services.AddWindowsService(options => options.ServiceName = ServiceName);
        services.AddSingleton<WindowsServiceLifetime>();
        services.Replace(ServiceDescriptor.Singleton<IHostLifetime>(provider => new StartOnceLifetime(provider.GetRequiredService<WindowsServiceLifetime>())));
    }

    /// <summary>
    /// 時間のかかる起動（DB を読む）の前に、Windows へ「始めた」と伝える。このあとで起動に失敗して終わると、Windows は「思わぬ終わり方をした」とみなし、
    /// 決めた時間のあとに起動し直す（DB がまだ動いていない、など）。サービスでなければ何もしない。
    /// </summary>
    public static Task ReportStartedAsync(IServiceProvider services, CancellationToken cancellationToken) =>
        services.GetRequiredService<IHostLifetime>() is StartOnceLifetime lifetime ? lifetime.WaitForStartAsync(cancellationToken) : Task.CompletedTask;

    /// <summary>起動の途中で止めるように頼まれたときに、Windows へ「止まった」と伝える（伝えずに終わると、起動し直されてしまう）。</summary>
    public static Task ReportStoppedAsync(IServiceProvider services) =>
        services.GetRequiredService<IHostLifetime>() is StartOnceLifetime lifetime ? lifetime.StopAsync(CancellationToken.None) : Task.CompletedTask;
}
