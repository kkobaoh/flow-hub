using System.Reflection;
using System.Xml.Linq;

namespace FlowHub.ArchitectureTests;

/// <summary>
/// プロジェクトの間の依存の向き（<see cref="ContextRules"/> の決まり）を守らせるテスト。
/// </summary>
public class ContextDependencyTests
{
    /// <summary>決まりを確かめるアセンブリ（組み立ては、どれを参照してもよいので除く）。</summary>
    public static TheoryData<string> CheckedAssemblies => new(ContextRules.AssemblyRules.Select(r => r.Assembly));

    public static TheoryData<string> Contexts => new(ContextRules.AllowedReferences.Keys);

    [Fact]
    public void srcのすべてのプロジェクトが決まりに載っている()
    {
        var projects = Directory.GetDirectories(Path.Combine(RepositoryRoot, "src")).Select(Path.GetFileName).Order().ToArray();

        Assert.Equal(ContextRules.Projects.Select(p => p.Name).Order().ToArray(), projects);
    }

    /// <summary>コンテキストのディレクトリには、本体と Contracts の2つのプロジェクトだけを置く。</summary>
    [Theory]
    [MemberData(nameof(Contexts))]
    public void コンテキストは本体とContractsの2つのプロジェクトを持つ(string context)
    {
        var directory = Path.Combine(RepositoryRoot, "src", context);
        var projects = Directory.GetFiles(directory, "*.csproj", SearchOption.AllDirectories)
            .Select(csproj => Path.GetRelativePath(directory, csproj).Replace('\\', '/'))
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Equal([$"{context}.Contracts/{context}.Contracts.csproj", $"{context}/{context}.csproj"], projects);
    }

    [Fact]
    public void 相手がコンテキストなら参照してよいのはContractsだけ()
    {
        // 本体まで参照してよい例外は、今はない
        Assert.All(ContextRules.Projects, p => Assert.Empty(p.MayReferenceImplementation));
        var dispatching = ContextRules.AssemblyRules.Single(r => r.Assembly == "FlowHub.Dispatching").MayReference;
        Assert.Contains("FlowHub.Dispatching.Contracts", dispatching);
        Assert.Contains("FlowHub.Traffic.Contracts", dispatching);
        Assert.DoesNotContain("FlowHub.Traffic", dispatching);

        var contracts = ContextRules.AssemblyRules.Single(r => r.Assembly == "FlowHub.Dispatching.Contracts").MayReference;
        Assert.DoesNotContain("FlowHub.Dispatching", contracts);
    }

    /// <summary>
    /// アセンブリが実際に使っている相手で確かめる（csproj に書かずに、ほかのプロジェクトを通して使ってしまったものも見つかる）。
    /// </summary>
    [Theory]
    [MemberData(nameof(CheckedAssemblies))]
    public void 使っているのは参照してよい相手だけ(string assembly)
    {
        var rule = ContextRules.AssemblyRules.Single(r => r.Assembly == assembly);
        var used = Assembly.Load(assembly)
            .GetReferencedAssemblies()
            .Select(a => a.Name!)
            .Where(name => name.StartsWith("FlowHub.", StringComparison.Ordinal));

        Assert.Empty(used.Except(rule.MayReference));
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

    [Fact]
    public void 開発の道具はすべて決まりに載っていて決めた相手だけを参照する()
    {
        var tools = Path.Combine(RepositoryRoot, "tools");
        var csprojs = Directory.Exists(tools) ? Directory.GetFiles(tools, "*.csproj", SearchOption.AllDirectories) : [];

        Assert.Equal(ContextRules.Tools.Keys.Order(StringComparer.Ordinal), csprojs.Select(Path.GetFileNameWithoutExtension).Order(StringComparer.Ordinal));
        foreach (var csproj in csprojs)
        {
            var references = XDocument.Load(csproj)
                .Descendants("ProjectReference")
                .Select(e => Path.GetFileNameWithoutExtension(e.Attribute("Include")!.Value.Replace('\\', '/')));
            Assert.Empty(references.Except(ContextRules.Tools[Path.GetFileNameWithoutExtension(csproj)!]));
        }
    }

    [Fact]
    public void サーバーのプロジェクトは開発の道具を参照しない()
    {
        var csprojs = Directory.GetFiles(Path.Combine(RepositoryRoot, "src"), "*.csproj", SearchOption.AllDirectories);
        var references = csprojs.SelectMany(csproj => XDocument.Load(csproj)
            .Descendants("ProjectReference")
            .Select(e => e.Attribute("Include")!.Value.Replace('\\', '/')));

        Assert.DoesNotContain(references, r => r.Contains("/tools/", StringComparison.Ordinal));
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
