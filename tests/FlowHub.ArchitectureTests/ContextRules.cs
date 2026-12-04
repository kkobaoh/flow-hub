using System.Reflection;

namespace FlowHub.ArchitectureTests;

/// <summary>プロジェクトの役割。</summary>
internal enum ProjectRole
{
    /// <summary>コンテキスト（AGENTS.md の「コンテキスト」）。</summary>
    Context,

    /// <summary>コンテキストの間のやり取りの部品（BuildingBlocks）。</summary>
    Shared,

    /// <summary>外の相手とのつなぎ（シミュレーター、外部との窓口）。組み立てだけが参照する。</summary>
    Adapter,

    /// <summary>組み立てとエントリーポイント（FlowHub.Api）。どれを参照してもよい。</summary>
    Host,
}

/// <summary>プロジェクトの決まり：役割と、参照してよい相手（名前は FlowHub. を付けたもの）。</summary>
internal sealed record ProjectRule(string Name, ProjectRole Role, IReadOnlyList<string> MayReference);

/// <summary>
/// プロジェクトの間の依存の決まり。**依存の向きの決まりのもとは、ここだけ**（AGENTS.md は、ここを指す）。
/// 決まりを変えるときは、構成の決めごとなので、ユーザーに確認してからここを直す。
/// </summary>
internal static class ContextRules
{
    private const string BuildingBlocks = "BuildingBlocks";

    /// <summary><c>src/</c> のすべてのプロジェクトと、その決まり。</summary>
    public static readonly IReadOnlyList<ProjectRule> Projects =
    [
        // コンテキストの間のやり取りの部品。どのコンテキストも参照しない
        Rule(BuildingBlocks, ProjectRole.Shared),

        // コンテキスト
        Rule("Map", ProjectRole.Context, BuildingBlocks),
        Rule("Routing", ProjectRole.Context), // 取り外せるように、どこにも依存しない（BuildingBlocks にも）
        Rule("PathPlanning", ProjectRole.Context), // 同上
        Rule("Notifications", ProjectRole.Context), // 組み立てだけが参照する
        Rule("Identity", ProjectRole.Context), // 組み立てだけが参照する
        Rule("Traffic", ProjectRole.Context, BuildingBlocks, "Routing", "PathPlanning", "Map"),
        Rule("Dispatching", ProjectRole.Context, BuildingBlocks, "Traffic", "Routing", "Map"),
        Rule("Consumables", ProjectRole.Context, BuildingBlocks, "Dispatching", "Map"),
        Rule("ToolPlanning", ProjectRole.Context, BuildingBlocks, "Consumables", "Dispatching", "Map"),

        // 外の相手とのつなぎ。組み立てだけが参照する
        // シミュレーター：装置・ステーション・上位システムのポートを仮に実装する（ポートを持つ消耗品の管理と、その公開インターフェースが使う配車）
        Rule("Simulator", ProjectRole.Adapter, "Consumables", "Dispatching"),

        // 外部との窓口：AGV（交通整理）、装置・ステーション（消耗品の管理）、受け渡しの可否（配車）との通信。通信の形は clients/ の FlowHub.Client の DTO
        Rule("Gateway", ProjectRole.Adapter, "Traffic", "Map", "Consumables", "Dispatching", "Client"),

        // 組み立てとエントリーポイント
        Rule("Api", ProjectRole.Host),
    ];

    /// <summary>コンテキストごとに、参照してよい相手（イベントの購読の決まりにも使う）。</summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<string>> AllowedReferences { get; } =
        Projects.Where(p => p.Role == ProjectRole.Context).ToDictionary(p => p.Name, p => p.MayReference);

    /// <summary>コンテキストのアセンブリ。</summary>
    public static IReadOnlyList<Assembly> ContextAssemblies { get; } =
        [.. AllowedReferences.Keys.Select(Assembly.Load)];

    private static ProjectRule Rule(string name, ProjectRole role, params string[] mayReference) =>
        new($"FlowHub.{name}", role, [.. mayReference.Select(r => $"FlowHub.{r}")]);
}
