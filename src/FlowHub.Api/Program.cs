using FlowHub.Api.Composition;
using FlowHub.Api.Observability;

var builder = WebApplication.CreateBuilder(args);
FlowHubLogging.Configure(
    builder.Logging,
    FileLogSettings.Read(builder.Configuration.GetSection("Logging:File"), builder.Environment.ContentRootPath),
    TimeProvider.System);
using var traces = FlowHubLogging.ListenToTraces();
var settings = FlowHubSettings.Read(builder.Configuration, builder.Environment.ContentRootPath);
FlowHubSystem.AddScreenServices(builder.Services, settings.Database);
await using var app = builder.Build();

using var system = await FlowHubSystem.StartAsync(
    settings, TimeProvider.System, app.Services.GetRequiredService<ILoggerFactory>(), app.Lifetime.ApplicationStopping);
system.MapEndpoints(app);

await app.RunAsync();
