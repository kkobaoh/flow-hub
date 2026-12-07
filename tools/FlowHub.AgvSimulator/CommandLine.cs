using System.Text.Json;

namespace FlowHub.AgvSimulator;

/// <summary>
/// 起動の引数を読む。<c>--config</c> の設定ファイル（JSON。項目は <see cref="AgvSimulatorOptions"/> の camelCase）を読んでから、ほかの引数で上書きする。
/// </summary>
internal static class CommandLine
{
    public const string Usage = """
        使い方：dotnet run --project tools/FlowHub.AgvSimulator -- [引数]
          --server <URL>                つなぐシステム（既定 http://localhost:5020）
          --agvs <ID,ID,...>            動かす AGV の ID（既定 AG0001）
          --charge-panels <ID,ID,...>   充電ピンのあるパネルの ID
          --config <ファイル>            設定ファイル（JSON。走る速さ、回転・キャリアの時間、充電残量など）
        """;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <exception cref="ArgumentException">知らない引数、値のない引数、範囲の外の設定のとき。</exception>
    public static AgvSimulatorOptions Parse(IReadOnlyList<string> args, Func<string, string> readFile)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(readFile);

        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < args.Count; i++)
        {
            var name = args[i];
            if (name is not ("--server" or "--agvs" or "--charge-panels" or "--config"))
            {
                throw new ArgumentException($"知らない引数です（{name}）。");
            }

            if (i + 1 >= args.Count)
            {
                throw new ArgumentException($"{name} の値がありません。");
            }

            values[name] = args[++i];
        }

        var options = values.TryGetValue("--config", out var path)
            ? JsonSerializer.Deserialize<AgvSimulatorOptions>(readFile(path), Json) ?? throw new ArgumentException($"設定ファイル {path} が空です。")
            : new AgvSimulatorOptions();
        if (values.TryGetValue("--server", out var server))
        {
            options = options with { Server = new Uri(server, UriKind.Absolute) };
        }

        if (values.TryGetValue("--agvs", out var agvs))
        {
            options = options with { Agvs = List(agvs) };
        }

        if (values.TryGetValue("--charge-panels", out var panels))
        {
            options = options with { ChargePanels = List(panels) };
        }

        options.Validate();
        return options;
    }

    private static string[] List(string value) => value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}
