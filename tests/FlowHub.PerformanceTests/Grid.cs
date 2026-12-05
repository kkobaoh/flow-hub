namespace FlowHub.PerformanceTests;

/// <summary>測るための見本の工場：縦横にパネルを並べた格子（隣どうしは 1500mm、どれも回転できる）。</summary>
internal static class Grid
{
    public const int DistanceMm = 1500;

    /// <summary>行 row、列 column のパネルの ID。</summary>
    public static string Id(int row, int column) => $"P{row:D2}-{column:D2}";

    /// <summary>格子のつながり（右へ 90度、下へ 180度）。</summary>
    public static IEnumerable<(string From, string To, int Heading)> Edges(int size)
    {
        for (var row = 0; row < size; row++)
        {
            for (var column = 0; column < size; column++)
            {
                if (column + 1 < size)
                {
                    yield return (Id(row, column), Id(row, column + 1), 90);
                }

                if (row + 1 < size)
                {
                    yield return (Id(row, column), Id(row + 1, column), 180);
                }
            }
        }
    }

    /// <summary>
    /// 台数ぶんの、重ならない出発のパネルと行き先のパネル（決まった種で選ぶので、毎回同じ）。
    /// </summary>
    public static IReadOnlyList<(string Start, string Goal)> Trips(int size, int count, int seed = 20261205)
    {
        var random = new Random(seed);
        var panels = Enumerable.Range(0, size * size).Select(i => Id(i / size, i % size)).ToArray();
        var starts = panels.OrderBy(_ => random.Next()).Take(count).ToArray();
        var goals = panels.Except(starts).OrderBy(_ => random.Next()).Take(count).ToArray();
        return [.. starts.Zip(goals)];
    }
}
