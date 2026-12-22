using System.Globalization;
using System.Text;

namespace FlowHub.Tests.Shared;

/// <summary>ランダムなマップのパネルの種類。</summary>
internal enum RandomPanelKind
{
    /// <summary>通常パネル。</summary>
    Normal,

    /// <summary>行き止まりのパネル（受け渡しパネル、待機パネル）。前進でだけ入り、後退でだけ出て、中では回転できない。</summary>
    DeadEnd,

    /// <summary>特殊消耗品受け渡しパネル。通過でき、中で回転できる。</summary>
    SpecialTransfer,
}

/// <summary>ランダムなマップのパネル。</summary>
internal sealed record RandomPanel(string Id, RandomPanelKind Kind);

/// <summary>ランダムなマップのつながり。<paramref name="Heading"/> は From から To へ進む向き。一方通行なら From から To へだけ進める。</summary>
internal sealed record RandomLine(string From, string To, int DistanceMm, int Heading, bool OneWay);

/// <summary>
/// 種から決まる、ランダムだが必ず正しいマップ（docs/domain/traffic.md「パネルとマップ」）。同じ種なら、いつも同じマップになる。
/// </summary>
/// <remarks>
/// でたらめに作って検証で捨てるのではなく、正しさを壊さない手順で作る。
/// 縦横に並べたパネルを、まず最小限のつながり（全域木）で1つにつなぎ、その端のいくつかを行き止まりにしてから、つながりを足す。
/// 一方通行は、向きを付けても互いに行き来できるところにだけ付ける。
/// どのコンテキストの型も使わない（ルーティングは、マップを知らないため）。使うテストが、自分の入力の形に写す。
/// 本物のマップの検証に通ることは、FlowHub.Map.Tests の RandomMapTests で確かめる。
/// </remarks>
internal sealed class RandomMap
{
    private const string CountVariable = "FLOWHUB_RANDOM_MAPS";
    private const int DefaultCount = 60;

    private RandomMap(int seed, IReadOnlyList<RandomPanel> panels, IReadOnlyList<RandomLine> lines)
    {
        Seed = seed;
        Panels = panels;
        Lines = lines;
    }

    public int Seed { get; }

    public IReadOnlyList<RandomPanel> Panels { get; }

    public IReadOnlyList<RandomLine> Lines { get; }

