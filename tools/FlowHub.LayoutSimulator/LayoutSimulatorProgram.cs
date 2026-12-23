using System.Diagnostics;
using System.Text;
using FlowHub.Api;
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
        使い方：dotnet run -c Release --project tools/FlowHub.LayoutSimulator -- [--verbose] [--out <フォルダ>] [--seed <種>] [--warm-up <分>] [--measure <分>]
                  [--work-mode <モード>] [--host-delay <秒,秒,…>] [--host <naive|smart|both>] <シナリオのファイル> [<シナリオのファイル>...]
               dotnet run -c Release --project tools/FlowHub.LayoutSimulator -- --load <台数> [--growth <分>] [--measure <分>] [--seed <種>] [--out <フォルダ>]
          終わりの値：0 ＝ すべて流せた、1 ＝ 引数やシナリオが正しくない・止めた、2 ＝ 失敗した案がある・増え続けているものがある（報告は書く）
          --verbose        システムのログ（情報より上）をコンソールに出す
          --out <フォルダ>  報告を書くフォルダ。書かなければ、今のフォルダ。同じ名前のファイルは上書きする
                           （layout-report.md、layout-report.csv。--work-mode で流したときは mode-comparison.md、mode-comparison.csv）
          --seed <種>      乱数の種（シナリオの seed の代わり）。同じ種なら、同じ結果になる
          --warm-up <分>   ならしの時間（シナリオの warmUpMinutes の代わり）。この間の動きは数えない
          --measure <分>   数える時間（シナリオの measureMinutes の代わり）
          --work-mode <モード>  ワークの搬送のモード。integrated（既定。今までどおり、このシステムが運ぶ先を決める）、standard、connected、
                           compare（スタンダードとコネクテッドを続けて流し、比べる表を出す）。standard・connected・compare では、上位の役が搬送を頼む
          --host-delay <秒,…>  上位の役の、反応の遅れ（知らせを受けてから、頼みを出すまで）。コンマで並べたものを、すべて流す（既定 0,5,30）
          --host <種類>    上位の役が、運ぶ先の装置が空いているかを見てから頼むか。naive（見ない）、smart（見る）、both（両方。既定）
          --load <台数>    長時間の負荷試験。AGV・装置・ステーションがこの台数ずつある現場を作って流し（既定は3日ぶん）、
                           メモリーと DB の行の数が増え続けないかを見る（load-report.md）
          --growth <分>    負荷試験で、メモリーと DB の行の数を測る間隔（仮の時刻で。既定 60）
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
            if (arguments.LoadSize is { } size)
            {
                return await LoadAsync(arguments, size, loggers, stop.Token).ConfigureAwait(false);
            }

            // 流す前に、すべてのシナリオを読んで確かめる（途中で書き間違いが見つかって、流したぶんが無駄にならないように）
            var scenarios = arguments.Paths.SelectMany(path => ScenarioFile.Load(path).Expand()).Select(arguments.Apply).ToArray();
            if (arguments.WorkModes.Count > 0)
            {
                return await CompareModesAsync(arguments, scenarios, loggers, stop.Token).ConfigureAwait(false);
            }

            var outcomes = new List<RunOutcome>();
            foreach (var scenario in scenarios)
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

    /// <summary>長時間の負荷試験：大きな現場を作って長く流し、メモリーと DB の行が増え続けないかを、報告に書く。</summary>
    private static async Task<int> LoadAsync(Arguments arguments, int size, ILoggerFactory loggers, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(arguments.OutputDirectory);
        var scenario = arguments.Apply(LargeSite.Create(size, arguments.OutputDirectory));
        var errors = new ErrorWatch(typeof(EscapeImpossibleNotifier).FullName!);
        var growth = new GrowthWatch(TimeSpan.FromMinutes(arguments.GrowthMinutes), sample => Console.WriteLine(GrowthReport.Line(sample)));
        Console.WriteLine(scenario.Name);
        var watch = Stopwatch.StartNew();
        var outcome = await SimulationRun.RunAsync(scenario, loggers, errors, growth, cancellationToken).ConfigureAwait(false);
        var judgement = GrowthJudgement.Of(growth.Samples);
        var text = GrowthReport.Markdown(outcome, watch.Elapsed, errors.AlertCount, growth.Stall, growth.Samples, judgement);
        var path = Path.Combine(arguments.OutputDirectory, "load-report.md");
        await File.WriteAllTextAsync(path, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), cancellationToken).ConfigureAwait(false);
        Console.WriteLine(text);
        Console.WriteLine($"報告を書きました：{Path.GetFullPath(path)}");
        return outcome is RunFailed || judgement is GrowthJudged { Growing.Count: > 0 } ? 2 : 0;
    }

    /// <summary>
    /// ワークの搬送のモード（スタンダード、コネクテッド）で流す。案 × 上位の種類 × 反応の遅れ の組ごとに、書いたモードを続けて流し
    /// （同じ現場・同じ仕事量・同じ乱数の種・同じ上位の決まり）、比べる表を、コンソールと報告のファイルに出す。
    /// </summary>
    private static async Task<int> CompareModesAsync(Arguments arguments, Scenario[] scenarios, ILoggerFactory loggers, CancellationToken cancellationToken)
    {
        var cases = new List<ModeCase>();
        foreach (var scenario in scenarios)
        {
            foreach (var checksVacancy in arguments.HostChecksVacancy)
            {
                foreach (var delay in arguments.HostDelaySeconds)
                {
                    var host = new HostRoleSettings(TimeSpan.FromSeconds(delay), checksVacancy);
                    var outcomes = new List<ModeOutcome>();
                    foreach (var mode in arguments.WorkModes)
                    {
                        var watch = Stopwatch.StartNew();
                        var outcome = await ModeRun.RunAsync(scenario, mode, host, loggers, cancellationToken).ConfigureAwait(false);
                        outcomes.Add(outcome);
                        await Console.Error.WriteLineAsync($"（{scenario.Name}、{host.KindName}、反応の遅れ {delay}秒、{ModeComparison.ModeName(mode)}：{watch.Elapsed.TotalSeconds:F1}秒で流しました）").ConfigureAwait(false);
                    }

                    var compared = new ModeCase(scenario.Name, host, outcomes);
                    cases.Add(compared);
                    foreach (var line in ModeComparison.Lines(compared))
                    {
                        Console.WriteLine(line);
                    }
                }
            }
        }

        Directory.CreateDirectory(arguments.OutputDirectory);
        var markdown = Path.Combine(arguments.OutputDirectory, "mode-comparison.md");
        var csv = Path.Combine(arguments.OutputDirectory, "mode-comparison.csv");
        await File.WriteAllTextAsync(markdown, ModeComparison.Markdown(cases), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), cancellationToken).ConfigureAwait(false);
        await File.WriteAllTextAsync(csv, ModeComparison.Csv(cases), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true), cancellationToken).ConfigureAwait(false); // 表計算で文字が化けないように、BOM を付ける
        Console.WriteLine($"報告を書きました：{Path.GetFullPath(markdown)}、{Path.GetFullPath(csv)}");
        if (cases.Any(c => c.Outcomes.Any(o => o is ModeFailed)))
        {
            await Console.Error.WriteLineAsync("失敗した案があります。報告を見てください。").ConfigureAwait(false);
            return 2;
        }

        return 0;
    }
}
