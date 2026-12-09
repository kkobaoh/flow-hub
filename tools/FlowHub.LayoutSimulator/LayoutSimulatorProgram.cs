using System.Diagnostics;
using System.Text;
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
        使い方：dotnet run -c Release --project tools/FlowHub.LayoutSimulator -- [--verbose] [--out <フォルダ>] <シナリオのファイル> [<シナリオのファイル>...]
          終わりの値：0 ＝ すべて流せた、1 ＝ 引数やシナリオが正しくない・止めた、2 ＝ 失敗した案がある（報告は書く）
          --verbose        システムのログ（情報より上）をコンソールに出す
          --out <フォルダ>  報告（layout-report.md、layout-report.csv）を書くフォルダ。書かなければ、今のフォルダ。同じ名前のファイルは上書きする
        """;

    public static async Task<int> Main(string[] args)
    {
        if (!Arguments.TryParse(args, out var arguments))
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
            using var loggers = arguments.Verbose
                ? LoggerFactory.Create(builder => builder.AddSimpleConsole(o => o.SingleLine = true).SetMinimumLevel(LogLevel.Information))
                : NullLoggerFactory.Instance;
            // 流す前に、すべてのシナリオを読んで確かめる（途中で書き間違いが見つかって、流したぶんが無駄にならないように）
            var outcomes = new List<RunOutcome>();
            foreach (var scenario in arguments.Paths.SelectMany(path => Scenario.Load(path).Expand()).ToArray())
            {
                var watch = Stopwatch.StartNew();
                var outcome = await SimulationRun.RunAsync(scenario, loggers, stop.Token).ConfigureAwait(false);
                outcomes.Add(outcome);
                if (outcome is not RunSummary summary)
                {
                    var failed = (RunFailed)outcome;
                    Console.WriteLine($"{failed.Name}：失敗しました（流し始めてから {failed.Simulated.TotalMinutes:F0}分のところ）。数字は出しません。わけ：{failed.Reason}");
                    continue;
                }

                Console.WriteLine($"{summary.Name}：{summary.Simulated.TotalMinutes:F0}分ぶんを {watch.Elapsed.TotalSeconds:F1}秒で流し、消耗品を {summary.ConsumablesUsed}個使い終えました{(summary.Report.WorksIncluded ? $"（入庫したワーク {summary.WorksEntered}個）" : "")}。");
                foreach (var line in ReportText.Lines(summary.Report))
                {
                    Console.WriteLine($"  {line}");
                }
            }

            Directory.CreateDirectory(arguments.OutputDirectory);
            var markdown = Path.Combine(arguments.OutputDirectory, "layout-report.md");
            var csv = Path.Combine(arguments.OutputDirectory, "layout-report.csv");
            await File.WriteAllTextAsync(markdown, ComparisonReport.Markdown(outcomes), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), stop.Token).ConfigureAwait(false);
            await File.WriteAllTextAsync(csv, ComparisonReport.Csv(outcomes), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true), stop.Token).ConfigureAwait(false); // 表計算で文字が化けないように、BOM を付ける
            Console.WriteLine($"報告を書きました：{Path.GetFullPath(markdown)}、{Path.GetFullPath(csv)}");
            if (outcomes.Any(o => o is RunFailed))
            {
                await Console.Error.WriteLineAsync("失敗した案があります。報告を見てください。").ConfigureAwait(false);
                return 2;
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
