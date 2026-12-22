using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;

namespace FlowHub.ArchitectureTests;

/// <summary>
/// 本番に入れたマイグレーションを、あとから直したり消したりしていないかを確かめる（足すだけにする。製品化の P5。docs/update.md）。
/// 入れたものの一覧は released-migrations.txt（scripts/freeze-migrations.ps1 が書く）。本番に入れるまでは空。
/// </summary>
public class ReleasedMigrationsTests
{
    private static string Here([CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;

    /// <summary>一覧と合わないファイルを返す（1行は「ハッシュ　リポジトリのルートからの場所」。# と空の行は読まない）。</summary>
    private static IReadOnlyList<string> Changed(string root, IEnumerable<string> released) =>
    [
        .. released
            .Where(line => line.Length > 0 && !line.StartsWith('#'))
            .Select(line => line.Split(' ', 2))
            .Where(entry => HashOf(Path.Combine(root, entry[1])) != entry[0])
            .Select(entry => entry[1]),
    ];

    /// <summary>改行の違い（git の設定）で変わらないように、LF にそろえた中身のハッシュ。なければ空。</summary>
    private static string HashOf(string path) =>
        File.Exists(path)
            ? Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(File.ReadAllText(path).ReplaceLineEndings("\n"))))
            : string.Empty;

    [Fact]
    public void 本番に入れたマイグレーションを変えていない()
    {
        var changed = Changed(Path.Combine(Here(), "..", ".."), File.ReadAllLines(Path.Combine(Here(), "released-migrations.txt")));

        Assert.True(
            changed.Count == 0,
            $"本番に入れたマイグレーションが、変わったか、なくなっています。元に戻し、新しいマイグレーションを足してください（docs/update.md）：{string.Join("、", changed)}");
    }

    [Fact]
    public void 変えたものと消したものを見つけ改行の違いは見逃す()
    {
        var root = Directory.CreateTempSubdirectory("flowhub-released-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(root, "same.cs"), "a\r\nb\r\n");
            File.WriteAllText(Path.Combine(root, "changed.cs"), "変えた\n");
            var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("a\nb\n")));

            var changed = Changed(root, ["# 説明", "", $"{hash} same.cs", $"{hash} changed.cs", $"{hash} removed.cs"]);

            Assert.Equal(["changed.cs", "removed.cs"], changed);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