    /// <summary>
    /// 試す種（1 から）。小さい種ほど小さいマップになるので、失敗したら、いちばん小さい種から調べる。
    /// ふだんは 60 個。多く試すときは、環境変数 FLOWHUB_RANDOM_MAPS で数を決める。
    /// </summary>
    public static IEnumerable<int> Seeds()
    {
        var text = Environment.GetEnvironmentVariable(CountVariable);
        var count = string.IsNullOrEmpty(text) ? DefaultCount : int.Parse(text, CultureInfo.InvariantCulture);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);
        return Enumerable.Range(1, count);
    }

    /// <summary>種からマップを作る。大きさも種で決まる（いちばん大きくて 8×8）。</summary>
    public static RandomMap Create(int seed)
    {
        var random = new Random(seed);
        var largest = Math.Min(3 + (seed / 10), 8);
        return Create(seed, random.Next(2, largest + 1), random.Next(2, largest + 1), random);
    }

    /// <summary>種と大きさ（パネルの行と列の数）を決めて、マップを作る。</summary>
    public static RandomMap Create(int seed, int rows, int columns) => Create(seed, rows, columns, new Random(seed));

    private static RandomMap Create(int seed, int rows, int columns, Random random)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(rows);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(columns);

        var candidates = Candidates(rows, columns, random);
        random.Shuffle(candidates);
        var ids = Ids(rows, columns);

        var (tree, unused) = SpanningTree(ids, candidates);
        var deadEnds = ChooseDeadEnds(ids, tree, random);
        var extraRate = random.NextDouble();
        var lines = tree
            .Concat(unused.Where(line => !deadEnds.Contains(line.From) && !deadEnds.Contains(line.To) && random.NextDouble() < extraRate))
            .ToList();
        var specials = ChooseSpecials(ids, lines, deadEnds, random);
        MakeOneWay(lines, deadEnds, random);

        var panels = ids.Select(id => new RandomPanel(
            id,
            deadEnds.Contains(id) ? RandomPanelKind.DeadEnd
            : specials.Contains(id) ? RandomPanelKind.SpecialTransfer
            : RandomPanelKind.Normal));
        return new RandomMap(seed, [.. panels], lines);
    }

    /// <summary>失敗の文に出す、マップの中身（そのまま固定のテストに書き写せるように、すべて出す）。</summary>
    public override string ToString()
    {
        var text = new StringBuilder();
        text.AppendLine(CultureInfo.InvariantCulture, $"種 {Seed}：パネル {Panels.Count} 枚、つながり {Lines.Count} 本");
        text.AppendLine(CultureInfo.InvariantCulture, $"  通常でないパネル：{string.Join("、", Panels.Where(p => p.Kind != RandomPanelKind.Normal).Select(p => $"{p.Id}={p.Kind}"))}");
        foreach (var line in Lines)
        {
            text.AppendLine(CultureInfo.InvariantCulture, $"  {line.From} {(line.OneWay ? "→" : "―")} {line.To}（{line.DistanceMm}mm、{line.Heading}度）");
        }

        return text.ToString();
    }

    private static string Id(int row, int column) => $"P{row:D2}-{column:D2}";

    private static string[] Ids(int rows, int columns) =>
        [.. Enumerable.Range(0, rows).SelectMany(row => Enumerable.Range(0, columns).Select(column => Id(row, column)))];

    /// <summary>
    /// 隣どうしのパネルの、つながりの候補。列と行の間隔は、所要時間の同じ経路ができやすいように、きりのよい少しの種類から選ぶ。
    /// 半分のマップは、全体を傾けて、斜めのラインにする。
    /// </summary>
    private static RandomLine[] Candidates(int rows, int columns, Random random)
    {
        int[] distances = [800, 1200, 1600];
        var eastward = Enumerable.Range(0, columns).Select(_ => random.GetItems(distances, 1)[0]).ToArray();
        var southward = Enumerable.Range(0, rows).Select(_ => random.GetItems(distances, 1)[0]).ToArray();
        var tilt = random.Next(2) == 0 ? 0 : random.Next(360);

        return
        [
            .. from row in Enumerable.Range(0, rows)
               from column in Enumerable.Range(0, columns - 1)
               select new RandomLine(Id(row, column), Id(row, column + 1), eastward[column], (90 + tilt) % 360, OneWay: false),
            .. from row in Enumerable.Range(0, rows - 1)
               from column in Enumerable.Range(0, columns)
               select new RandomLine(Id(row, column), Id(row + 1, column), southward[row], (180 + tilt) % 360, OneWay: false),
        ];
    }

    /// <summary>候補の順に、まだつながっていないところだけをつなぎ、全部のパネルを1つにする。残りの候補も返す。</summary>
    private static (List<RandomLine> Tree, List<RandomLine> Unused) SpanningTree(string[] ids, RandomLine[] candidates)
    {
        var group = ids.ToDictionary(id => id, id => id);
        var tree = new List<RandomLine>();
        var unused = new List<RandomLine>();
        foreach (var line in candidates)
        {
            var (from, to) = (group[line.From], group[line.To]);
            if (from == to)
            {
                unused.Add(line);
                continue;
            }

            tree.Add(line);
            foreach (var id in ids.Where(id => group[id] == from))
            {
                group[id] = to;
            }
        }

        return (tree, unused);
    }

    /// <summary>つながりが1本だけのパネルの半分ほどを、行き止まりにする。行き止まりの隣は、通常パネルに残す。</summary>
    private static HashSet<string> ChooseDeadEnds(string[] ids, List<RandomLine> tree, Random random)
    {
        var deadEnds = new HashSet<string>();
        foreach (var id in ids)
        {
            string[] neighbors = [.. NeighborsOf(id, tree)];
            if (neighbors.Length == 1 && !deadEnds.Contains(neighbors[0]) && random.Next(2) == 0)
            {
                deadEnds.Add(id);
            }
        }

        return deadEnds;
    }

    /// <summary>行き止まりの隣でない通常パネルのいくつかを、特殊消耗品受け渡しパネルにする。</summary>
    private static HashSet<string> ChooseSpecials(string[] ids, List<RandomLine> lines, HashSet<string> deadEnds, Random random) =>
        [.. ids.Where(id => !deadEnds.Contains(id) && !NeighborsOf(id, lines).Any(deadEnds.Contains) && random.Next(10) == 0)];

    /// <summary>つながりのいくつかを一方通行にする。向きを付けると行き来できなくなるところは、そのまま残す。</summary>
    private static void MakeOneWay(List<RandomLine> lines, HashSet<string> deadEnds, Random random)
    {
        var rate = random.NextDouble() / 2;
        for (var i = 0; i < lines.Count; i++)
        {
            var original = lines[i];
            if (deadEnds.Contains(original.From) || deadEnds.Contains(original.To) || random.NextDouble() >= rate)
            {
                continue;
            }

            lines[i] = random.Next(2) == 0
                ? original with { OneWay = true }
                : new RandomLine(original.To, original.From, original.DistanceMm, (original.Heading + 180) % 360, OneWay: true);

            // 向きを付ける前は互いに行き来できるので、逆向きの回り道が残っていれば、付けたあとも行き来できる
            if (!CanReach(lines[i].To, lines[i].From, lines))
            {
                lines[i] = original;
            }
        }
    }

    private static IEnumerable<string> NeighborsOf(string id, List<RandomLine> lines) =>
        lines.Where(line => line.From == id || line.To == id).Select(line => line.From == id ? line.To : line.From);

    private static bool CanReach(string from, string to, List<RandomLine> lines)
    {
        var visited = new HashSet<string> { from };
        var pending = new Stack<string>([from]);
        while (pending.TryPop(out var current))
        {
            var next = lines
                .Where(line => line.From == current || (!line.OneWay && line.To == current))
                .Select(line => line.From == current ? line.To : line.From);
            foreach (var id in next.Where(visited.Add))
            {
                pending.Push(id);
            }
        }

        return visited.Contains(to);
    }
}
