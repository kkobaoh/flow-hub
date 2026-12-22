using System.Reflection;
using System.Text.Json;
using FlowHub.Identity.Contracts;

namespace FlowHub.Identity.Tests;

/// <summary>公開しているパーミッションの名前の定数（<see cref="PermissionName"/>）が、パーミッションの一覧と合っていることのテスト。</summary>
public class PermissionNameTests
{
    private static Dictionary<string, string> Constants() =>
        typeof(PermissionName).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .ToDictionary(f => f.Name, f => (string)f.GetRawConstantValue()!);

    [Fact]
    public void 値は定数の名前の先頭を小文字にしたもの()
    {
        Assert.All(Constants(), c => Assert.Equal(JsonNamingPolicy.CamelCase.ConvertName(c.Key), c.Value));
    }

    [Fact]
    public void すべての名前の一覧も同じものを返す()
    {
        Assert.Equal(Constants().Values.Order(StringComparer.Ordinal), PermissionName.All.Order(StringComparer.Ordinal));
    }
}