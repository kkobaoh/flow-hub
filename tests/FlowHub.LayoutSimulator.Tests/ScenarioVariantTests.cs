using System.Text.Json;

namespace FlowHub.LayoutSimulator.Tests;

/// <summary>シナリオの案（使う AGV の台数、使うステーション）を、流す1回ぶんに広げることのテスト。</summary>
public sealed class ScenarioVariantTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("flowhub-layout-variant-tests-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private string BaseFile()
    {
        var path = Path.Combine(_directory, "base.json");
        File.WriteAllText(path, """
            {
              // もとの構成
              "map": { "panels": [ { "id": "SB", "chargingPin": true }, { "id": "P1" } ] },
              "consumables": {
                "stations": [
                  { "serialNumber": "ST0001", "transferPanel": "P1", "kinds": ["drill"] },
                  { "serialNumber": "ST0002", "transferPanel": "P2", "kinds": ["drill"] }
                ]
              }
            }
            """);
        return path;
    }

    private ScenarioFile Base(params ScenarioVariant[] variants) => new(new Scenario
    {
        Name = "もと",
        InitialData = BaseFile(),
        Agvs = [new AgvPlacement("AG0001", "SB", 270), new AgvPlacement("AG0002", "SB2", 90), new AgvPlacement("AG0003", "SB3", 90)],
    }, variants);

    [Fact]
    public void 案を書かなければAGVもステーションもすべて使う1回になる()
    {
        var run = Assert.Single(Base().Expand());

        Assert.Equal("もと", run.Name);
        Assert.Equal(3, run.Agvs.Count);
        Assert.IsType<AllStations>(run.Stations);
    }

    [Fact]
    public void 台数を書いた案はAGVを書いた順に先頭からその台数だけ置く()
    {
        var runs = Base(new ScenarioVariant { Name = "1台", AgvCount = 1 }, new ScenarioVariant { Name = "2台", AgvCount = 2 }, new ScenarioVariant { Name = "全部" }).Expand();

        Assert.Equal(["もと／1台", "もと／2台", "もと／全部"], runs.Select(r => r.Name));
        Assert.Equal(["AG0001"], runs[0].Agvs.Select(a => a.SerialNumber));
        Assert.Equal(["AG0001", "AG0002"], runs[1].Agvs.Select(a => a.SerialNumber));
        Assert.Equal(3, runs[2].Agvs.Count);
    }

    [Fact]
    public void 台数が置けるAGVより多いか負なら流さない()
    {
        Assert.Contains("agvCount", Assert.Throws<ArgumentException>(() => Base(new ScenarioVariant { Name = "多い", AgvCount = 4 }).Expand()).Message, StringComparison.Ordinal);
        Assert.Throws<ArgumentException>(() => Base(new ScenarioVariant { Name = "負", AgvCount = -1 }).Expand());
    }

    [Fact]
    public void ステーションを書いた案はそのステーションだけを使う()
    {
        var run = Assert.Single(Base(new ScenarioVariant { Name = "ST0002 だけ", Stations = ["ST0002"] }).Expand());

        Assert.Equal(["ST0002"], Assert.IsType<OnlyStations>(run.Stations).Ids);
    }

    [Fact]
    public void もとの構成にないステーションを書いたら流さない()
    {
        var error = Assert.Throws<ArgumentException>(() => Base(new ScenarioVariant { Name = "ない", Stations = ["ST0009"] }).Expand());

        Assert.Contains("ST0009", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void 案の名前がないか重なっていたら流さない()
    {
        Assert.Throws<ArgumentException>(() => Base(new ScenarioVariant { Name = " " }).Expand());
        Assert.Throws<ArgumentException>(() => Base(new ScenarioVariant { Name = "同じ" }, new ScenarioVariant { Name = "同じ" }).Expand());
    }

    [Fact]
    public void シナリオのファイルから案を読む()
    {
        var path = Path.Combine(_directory, "scenario.json");
        File.WriteAllText(path, $$"""
            {
              "name": "もと",
              "initialData": {{JsonSerializer.Serialize(BaseFile())}},
              "agvs": [ { "serialNumber": "AG0001", "panel": "SB", "heading": 270 }, { "serialNumber": "AG0002", "panel": "SB2", "heading": 90 } ],
              "variants": [ { "name": "1台・ST0001", "agvCount": 1, "stations": ["ST0001"] } ]
            }
            """);

        var run = Assert.Single(ScenarioFile.Load(path).Expand());

        Assert.Equal("もと／1台・ST0001", run.Name);
        Assert.Single(run.Agvs);
        Assert.Equal(["ST0001"], Assert.IsType<OnlyStations>(run.Stations).Ids);
    }

    [Fact]
    public void リポジトリに入っている見本のシナリオを読めて案に広げられる()
    {
        var runs = ScenarioFile.Load(RepositoryFiles.SampleScenario).Expand();

        Assert.Equal(["初期データ／AGV 1台", "初期データ／AGV 2台"], runs.Select(r => r.Name));
        Assert.Equal([1, 2], runs.Select(r => r.Agvs.Count));
        Assert.All(runs, run => Assert.NotNull(run.Demand));
    }

    // ---- もとの構成 ----

    [Fact]
    public void リポジトリに入っている初期データからステーションと充電ピンのあるパネルを読める()
    {
        // 初期データの形（項目の名前）が変わると、エラーにならずに空で読めてしまうので、ここで気づけるようにする
        Assert.Equal(["ST0001", "ST0002"], BaseConfiguration.StationSerialNumbers(RepositoryFiles.InitialData));
        Assert.Equal(["SB2"], BaseConfiguration.ChargePanels(RepositoryFiles.InitialData));
    }

    [Fact]
    public void リポジトリに入っている初期データから使わないステーションを外せる()
    {
        var json = BaseConfiguration.WithStations(RepositoryFiles.InitialData, new OnlyStations(["ST0002"]));
        var path = Path.Combine(Path.GetTempPath(), $"flowhub-layout-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, json);
        try
        {
            Assert.Equal(["ST0002"], BaseConfiguration.StationSerialNumbers(path));
            Assert.Equal(["SB2"], BaseConfiguration.ChargePanels(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void もとの構成からステーションと充電ピンのあるパネルを読む()
    {
        Assert.Equal(["ST0001", "ST0002"], BaseConfiguration.StationSerialNumbers(BaseFile()));
        Assert.Equal(["SB"], BaseConfiguration.ChargePanels(BaseFile()));
    }

    [Fact]
    public void 使わないステーションを外したもとの構成を作る()
    {
        var json = BaseConfiguration.WithStations(BaseFile(), new OnlyStations(["ST0002"]));

        var path = Path.Combine(_directory, "filtered.json");
        File.WriteAllText(path, json);
        Assert.Equal(["ST0002"], BaseConfiguration.StationSerialNumbers(path));
        Assert.Equal(["SB"], BaseConfiguration.ChargePanels(path)); // ほかは変えない（受け渡しパネルもマップに残る）
    }
}
