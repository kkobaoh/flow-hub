using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using FlowHub.HostLink.Contracts;

namespace FlowHub.LayoutSimulator;

/// <summary>起動の引数。</summary>
/// <param name="Verbose">システムのログをコンソールに出すか。</param>
/// <param name="OutputDirectory">報告を書くフォルダ。</param>
/// <param name="Paths">シナリオのファイル（1つ以上）。</param>
internal sealed record Arguments(bool Verbose, string OutputDirectory, IReadOnlyList<string> Paths)
{
    /// <summary>
    /// 流す、ワークの搬送のモード（--work-mode）。空なら、今までどおり、インテグレーテッドで構成を比べる。
    /// スタンダードとコネクテッドの両方（compare）なら、続けて流して、比べる表を出す。
    /// </summary>
    public IReadOnlyList<HostLinkMode> WorkModes { get; init; } = [];

    /// <summary>上位の役の、反応の遅れ（秒。--host-delay）。書いたものを、すべて流す。</summary>
    public IReadOnlyList<double> HostDelaySeconds { get; init; } = [0, 5, 30];

    /// <summary>上位の役が、運ぶ先の装置が空いているかを見てから頼むか（--host。素朴な上位 ＝ false、賢い上位 ＝ true）。書いたものを、すべて流す。</summary>
    public IReadOnlyList<bool> HostChecksVacancy { get; init; } = [false, true];

    /// <summary>乱数の種（--seed）。書けば、シナリオの種の代わりに使う。</summary>
    public int? Seed { get; init; }

    /// <summary>ならしの時間（分。--warm-up）。書けば、シナリオのものの代わりに使う。</summary>
    public double? WarmUpMinutes { get; init; }

    /// <summary>数える時間（分。--measure）。書けば、シナリオのものの代わりに使う。</summary>
    public double? MeasureMinutes { get; init; }

    /// <summary>メモリーと DB の行の数を測る間隔（分。仮の時刻で。--growth）。長時間の負荷試験（--load）で使う。</summary>
    public double GrowthMinutes { get; init; } = 60;

    /// <summary>長時間の負荷試験（--load）で流す、大きな現場の AGV・装置・ステーションの台数。書かなければ、シナリオのファイルを流す。</summary>
    public int? LoadSize { get; init; }

    /// <summary>引数で書いた種・ならしの時間・数える時間を、シナリオに当てる。</summary>
    public Scenario Apply(Scenario scenario)
    {
        ArgumentNullException.ThrowIfNull(scenario);
        return scenario with
        {
            Seed = Seed ?? scenario.Seed,
            WarmUpMinutes = WarmUpMinutes ?? scenario.WarmUpMinutes,
            MeasureMinutes = MeasureMinutes ?? scenario.MeasureMinutes,
        };
    }

    /// <summary>
    /// 引数を読む。シナリオのファイルがない（負荷試験では、ある）、値のいる引数に値がない・読めない、知らない -- の引数があるときは、読めない。
    /// </summary>
    public static bool TryParse(IReadOnlyList<string> args, [NotNullWhen(true)] out Arguments? arguments)
    {
        ArgumentNullException.ThrowIfNull(args);
        arguments = null;
        var parsed = new Arguments(false, ".", []);
        var paths = new List<string>();
        for (var index = 0; index < args.Count; index++)
        {
            var value = index + 1 < args.Count ? args[index + 1] : null;
            switch (args[index])
            {
                case "--verbose":
                    parsed = parsed with { Verbose = true };
                    continue;
                case "--out" when value is not null:
                    parsed = parsed with { OutputDirectory = value };
                    break;
                case "--work-mode" when WorkModesOf(value) is { } modes:
                    parsed = parsed with { WorkModes = modes };
                    break;
                case "--host-delay" when Each(value, text => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) && seconds >= 0 ? seconds : (double?)null) is { } delays:
                    parsed = parsed with { HostDelaySeconds = delays };
                    break;
                case "--host" when HostKindsOf(value) is { } kinds:
                    parsed = parsed with { HostChecksVacancy = kinds };
                    break;
                case "--seed" when int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var seed):
                    parsed = parsed with { Seed = seed };
                    break;
                case "--warm-up" when double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var warmUp) && warmUp >= 0:
                    parsed = parsed with { WarmUpMinutes = warmUp };
                    break;
                case "--measure" when double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var measure) && measure > 0:
                    parsed = parsed with { MeasureMinutes = measure };
                    break;
                case "--growth" when double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var growth) && growth > 0:
                    parsed = parsed with { GrowthMinutes = growth };
                    break;
                case "--load" when int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var load) && load > 0:
                    parsed = parsed with { LoadSize = load };
                    break;
                case var unknown when unknown.StartsWith("--", StringComparison.Ordinal):
                    return false;
                default:
                    paths.Add(args[index]);
                    continue;
            }

            index++; // 値のぶん
        }

        // 負荷試験は、この道具が作る現場を流すので、シナリオのファイルとは一緒に書けない。モードの比べもしない
        if (parsed.LoadSize is null ? paths.Count == 0 : paths.Count > 0 || parsed.WorkModes.Count > 0)
        {
            return false;
        }

        arguments = parsed with { Paths = paths };
        return true;
    }

    /// <summary>--work-mode の値（integrated ＝ 今までどおり、standard、connected、compare ＝ スタンダードとコネクテッドを続けて流す）。読めなければ null。</summary>
    private static HostLinkMode[]? WorkModesOf(string? value) => value switch
    {
        "integrated" => [],
        "standard" => [HostLinkMode.Standard],
        "connected" => [HostLinkMode.Connected],
        "compare" => [HostLinkMode.Standard, HostLinkMode.Connected],
        _ => null,
    };

    /// <summary>--host の値（naive ＝ 素朴な上位、smart ＝ 賢い上位、both ＝ 両方。コンマで並べてもよい）。読めなければ null。</summary>
    private static bool[]? HostKindsOf(string? value) => value == "both"
        ? [false, true]
        : Each(value, text => text switch
        {
            "naive" => false,
            "smart" => true,
            _ => (bool?)null,
        });

    /// <summary>コンマで並べた値を、1つずつ読む。1つもないか、読めないものがあれば null。</summary>
    private static T[]? Each<T>(string? value, Func<string, T?> read)
        where T : struct
    {
        var items = (value ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(read).ToArray();
        return items.Length > 0 && items.All(item => item is not null) ? [.. items.Select(item => item!.Value).Distinct()] : null;
    }
}
