using FlowHub.Api.Hosting;

namespace FlowHub.Api.Redundancy;

/// <summary>控えのあいだだけ、主と同じ口を開く小さなサーバー。死活監視に答え、ほかは断る（<see cref="ServingGate"/>）。</summary>
internal sealed partial class StandbyServer : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly CancellationTokenRegistration _stopping;

    private StandbyServer(WebApplication app, CancellationTokenRegistration stopping) => (_app, _stopping) = (app, stopping);

    /// <summary>口を開く。開けなければ（同じ機械で主が動いているなど）、警告だけを残し、口を開かずに待つ（null を返す）。</summary>
    /// <param name="main">主になったら動かすアプリ。設定・ログ・止める頼みを、これと同じにする。</param>
    public static async Task<StandbyServer?> OpenAsync(WebApplication main, ServerCertificates? certificates, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(main);
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ContentRootPath = main.Environment.ContentRootPath,
            EnvironmentName = main.Environment.EnvironmentName,
        });
        builder.Configuration.AddConfiguration(main.Configuration);
        builder.Services.AddSingleton(main.Services.GetRequiredService<ILoggerFactory>());
        certificates?.Use(builder.WebHost);
        var app = builder.Build();
        app.Run(ServingGate.AnswerAsync);
        try
        {
            await app.StartAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (IOException failure)
        {
            LogCannotOpen(main.Logger, failure);
            await app.DisposeAsync().ConfigureAwait(false);
            return null;
        }
        catch
        {
            await app.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        // 止めるように頼まれたら（Ctrl+C など）、待つのもやめる
        return new StandbyServer(app, app.Lifetime.ApplicationStopping.Register(main.Lifetime.StopApplication));
    }

    /// <summary>口を閉じる（主として開く前に）。</summary>
    public async ValueTask DisposeAsync()
    {
        await _stopping.DisposeAsync().ConfigureAwait(false);
        await _app.StopAsync(CancellationToken.None).ConfigureAwait(false);
        await _app.DisposeAsync().ConfigureAwait(false);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "控えの口を開けません（同じ機械で主が動いている、など）。口を開かずに、控えのまま待ちます。")]
    private static partial void LogCannotOpen(ILogger logger, Exception failure);
}
