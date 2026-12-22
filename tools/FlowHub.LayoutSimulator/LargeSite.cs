using System.Text.Json.Nodes;

namespace FlowHub.LayoutSimulator;

/// <summary>
/// 長時間の負荷試験（--load）で流す、大きな現場の見本。AGV・装置・ステーションを同じ台数ずつ置く（将来の最大は100台ずつ。docs/domain/system.md「システムの規模」）。
/// </summary>
/// <remarks>
/// 2列ならべた通路（すれ違える）を1組にし、通路の上と下に、行き止まりのパネル（装置、ステーション、ローダー、充電ピンのある待機パネル）を並べる。
/// 通路の組どうしは、左の端、まんなか、右の端でつなぐ。待機パネルは、AGV と同じ数だけある。同じ台数なら、いつも同じ現場になる。
///
///   ┴ ┴ ┼ ┴ ┴      ┴・┬ ＝ 行き止まり、┼ ＝ 通路の組のつなぎ
///   ─ ─ ─ ─ ─
///   ─ ─ ─ ─ ─
///   ┬ ┬ ┼ ┬ ┬
/// </remarks>
internal static class LargeSite
{
    /// <summary>通路の長さ（パネルの数）。</summary>
    private const int Width = 30;

    /// <summary>流す時間（分。仮の時刻で）。3日。増え続けているかは、ならしの1日のあとの、1日ごとの平均で比べるため（<see cref="GrowthJudgement"/>）。</summary>
    private const double DefaultMinutes = 3 * 24 * 60;

    private const int DistanceMm = 1500;
    private const string Carrier = "tool-carrier";

    /// <summary>行き止まりのパネル。</summary>
    /// <param name="Heading">入ってくる向き（止まるときの向き）。</param>
    private sealed record DeadEnd(string Id, int Column, int Row, string Aisle, int Heading);

    /// <summary>もとの構成（初期データと同じ形）と、流すシナリオを作り、フォルダーに書く。</summary>
    /// <param name="size">AGV・装置・ステーションの台数（それぞれ1以上）。</param>
    /// <param name="directory">もとの構成のファイルを書くフォルダー。</param>
    public static Scenario Create(int size, string directory)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(size, 1);
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        var loaders = Math.Max(1, size / 10);
        var (panels, connections, deadEnds) = Aisles(needed: (3 * size) + loaders);

        // 種類が偏らないように混ぜてから、順に割り当てる（種はいつも同じ）
        new Random(1).Shuffle(deadEnds);
        var standbys = deadEnds[..size];
        var devices = deadEnds[size..(2 * size)];
        var stations = deadEnds[(2 * size)..(3 * size)];
        var doors = deadEnds[(3 * size)..((3 * size) + loaders)];
        foreach (var end in deadEnds.Take((3 * size) + loaders))
        {
            var panel = Panel(end.Id, standbys.Contains(end) ? "Standby" : "Transfer", end.Column, end.Row);
            if (standbys.Contains(end))
            {
                panel["chargingPin"] = true;
            }

            panels.Add(panel);
            connections.Add(end.Heading == 0 ? Connection(end.Id, end.Aisle, 180) : Connection(end.Aisle, end.Id, 180));
        }

