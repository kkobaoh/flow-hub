using System.Text.Json;
using System.Text.Json.Serialization;
using FlowHub.AgvSimulator;
using FlowHub.Api.Composition;

namespace FlowHub.LayoutSimulator;

/// <summary>AGV を置く場所（位置リセットするパネルと向き）。行き止まりのパネルなら、向きは入ってくる向き。</summary>
internal sealed record AgvPlacement(string SerialNumber, string Panel, int Heading);

/// <summary>
/// 比べる案。もとの構成のうち、使う AGV の台数と、使うステーションを変える。書かなかったものは、すべて使う。
/// </summary>
internal sealed record ScenarioVariant
{
    /// <summary>報告に出す、案の名前。</summary>
    public string Name { get; init; } = "";

    /// <summary>使う AGV の台数。シナリオの agvs に書いた順に、先頭からこの台数を置く。書かなければ（null）、すべて置く。</summary>
    public int? AgvCount { get; init; }

    /// <summary>使うステーションの ID。ほかのステーションは、もとの構成から外す。書かなければ（null）、すべて使う。</summary>
    public IReadOnlyList<string>? Stations { get; init; }
}

/// <summary>
/// 流すシナリオ（tools/FlowHub.LayoutSimulator/README.md「使い方」）。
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

    /// <summary>ワークの動き（入庫の間隔と指定、加工と取り出しの時間）。書かなければ、ワークは入庫しない。</summary>
    public WorkDemandSettings? Works { get; init; }

    /// <summary>仮の上位が、補充を入れるステーションを、頼みごとに順に替えるか。書かなければ、いつも同じステーション（ID の順で一番目）に入れる。</summary>
    public bool SpreadReplenishment { get; init; }

    /// <summary>
    /// 全台の計画の改善をするか（書かなければ、する）。改善にかけてよい時間は、仮の時刻では減らないので、早送りでは打ち切られずに最後まで試す。
    /// AGV が多いと、流すのに時間がかかりすぎるので、負荷を見るときは、しない（false）にする。
    /// </summary>
    public bool ImprovePlans { get; init; } = true;

    /// <summary>消耗品のこれまでの動きを残す日数（製品の設定と同じ）。負荷試験では、古い記録が消えて増え続けないことを短い時間で見るため、1日にする。</summary>
    public int HistoryRetentionDays { get; init; } = FlowHubSettings.DefaultHistoryRetentionDays;

    /// <summary>乱数の種（使う時間のばらつき）。同じ種なら、同じ結果になる。</summary>
    public int Seed { get; init; } = 1;

    /// <summary>AGV の動き（走る速さ、回転やキャリアの時間、充電残量）。つなぐ先と AGV の ID、充電ピンのあるパネルは、ここでは使わない（もとの構成から決まる）。</summary>
    public AgvSimulatorOptions Agv { get; init; } = new();

    /// <summary>比べる案。書かなければ、AGV もステーションもすべて使う1回だけを流す。</summary>
    public IReadOnlyList<ScenarioVariant> Variants { get; init; } = [];

    /// <summary>使うステーション（案を広げたときに決まる。シナリオのファイルには書かない）。</summary>
    [JsonIgnore]
    public StationChoice Stations { get; init; } = new AllStations();

    /// <summary>
    /// 案ごとに、流す1回ぶんのシナリオに広げる（名前は「シナリオ／案」）。案がなければ、このシナリオのまま1回。
    /// </summary>
    /// <exception cref="ArgumentException">案の中身が正しくないとき。</exception>
    public IReadOnlyList<Scenario> Expand()
    {
        if (Variants.Count == 0)
        {
            return [this];
        }

        if (Variants.Any(v => string.IsNullOrWhiteSpace(v.Name)) || Variants.Select(v => v.Name).Distinct(StringComparer.Ordinal).Count() != Variants.Count)
        {
            throw new ArgumentException($"{Name}：案（variants）には名前（name）を入れ、同じ名前を2回書きません。");
        }

        var known = BaseConfiguration.StationSerialNumbers(InitialData);
        return [.. Variants.Select(variant =>
        {
            if (variant.AgvCount is { } count && (count < 0 || count > Agvs.Count))
            {
                throw new ArgumentException($"{Name}／{variant.Name}：使う AGV の台数（agvCount）は、0 以上、置く AGV（agvs）の数（{Agvs.Count}）以下にします（{count}）。");
            }

            if (variant.Stations?.Where(id => !known.Contains(id, StringComparer.Ordinal)).ToArray() is { Length: > 0 } unknown)
            {
                throw new ArgumentException($"{Name}／{variant.Name}：もとの構成にないステーションです（{string.Join("、", unknown)}）。");
            }

            return this with
            {
                Name = $"{Name}／{variant.Name}",
                Agvs = [.. Agvs.Take(variant.AgvCount ?? Agvs.Count)],
                Stations = variant.Stations is { } stations ? new OnlyStations([.. stations]) : new AllStations(),
                Variants = [],
            };
        })];
    }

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

        if (Agvs.Any(a => string.IsNullOrWhiteSpace(a.SerialNumber) || string.IsNullOrWhiteSpace(a.Panel)) || Agvs.Select(a => a.SerialNumber).Distinct(StringComparer.Ordinal).Count() != Agvs.Count)
        {
            throw new ArgumentException("置く AGV（agvs）には、ID とパネルを入れ、同じ ID を2回書きません。");
        }

        if (Agvs.Select(a => a.Panel).Distinct(StringComparer.Ordinal).Count() != Agvs.Count)
        {
            throw new ArgumentException("置く AGV（agvs）は、1つのパネルに1台だけ置きます。");
        }

        Demand?.Validate();
        Works?.Validate();
        Agv.Validate();
    }
}
