using System.Reflection;
using FlowHub.Api.Database;
using FlowHub.Api.Redundancy;

namespace FlowHub.Api.Tests;

/// <summary>DB の作り替え（マイグレーション）を当てたかの判断（製品化の P5）のテスト。DB にはつながない（つなぐ確かめは統合テスト）。</summary>
public sealed class DatabaseMigrationsTests
{
    [Fact]
    public void プログラムと同じところまで当ててあれば使える()
    {
        var state = SchemaState.Of("map", known: ["1_A", "2_B"], applied: ["1_A", "2_B"]);

        Assert.Empty(state.Pending);
        Assert.Empty(state.Unknown);
        Assert.Null(SchemaState.Problem([state]));
    }

    [Fact]
    public void 当てていないものがあれば当て方を添えて断る()
    {
        var problem = SchemaState.Problem([SchemaState.Of("map", ["1_A", "2_B"], ["1_A"]), SchemaState.Of("works", ["1_C"], ["1_C"])]);

        Assert.NotNull(problem);
        Assert.Contains("map（2_B）", problem, StringComparison.Ordinal);
        Assert.DoesNotContain("works", problem, StringComparison.Ordinal);
        Assert.Contains("--migrate", problem, StringComparison.Ordinal);
    }

    [Fact]
    public void DBのほうが新しければ当て方ではなく版が古いことを知らせて断る()
    {
        // 当てていないものと、知らないものの両方があるときも、当ててはいけないほうを知らせる
        var problem = SchemaState.Problem([SchemaState.Of("map", ["1_A", "2_B"], ["1_A", "3_X"])]);

        Assert.NotNull(problem);
        Assert.Contains("map（3_X）", problem, StringComparison.Ordinal);
        Assert.DoesNotContain("--migrate", problem, StringComparison.Ordinal);
    }

    [Fact]
    public void DBを持つすべてのコンテキストを確かめる()
    {
        var schemas = typeof(Databases).Assembly.GetReferencedAssemblies()
            .Where(name => name.Name!.StartsWith("FlowHub.", StringComparison.Ordinal))
            .SelectMany(name => Assembly.Load(name).GetExportedTypes())
            .Where(type => type.Name.EndsWith("Database", StringComparison.Ordinal))
            .Select(type => type.GetField("Schema")?.GetRawConstantValue())
            .OfType<string>()
            .Append(PrimaryServerDbContext.Schema) // どのサーバーが主か（組み立てが持つ）
            .Order(StringComparer.Ordinal);

        Assert.Equal(schemas, DatabaseMigrations.Schemas.Order(StringComparer.Ordinal));
    }
}
