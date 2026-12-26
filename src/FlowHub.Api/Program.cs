using FlowHub.Api.Composition;
using FlowHub.Api.Database;
using FlowHub.Api.Diagnostics;
using FlowHub.Api.Hosting;
using FlowHub.Api.Observability;
using FlowHub.Api.Redundancy;
using FlowHub.Notifications.Contracts;

var migrateOnly = args.Contains(DatabaseMigrations.Argument);
var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = [.. SiteSettings.WithoutPlace(args).Where(arg => arg != DatabaseMigrations.Argument)],
    ContentRootPath = WindowsServiceHosting.ContentRoot,
});
// 現場ごとの設定と秘密を、プログラムと別のフォルダーから読む（場所は現場ごとに変えられる）。開発のときと Windows でないときは、決めたときだけ読む
var place = SiteSettings.PlaceOf(
    args,
    Environment.GetEnvironmentVariable(SiteSettings.EnvironmentVariable),
    OperatingSystem.IsWindows() && !builder.Environment.IsDevelopment()
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "FlowHub")
        : null);
SiteSettings.AddTo(builder.Configuration, place);
if (DiagnosticsBundle.FolderOf(args) is { } diagnosticsFolder)
{
    // 診断の材料をまとめるだけをして終える。設定が誤っていて起動できないときや、FlowHub が動いているときにも使えるよう、
    // 設定を確かめる前に、ログのファイルも開かずに行う
    var bundle = await DiagnosticsBundle.WriteAsync(
        diagnosticsFolder, builder.Configuration, place, builder.Environment.ContentRootPath, TimeProvider.System, CancellationToken.None);
    Console.WriteLine($"診断の材料をまとめました：{bundle}");
    Console.WriteLine("ログには、利用者の ID と物の ID が入っています。社外に出してよいかは、現場の決まりに従ってください。");
    return 0;
}

FlowHubLogging.Configure(
    builder.Logging,
    FileLogSettings.Read(builder.Configuration.GetSection("Logging:File"), builder.Environment.ContentRootPath),
    TimeProvider.System);
using var traces = FlowHubLogging.ListenToTraces();
WindowsServiceHosting.Configure(builder.Services);
// 画面の HTTPS の証明書（作り替えだけなら、口を開かないので読まない）
using var certificates = migrateOnly ? null : ServerCertificates.Read(builder.Configuration, TimeProvider.System);
certificates?.Use(builder.WebHost);
var settings = FlowHubSettings.Read(builder.Configuration, builder.Environment.ContentRootPath);
FlowHubSystem.AddScreenServices(builder.Services, settings.Database, TimeProvider.System);
await using var app = builder.Build();
var readFrom = SiteSettings.Describe(place);
StartupLog.SettingsPlace(app.Logger, readFrom);

if (migrateOnly)
{
    // DB の作り替えだけをして終える（docs/update.md）。画面も AGV の窓口も開かない
    var migrated = await DatabaseMigrations.MigrateAsync(
        settings.Database, app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(DatabaseMigrations)), app.Lifetime.ApplicationStopping);
    return migrated ? 0 : 1;
}

await WindowsServiceHosting.ReportStartedAsync(app.Services, app.Lifetime.ApplicationStopping);
PrimaryHosting primary;
try
{
    // 同じ DB を使うサーバーが2台あっても、主は1台だけ。主になるまで、控えとして待つ
    primary = await PrimaryHosting.WaitForTurnAsync(app, settings.Database, certificates, TimeProvider.System, app.Lifetime.ApplicationStopping);
}
catch (OperationCanceledException) when (app.Lifetime.ApplicationStopping.IsCancellationRequested)
{
    await WindowsServiceHosting.ReportStoppedAsync(app.Services);
    return 0;
}

await using var turn = primary; // 下の system を片付けたあとに、主をやめる
FlowHubSystem started;
try
{
    started = await FlowHubSystem.StartAsync(
        settings, TimeProvider.System, app.Services.GetRequiredService<ILoggerFactory>(), app.Lifetime.ApplicationStopping);
}
catch (OperationCanceledException) when (app.Lifetime.ApplicationStopping.IsCancellationRequested)
{
    // 起動の途中で、サービスを止めるように頼まれた
    await WindowsServiceHosting.ReportStoppedAsync(app.Services);
    return 0;
}

using var system = started;
primary.Guard(app);
ScreenFiles.Use(app);
system.MapEndpoints(app);

certificates?.Watch(app.Services.GetRequiredService<ILogger<ServerCertificates>>(), async (title, detail) =>
{
    await system.Notices.PostAsync(title, detail, NoticeAudience.Administrators, CancellationToken.None);
    await system.AfterWorkAsync(CancellationToken.None);
});

if (await primary.NoticeTakeoverAsync(system.Notices, CancellationToken.None))
{
    await system.AfterWorkAsync(CancellationToken.None);
}

await primary.CloseStandbyAsync();
await app.RunAsync();
return 0;
