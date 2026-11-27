using System.Reflection;
using System.Xml.Linq;

namespace FlowHub.ArchitectureTests;

/// <summary>
/// コンテキストの間の依存の向き（CLAUDE.md「依存の向き」の表）を守らせるテスト。
/// </summary>
public class ContextDependencyTests
{
    private static Dictionary<string, string[]> AllowedReferences => ContextRules.AllowedReferences;

    /// <summary>
    /// コンテキストではなく、組み立てを担当するプロジェクト。どのコンテキストも参照してよい。
    /// </summary>
    private const string HostProject = "FlowHub.Api";

    /// <summary>
    /// コンテキストではなく、外の相手とのつなぎを受け持つプロジェクトと、それが参照してよい相手。組み立てだけが参照する。
    /// <list type="bullet">
    /// <item>シミュレーター：装置・ステーション・上位システムのポートを仮に実装する（ポートを持つ消耗品の管理と、その公開インターフェースが使う配車）。</item>
    /// <item>外部との窓口：AGV（交通整理）、装置・ステーション（消耗品の管理）、受け渡しの可否（配車）との通信を受け持つ。通信の形は clients/ の FlowHub.Client の DTO。</item>
    /// </list>
    /// </summary>
    private static readonly Dictionary<string, string[]> AdapterAllowedReferences = new()
    {
        ["FlowHub.Simulator"] = ["FlowHub.Consumables", "FlowHub.Dispatching"],
        ["FlowHub.Gateway"] = ["FlowHub.Traffic", "FlowHub.Map", "FlowHub.Consumables", "FlowHub.Dispatching", "FlowHub.Client"],
    };

    public static TheoryData<string> Contexts => new(AllowedReferences.Keys);

    public static TheoryData<string> Adapters => new(AdapterAllowedReferences.Keys);

    [Fact]
    public void すべてのコンテキストが依存のルールの表に載っている()
    {
        var projects = Directory.GetDirectories(Path.Combine(RepositoryRoot, "src"))
            .Select(Path.GetFileName)
            .Where(name => name != HostProject && !AdapterAllowedReferences.ContainsKey(name!))
            .Order()
            .ToArray();

        Assert.Equal(AllowedReferences.Keys.Order().ToArray(), projects);
    }

    [Theory]
    [MemberData(nameof(Contexts))]
    public void プロジェクト参照は参照してよい相手だけ(string context)
    {
        var csproj = Path.Combine(RepositoryRoot, "src", context, $"{context}.csproj");
        var referenced = XDocument.Load(csproj)
            .Descendants("ProjectReference")
            .Select(e => Path.GetFileNameWithoutExtension(e.Attribute("Include")!.Value));

        Assert.Empty(referenced.Except(AllowedReferences[context]));
    }

    [Theory]
    [MemberData(nameof(Contexts))]
    public void アセンブリが使っているのは参照してよい相手だけ(string context)
    {
        var used = Assembly.Load(context)
            .GetReferencedAssemblies()
            .Select(a => a.Name!)
            .Where(name => name.StartsWith("FlowHub.", StringComparison.Ordinal));

        Assert.Empty(used.Except(AllowedReferences[context]));
    }

    [Theory]
    [MemberData(nameof(Adapters))]
    public void つなぎのプロジェクトの参照は参照してよい相手だけ(string adapter)
    {
        var csproj = Path.Combine(RepositoryRoot, "src", adapter, $"{adapter}.csproj");
        var referenced = XDocument.Load(csproj)
            .Descendants("ProjectReference")
            .Select(e => Path.GetFileNameWithoutExtension(e.Attribute("Include")!.Value));

        Assert.Empty(referenced.Except(AdapterAllowedReferences[adapter]));
    }

    [Theory]
    [MemberData(nameof(Adapters))]
    public void つなぎのアセンブリが使っているのは参照してよい相手だけ(string adapter)
    {
        var used = Assembly.Load(adapter)
            .GetReferencedAssemblies()
            .Select(a => a.Name!)
            .Where(name => name.StartsWith("FlowHub.", StringComparison.Ordinal));

        Assert.Empty(used.Except(AdapterAllowedReferences[adapter]));
    }

    [Fact]
    public void 配るクライアントはサーバーのプロジェクトを参照しない()
    {
        var clients = Path.Combine(RepositoryRoot, "clients");
        var csprojs = Directory.Exists(clients) ? Directory.GetFiles(clients, "*.csproj", SearchOption.AllDirectories) : [];
        var references = csprojs.SelectMany(csproj => XDocument.Load(csproj)
            .Descendants("ProjectReference")
            .Select(e => (Project: Path.GetFileName(csproj), Reference: e.Attribute("Include")!.Value)));

        Assert.DoesNotContain(references, r => r.Reference.Replace('\\', '/').Contains("/src/", StringComparison.Ordinal));
    }

    private static string RepositoryRoot
    {
        get
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "FlowHub.slnx")))
            {
                directory = directory.Parent;
            }

            return directory?.FullName
                ?? throw new InvalidOperationException("FlowHub.slnx が見つかりません。");
        }
    }
}
