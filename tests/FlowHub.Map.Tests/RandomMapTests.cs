namespace FlowHub.Map.Tests;

/// <summary>テストで使うランダムなマップ（<see cref="RandomMap"/>）が、本物の検証に通る、偏りのないマップになっていることのテスト。</summary>
public class RandomMapTests
{
    public static TheoryData<int> Seeds() => [.. RandomMap.Seeds()];

    [Theory]
    [MemberData(nameof(Seeds))]
    public void どの種のマップも本物の検証に通り離れ島もない(int seed)
    {
        var map = RandomMap.Create(seed);

        var errors = map.ToSnapshot().Errors;

        Assert.True(errors.Count == 0, $"{string.Join(Environment.NewLine, errors.Select(e => e.Message))}{Environment.NewLine}{map}");
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(1, 2)]
    [InlineData(1, 10)]
    [InlineData(15, 15)]
    public void 大きさを決めて作れる(int rows, int columns)
    {
        var map = RandomMap.Create(seed: 1, rows, columns);

        Assert.Equal(rows * columns, map.Panels.Count);
        Assert.Empty(map.ToSnapshot().Errors);
    }

    [Theory]
    [MemberData(nameof(Seeds))]
    public void 同じ種ならいつも同じマップになる(int seed) =>
        Assert.Equal(RandomMap.Create(seed).ToString(), RandomMap.Create(seed).ToString());

    [Fact]
    public void ふだん試す種の中に確かめたい形がそれぞれいくつもある()
    {
        var maps = Enumerable.Range(1, 60).Select(RandomMap.Create).ToArray();

        // どれかの形が出なくなると、ランダムなマップのテストが、気づかないうちに何も確かめなくなる
        Assert.All(
            new Dictionary<string, int>
            {
                ["行き止まり"] = maps.Count(m => m.Panels.Any(p => p.Kind == RandomPanelKind.DeadEnd)),
                ["特殊消耗品受け渡しパネル"] = maps.Count(m => m.Panels.Any(p => p.Kind == RandomPanelKind.SpecialTransfer)),
                ["一方通行"] = maps.Count(m => m.Lines.Any(l => l.OneWay)),
                ["回り道"] = maps.Count(m => m.Lines.Count >= m.Panels.Count),
                ["斜めのライン"] = maps.Count(m => m.Lines.Any(l => l.Heading % 90 != 0)),
                ["まっすぐなライン"] = maps.Count(m => m.Lines.All(l => l.Heading % 90 == 0)),
            },
            shape => Assert.True(shape.Value >= 10, $"{shape.Key}のあるマップが {shape.Value} 個しかありません。"));
    }
}