        var path = Path.Combine(directory, "large-site.json");
        File.WriteAllText(path, Configuration(size, loaders, panels, connections, devices, stations, doors).ToJsonString());
        return new Scenario
        {
            Name = $"大きな現場（AGV・装置・ステーション {size}台ずつ）",
            InitialData = path,
            Agvs = [.. standbys.Select((end, index) => new AgvPlacement(Agv(index), end.Id, end.Heading))],
            WarmUpMinutes = 0,
            MeasureMinutes = DefaultMinutes,
            Demand = new DemandSettings { UseMinutes = 60, SpreadMinutes = 15 },
            Works = new WorkDemandSettings
            {
                Entry = new TimeSpread { Minutes = 30, SpreadMinutes = 10 },
                Designations = [new WorkDesignationSetting { Recipe = "R", Size = "12インチ" }],
                Processing = new TimeSpread { Minutes = 20, SpreadMinutes = 5 },
                TakeOut = new TimeSpread { Minutes = 2 },
            },
            SpreadReplenishment = true,
            ImprovePlans = false,
            HistoryRetentionDays = 1,
        };
    }

    private static (JsonArray Panels, JsonArray Connections, DeadEnd[] DeadEnds) Aisles(int needed)
    {
        var links = new[] { 0, Width / 2, Width - 1 };
        JsonArray panels = [];
        JsonArray connections = [];
        List<DeadEnd> deadEnds = [];
        for (var unit = 0; deadEnds.Count < needed; unit++)
        {
            var top = unit * 4;
            for (var column = 0; column < Width; column++)
            {
                panels.Add(Panel(Aisle(top + 1, column), "Normal", column, top + 1));
                panels.Add(Panel(Aisle(top + 2, column), "Normal", column, top + 2));
                connections.Add(Connection(Aisle(top + 1, column), Aisle(top + 2, column), 180));
                if (column > 0)
                {
                    connections.Add(Connection(Aisle(top + 1, column - 1), Aisle(top + 1, column), 90));
                    connections.Add(Connection(Aisle(top + 2, column - 1), Aisle(top + 2, column), 90));
                }

                if (!links.Contains(column))
                {
                    deadEnds.Add(new DeadEnd($"S{top:D3}-{column:D2}", column, top, Aisle(top + 1, column), 0));
                    deadEnds.Add(new DeadEnd($"S{top + 3:D3}-{column:D2}", column, top + 3, Aisle(top + 2, column), 180));
                }
                else if (unit > 0)
                {
                    panels.Add(Panel(Aisle(top - 1, column), "Normal", column, top - 1));
                    panels.Add(Panel(Aisle(top, column), "Normal", column, top));
                    connections.Add(Connection(Aisle(top - 2, column), Aisle(top - 1, column), 180));
                    connections.Add(Connection(Aisle(top - 1, column), Aisle(top, column), 180));
                    connections.Add(Connection(Aisle(top, column), Aisle(top + 1, column), 180));
                }
            }
        }

        return (panels, connections, [.. deadEnds]);
    }

    private static JsonObject Configuration(int size, int loaders, JsonArray panels, JsonArray connections, DeadEnd[] devices, DeadEnd[] stations, DeadEnd[] doors)
    {
        // ワークは、2つの工程。装置の先頭から、ローダーと同じ数ずつを、工程1と工程2に使う（足りなければ、同じ装置を使う）
        string[] first = [.. Enumerable.Range(0, loaders).Select(Device)];
        string[] second = [.. Enumerable.Range(loaders, loaders).Where(index => index < size).Select(Device)];
        string[] workDevices = [.. first.Concat(second)];
        string[] varieties = ["DR-1", "DR-2", "DR-3", "DR-4"];
        return new JsonObject
        {
            ["map"] = new JsonObject { ["panelSizeMm"] = DistanceMm, ["panels"] = panels, ["connections"] = connections },
            ["agvTypes"] = new JsonArray(new JsonObject
            {
                ["id"] = "standard", ["name"] = "標準の AGV", ["forwardSpeedMmPerSecond"] = 500, ["backwardSpeedMmPerSecond"] = 250, ["rotationSpeedDegreesPerSecond"] = 90,
            }),
            ["agvs"] = Each(Enumerable.Range(0, size), index => new JsonObject { ["serialNumber"] = Agv(index), ["type"] = "standard", ["carrier"] = Carrier }),
            ["works"] = new JsonObject
            {
                ["sizes"] = new JsonArray("12インチ"),
                ["frameTypes"] = new JsonArray("標準フレーム"),
                ["devices"] = Each(workDevices, device => new JsonObject { ["deviceSerialNumber"] = device, ["input"] = "Bare", ["output"] = "Bare", ["capacity"] = 1 }),
                ["loaders"] = Each(doors.Index(), door => new JsonObject
                {
                    ["serialNumber"] = $"LD{door.Index + 1:D4}", ["transferPanel"] = door.Item.Id, ["input"] = "Bare", ["output"] = "Bare", ["capacity"] = 2,
                }),
                ["recipes"] = new JsonArray(new JsonObject
                {
                    ["id"] = "R",
                    ["steps"] = Each(new[] { first, second }.Where(step => step.Length > 0), step => Each(step, device => new JsonObject { ["device"] = device, ["data"] = "STD" })),
                }),
                ["carriers"] = new JsonObject { ["Bare"] = Carrier, ["Framed"] = Carrier },
            },
            ["consumables"] = new JsonObject
            {
                ["processTypes"] = new JsonArray(new JsonObject { ["id"] = "drill" }),
                ["plateTypes"] = new JsonArray(),
                ["kinds"] = new JsonArray(new JsonObject { ["kind"] = "grinderWheel", ["processType"] = "drill", ["carrier"] = Carrier, ["capacity"] = 4 }),
                ["varieties"] = Each(varieties, variety => new JsonObject { ["id"] = variety, ["kind"] = "grinderWheel" }),
                ["devices"] = Each(devices.Index(), device => new JsonObject { ["serialNumber"] = Device(device.Index), ["transferPanel"] = device.Item.Id, ["slotsPerStocker"] = new JsonArray(10) }),
                ["stations"] = Each(stations.Index(), station => new JsonObject
                {
                    ["serialNumber"] = $"ST{station.Index + 1:D4}", ["transferPanel"] = station.Item.Id, ["kinds"] = new JsonArray("grinderWheel"),
                }),
                ["stockerSettings"] = Each(Enumerable.Range(0, size), index => new JsonObject
                {
                    ["deviceSerialNumber"] = Device(index),
                    ["counts"] = new JsonObject { [varieties[index % 4]] = 2, [varieties[(index + 1) % 4]] = 2 },
                }),
                ["expectedArrivals"] = new JsonArray(),
                ["plateCarrier"] = Carrier,
            },
        };
    }

    private static JsonArray Each<T>(IEnumerable<T> items, Func<T, JsonNode> make) => [.. items.Select(item => make(item))];

    private static string Agv(int index) => $"AG{index + 1:D4}";

    private static string Device(int index) => $"AA{index + 1:D4}";

    private static string Aisle(int row, int column) => $"P{row:D3}-{column:D2}";

    private static JsonObject Panel(string id, string type, int column, int row) => new() { ["id"] = id, ["type"] = type, ["column"] = column, ["row"] = row };

    private static JsonObject Connection(string from, string to, int heading) => new() { ["from"] = from, ["to"] = to, ["distanceMm"] = DistanceMm, ["heading"] = heading };
}
