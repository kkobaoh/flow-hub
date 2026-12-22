using FlowHub.Api.Composition;
using FlowHub.Api.Database;
using FlowHub.Api.Observability;

var migrateOnly = args.Contains(DatabaseMigrations.Argument);
var builder = WebApplication.CreateBuilder([.. args.Where(arg => arg != DatabaseMigrations.Argument)]);
FlowHubLogging.Configure(
    builder.Logging,
    FileLogSettings.Read(builder.Configuration.GetSection("Logging:File"), builder.Environment.ContentRootPath),
    TimeProvider.System);
using var traces = FlowHubLogging.ListenToTraces();
var settings = FlowHubSettings.Read(builder.Configuration, builder.Environment.ContentRootPath);
FlowHubSystem.AddScreenServices(builder.Services, settings.Database);
await using var app = builder.Build();

if (migrateOnly)
{
    // DB の作り替えだけをして終える（docs/update.md）。画面も AGV の窓口も開かない
    var migrated = await DatabaseMigrations.MigrateAsync(
        settings.Database, app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(DatabaseMigrations)), app.Lifetime.ApplicationStopping);
    return migrated ? 0 : 1;
}

using var system = await FlowHubSystem.StartAsync(
    settings, TimeProvider.System, app.Services.GetRequiredService<ILoggerFactory>(), app.Lifetime.ApplicationStopping);
system.MapEndpoints(app);

await app.RunAsync();
return 0;
