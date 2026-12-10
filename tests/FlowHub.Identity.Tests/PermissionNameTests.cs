using System.Reflection;
using FlowHub.Identity.Contracts;
using FlowHub.Identity.Domain;

namespace FlowHub.Identity.Tests;

/// <summary>公開しているパーミッションの名前の定数（<see cref="PermissionName"/>）が、パーミッションの一覧と合っていることのテスト。</summary>
public class PermissionNameTests
{
    private static Dictionary<string, string> Constants() =>
        typeof(PermissionName).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .ToDictionary(f => f.Name, f => (string)f.GetRawConstantValue()!);

    [Fact]
    public void 定数はパーミッションの一覧と過不足なく合う()
    {
        var expected = Enum.GetValues<Permission>().ToDictionary(p => p.ToString(), PermissionNames.Name);

        Assert.Equal(expected.OrderBy(p => p.Key, StringComparer.Ordinal), Constants().OrderBy(p => p.Key, StringComparer.Ordinal));
    }

    [Fact]
    public void すべての名前の一覧も同じものを返す()
    {
        Assert.Equal(Constants().Values.Order(StringComparer.Ordinal), PermissionName.All.Order(StringComparer.Ordinal));
    }
}