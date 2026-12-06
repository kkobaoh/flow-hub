using System.Diagnostics.CodeAnalysis;

namespace FlowHub.LayoutSimulator;

/// <summary>起動の引数。</summary>
/// <param name="Verbose">システムのログをコンソールに出すか。</param>
/// <param name="OutputDirectory">報告を書くフォルダ。</param>
/// <param name="Paths">シナリオのファイル（1つ以上）。</param>
internal sealed record Arguments(bool Verbose, string OutputDirectory, IReadOnlyList<string> Paths)
{
    /// <summary>引数を読む。シナリオのファイルがない、--out にフォルダがない、知らない -- の引数があるときは、読めない。</summary>
    public static bool TryParse(IReadOnlyList<string> args, [NotNullWhen(true)] out Arguments? arguments)
    {
        ArgumentNullException.ThrowIfNull(args);
        arguments = null;
        var verbose = false;
        var output = ".";
        var paths = new List<string>();
        for (var index = 0; index < args.Count; index++)
        {
            switch (args[index])
            {
                case "--verbose":
                    verbose = true;
                    break;
                case "--out" when index + 1 < args.Count:
                    output = args[++index];
                    break;
                case var unknown when unknown.StartsWith("--", StringComparison.Ordinal):
                    return false;
                default:
                    paths.Add(args[index]);
                    break;
            }
        }

        if (paths.Count == 0)
        {
            return false;
        }

        arguments = new Arguments(verbose, output, paths);
        return true;
    }
}
