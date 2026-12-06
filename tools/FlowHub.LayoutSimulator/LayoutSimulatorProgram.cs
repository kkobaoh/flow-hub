using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FlowHub.LayoutSimulator;

/// <summary>
/// 入り口。引数のシナリオのファイルを順に流し、要約を出す。
/// （名前を Program にしないのは、参照している組み立てと AGV のシミュレーターの Program と重なるため。）
/// </summary>
internal static class LayoutSimulatorProgram
{
    private const string Usage = """
        使い方：dotnet run -c Release --project tools/FlowHub.LayoutSimulator -- [--verbose] <シナリオのファイル> [<シナリオのファイル>...]
          --verbose  システムのログ（情報より上）をコンソールに出す
        """;

    public static async Task<int> Main(string[] args)
    {
        var verbose = args.Contains("--verbose", StringComparer.Ordinal);
        string[] paths = [.. args.Where(a => a != "--verbose")];
        if (paths.Length == 0)
        {
            await Console.Error.WriteLineAsync(Usage).ConfigureAwait(false);
            return 1;
        }

        using var stop = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            stop.Cancel();
        };

        try
        {
            using var loggers = verbose
                ? LoggerFactory.Create(builder => builder.AddSimpleConsole(o => o.SingleLine = true).SetMinimumLevel(LogLevel.Information))
                : NullLoggerFactory.Instance;
            foreach (var path in paths)
            {
                var scenario = Scenario.Load(path);
                var watch = Stopwatch.StartNew();
                var summary = await SimulationRun.RunAsync(scenario, loggers, stop.Token).ConfigureAwait(false);
                Console.WriteLine($"{summary.Name}：{summary.Simulated.TotalMinutes:F0}分ぶんを {watch.Elapsed.TotalSeconds:F1}秒で流し、消耗品を {summary.ConsumablesUsed}個使い終えました。");
                foreach (var line in ReportText.Lines(summary.Report))
                {
                    Console.WriteLine($"  {line}");
                }
            }
        }
        catch (ArgumentException e)
        {
            await Console.Error.WriteLineAsync(e.Message).ConfigureAwait(false);
            return 1;
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            await Console.Error.WriteLineAsync("止めました。").ConfigureAwait(false);
            return 1;
        }

        return 0;
    }
}
