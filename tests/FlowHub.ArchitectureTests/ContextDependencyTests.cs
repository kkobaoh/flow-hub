using System.Reflection;
using System.Xml.Linq;

namespace FlowHub.ArchitectureTests;

/// <summary>
/// プロジェクトの間の依存の向き（<see cref="ContextRules"/> の決まり）を守らせるテスト。
/// </summary>
public class ContextDependencyTests
{
    /// <summary>決まりを確かめるプロジェクト（組み立ては、どれを参照してもよいので除く）。</summary>
    public static TheoryData<string> CheckedProjects =>
        new(ContextRules.Projects.Where(p => p.Role != ProjectRole.Host).Select(p => p.Name));

    [Fact]
    public void srcのすべてのプロジェクトが決まりに載っている()
    {
        var projects = Directory.GetDirectories(Path.Combine(RepositoryRoot, "src")).Select(Path.GetFileName).Order().ToArray();

        Assert.Equal(ContextRules.Projects.Select(p => p.Name).Order().ToArray(), projects);
    }

    /// <summary>
    /// アセンブリが実際に使っている相手で確かめる（csproj に書かずに、ほかのプロジェクトを通して使ってしまったものも見つかる）。
    /// </summary>
    [Theory]
    [MemberData(nameof(CheckedProjects))]
    public void 使っているのは参照してよい相手だけ(string project)
    {
        var rule = ContextRules.Projects.Single(p => p.Name == project);
        var used = Assembly.Load(project)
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
