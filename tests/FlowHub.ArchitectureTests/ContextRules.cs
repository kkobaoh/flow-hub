using System.Reflection;

namespace FlowHub.ArchitectureTests;

/// <summary>プロジェクトの役割。</summary>
internal enum ProjectRole
{
    /// <summary>コンテキスト（docs/architecture.md の「コンテキスト」）。</summary>
    Context,

    /// <summary>コンテキストの間のやり取りの部品（BuildingBlocks）。</summary>
    Shared,

    /// <summary>外の相手とのつなぎ（シミュレーター、外部との窓口）。組み立てだけが参照する。</summary>
    Adapter,

    /// <summary>組み立てとエントリーポイント（FlowHub.Api）。どれを参照してもよい。</summary>
    Host,
}

/// <summary>
/// プロジェクトの決まり：役割と、参照してよい相手（名前は FlowHub. を付けたもの）。
/// コンテキストは、<c>src/FlowHub.X/</c> の下に、本体（<c>FlowHub.X</c>）と Contracts（<c>FlowHub.X.Contracts</c>）の2つのプロジェクトを持つ。
/// 相手がコンテキストのとき、参照してよいのは、その Contracts だけ。
/// </summary>
internal sealed record ProjectRule(string Name, ProjectRole Role, IReadOnlyList<string> MayReference)
{
    /// <summary>
    /// 本体まで参照してよい相手（例外）。今はない。相手の入り口や窓口は、Contracts のインターフェースで受け取り、組み立てが本物を渡す。
    /// 増やすときは、構成の決めごとなので、ユーザーに確認する。
    /// </summary>
    public IReadOnlyList<string> MayReferenceImplementation { get; init; } = [];
}

