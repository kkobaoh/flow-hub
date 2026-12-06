using System.Text.Json;
using FlowHub.AgvSimulator;

namespace FlowHub.LayoutSimulator;

/// <summary>AGV を置く場所（位置リセットするパネルと向き）。行き止まりのパネルなら、向きは入ってくる向き。</summary>
internal sealed record AgvPlacement(string Id, string Panel, int Heading);

/// <summary>
/// 流すシナリオ（docs/development.md「構成を比べるシミュレーション」）。
/// </summary>
internal sealed record Scenario
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    /// <summary>報告に出す名前。</summary>
    public string Name { get; init; } = "";

    /// <summary>もとの構成（マップ、AGV、装置、ステーション）。初期データと同じ形のファイル。</summary>
    public string InitialData { get; init; } = "";

    /// <summary>置く AGV（もとの構成に登録してあるもの）。置かなかった AGV は、切り離しのまま動かない。</summary>
    public IReadOnlyList<AgvPlacement> Agvs { get; init; } = [];

    /// <summary>ならしの時間（分）。この間の動きは数えない。</summary>
    public double WarmUpMinutes { get; init; } = 30;

    /// <summary>数える時間（分）。ならしの時間のあとから数える。</summary>
    public double MeasureMinutes { get; init; } = 480;

    /// <summary>需要（スロットのある装置が消耗品を使う時間）。書かなければ、装置は消耗品を使わない。</summary>
    public DemandSettings? Demand { get; init; }

    /// <summary>乱数の種（使う時間のばらつき）。同じ種なら、同じ結果になる。</summary>
    public int Seed { get; init; } = 1;

    /// <summary>AGV の動き（走る速さ、回転やキャリアの時間、充電残量）。つなぐ先と AGV の ID、充電ピンのあるパネルは、ここでは使わない（もとの構成から決まる）。</summary>
    public AgvSimulatorOptions Agv { get; init; } = new();

    /// <summary>ファイルから読む。もとの構成のファイルは、シナリオのファイルの場所から見た道でよい。</summary>
    /// <exception cref="ArgumentException">中身が正しくないとき。</exception>
    public static Scenario Load(string path)
    {
        var full = Path.GetFullPath(path);
        Scenario scenario;
        try
        {
            scenario = JsonSerializer.Deserialize<Scenario>(File.ReadAllText(full), Json) ?? throw new ArgumentException($"シナリオ {path} が空です。");
        }
        catch (JsonException e)
        {
            throw new ArgumentException($"シナリオ {path} を読めません（{e.Message}）。", e);
        }

        scenario = scenario with
        {
            Name = string.IsNullOrWhiteSpace(scenario.Name) ? Path.GetFileNameWithoutExtension(full) : scenario.Name,
            InitialData = Path.GetFullPath(scenario.InitialData, Path.GetDirectoryName(full)!),
        };
        scenario.Validate();
        return scenario;
    }

    /// <exception cref="ArgumentException">中身が正しくないとき。</exception>
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(InitialData) || !File.Exists(InitialData))
        {
            throw new ArgumentException($"もとの構成のファイル（initialData）がありません（{InitialData}）。");
        }

        if (!(WarmUpMinutes >= 0) || !(MeasureMinutes > 0))
        {
            throw new ArgumentException($"ならしの時間（warmUpMinutes）は 0 以上、数える時間（measureMinutes）は正の値にします（{WarmUpMinutes}、{MeasureMinutes}）。");
        }

        if (Agvs.Any(a => string.IsNullOrWhiteSpace(a.Id) || string.IsNullOrWhiteSpace(a.Panel)) || Agvs.Select(a => a.Id).Distinct(StringComparer.Ordinal).Count() != Agvs.Count)
        {
            throw new ArgumentException("置く AGV（agvs）には、ID とパネルを入れ、同じ ID を2回書きません。");
        }

        if (Agvs.Select(a => a.Panel).Distinct(StringComparer.Ordinal).Count() != Agvs.Count)
        {
            throw new ArgumentException("置く AGV（agvs）は、1つのパネルに1台だけ置きます。");
        }

        Demand?.Validate();
        Agv.Validate();
    }
}