/// <summary>アセンブリと、そのアセンブリが参照してよい相手のアセンブリ。</summary>
internal sealed record AssemblyRule(string Assembly, IReadOnlyList<string> MayReference);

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
        // ルーティングの型（速さ、姿勢）は、交通整理の公開の形とマップの型で受け取る（2026-12-17 に決定。backlog #14）
        Rule("Dispatching", ProjectRole.Context, BuildingBlocks, "Traffic", "Map"),
        // 受け渡す相手（装置、ステーション、ローダー）の登録と、受け渡しのやり取り。消耗品の管理とワークの管理が参照する（2026-12-07）
        Rule("Equipment", ProjectRole.Context, BuildingBlocks, "Dispatching", "Map"),
        Rule("Consumables", ProjectRole.Context, BuildingBlocks, "Equipment", "Dispatching", "Map"),
        // ワークの管理（ワーク、レシピ、装置とローダーのワークの設定）。消耗品の管理と同じ向き（2026-12-07 に置き場所を決定）
        Rule("Works", ProjectRole.Context, BuildingBlocks, "Equipment", "Dispatching", "Map"),
        Rule("ToolPlanning", ProjectRole.Context, BuildingBlocks, "Consumables", "Equipment", "Dispatching", "Map"),
        // ワークの搬送計画（運ぶ先と運ぶワークを選び、配車に頼む）。消耗品の搬送計画と同じ向き（2026-12-09）
        Rule("WorkPlanning", ProjectRole.Context, BuildingBlocks, "Works", "Equipment", "Dispatching", "Map"),
        // 上位との連携（上位からの搬送の頼みの受け付けと、上位への報告）。搬送計画と同じ「頼み手」の層（2026-12-14 に決定）
        // 交通整理は、AGV の警報（異常、緊急停止、通信が切れているおそれ）と、AGV の一覧の問い合わせのために参照する（2026-12-14 に決定）
        Rule("HostLink", ProjectRole.Context, BuildingBlocks, "Works", "Consumables", "Equipment", "Dispatching", "Traffic", "Map"),

        // 外の相手とのつなぎ。組み立てだけが参照する
        // シミュレーター：装置・ステーション・上位システムのポートを仮に実装する（ポートを持つ消耗品の管理と、その公開インターフェースが使う配車）
        // 仮の上位（上位へ報告を送るポートの仮の実装と、頼みを出す入り口）のために、上位との連携と、頼みの中の値の型を持つワークの管理も参照する（2026-12-14。M2b）
        Rule("Simulator", ProjectRole.Adapter, "Consumables", "Equipment", "Dispatching", "HostLink", "Works"),

        // 外部との窓口：AGV（交通整理）、装置・ステーション（消耗品の管理）、受け渡しの可否（配車）との通信。通信の形は clients/ の FlowHub.Client の DTO
        // 上位システムとの通信（搬送の頼みと報告。docs/host-protocol.md）は、上位との連携の公開の形に写す（2026-12-14 に決定。M0-5「通信の形は Gateway に足す」）。
        // 頼みと報告の中の値の型（ワークの ID、装置とローダーのシリアルナンバー）のために、ワークの管理と受け渡す相手も参照する
        Rule("Gateway", ProjectRole.Adapter, "Traffic", "Map", "Consumables", "Dispatching", "HostLink", "Works", "Equipment", "Client"),

        // 組み立てとエントリーポイント
        Rule("Api", ProjectRole.Host),
    ];

    /// <summary>
    /// <c>tools/</c> の開発の道具と、参照してよいプロジェクト（csproj のファイル名）。<c>src/</c> のプロジェクトは、どこからも参照されない。
    /// </summary>
    public static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> Tools = new Dictionary<string, IReadOnlyList<string>>
    {
        // AGV のシミュレーター：本物の AGV と同じく、HTTP でシステムにつなぐ。通信の仕様だけを知り、src/ を参照しない
        [Name("AgvSimulator")] = [],

        // 構成を比べるシミュレーション：本物と同じシステムを早送りで動かすので、組み立てを参照する。AGV の動きは、AGV のシミュレーターのものを使う
        [Name("LayoutSimulator")] = [Name("Api"), Name("AgvSimulator")],
    };

    /// <summary>コンテキストごとに、参照してよい相手（イベントの購読の決まりにも使う）。</summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<string>> AllowedReferences { get; } =
        Projects.Where(p => p.Role == ProjectRole.Context).ToDictionary(p => p.Name, p => p.MayReference);

    /// <summary>Contracts のプロジェクトの名前の終わり。</summary>
    public const string ContractsSuffix = ".Contracts";

    /// <summary>コンテキストのアセンブリ（本体と Contracts）。</summary>
    public static IReadOnlyList<Assembly> AssembliesOf(string context) =>
        [Assembly.Load(context), Assembly.Load(context + ContractsSuffix)];

    /// <summary>すべてのコンテキストのアセンブリ（本体と Contracts）。</summary>
    public static IReadOnlyList<Assembly> ContextAssemblies { get; } =
        [.. AllowedReferences.Keys.SelectMany(AssembliesOf)];

    /// <summary>アセンブリが属するコンテキスト（Contracts なら、その本体の名前）。</summary>
    public static string ContextOf(Assembly assembly)
    {
        var name = assembly.GetName().Name!;
        return name.EndsWith(ContractsSuffix, StringComparison.Ordinal) && AllowedReferences.ContainsKey(name[..^ContractsSuffix.Length])
            ? name[..^ContractsSuffix.Length]
            : name;
    }

    /// <summary>
    /// 決まりを確かめるアセンブリと、参照してよい相手のアセンブリ（組み立ては、どれを参照してもよいので除く）。
    /// コンテキストの Contracts は、本体を参照しない。
    /// </summary>
    public static IReadOnlyList<AssemblyRule> AssemblyRules { get; } =
    [
        .. Projects.Where(p => p.Role != ProjectRole.Host).SelectMany(p =>
        {
            string[] contracts = [.. p.MayReference.Select(r => AllowedReferences.ContainsKey(r) ? r + ContractsSuffix : r)];
            string[] body = [.. contracts, .. p.MayReferenceImplementation];
            return p.Role == ProjectRole.Context
                ? new AssemblyRule[] { new(p.Name, [p.Name + ContractsSuffix, .. body]), new(p.Name + ContractsSuffix, contracts) }
                : [new AssemblyRule(p.Name, body)];
        }),
    ];

    private static string Name(string name) => $"FlowHub.{name}";

    private static ProjectRule Rule(string name, ProjectRole role, params string[] mayReference) =>
        new(Name(name), role, [.. mayReference.Select(Name)]);
}
