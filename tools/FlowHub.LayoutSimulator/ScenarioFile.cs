using System.Text.Json;

namespace FlowHub.LayoutSimulator;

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
/// シナリオのファイル（tools/FlowHub.LayoutSimulator/README.md「使い方」）：もとになるシナリオと、比べる案。
/// ファイルでは、もとのシナリオの項目と案（variants）を、同じ1つのオブジェクトに並べて書く。
/// </summary>
/// <param name="Base">もとになるシナリオ。</param>
/// <param name="Variants">比べる案。なければ、もとのシナリオを1回だけ流す。</param>
internal sealed record ScenarioFile(Scenario Base, IReadOnlyList<ScenarioVariant> Variants)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    /// <summary>
    /// 案ごとに、流す1回ぶんのシナリオに広げる（名前は「シナリオ／案」）。案がなければ、もとのシナリオのまま1回。
    /// </summary>
    /// <exception cref="ArgumentException">案の中身が正しくないとき。</exception>
    public IReadOnlyList<Scenario> Expand()
    {
        if (Variants.Count == 0)
        {
            return [Base];
        }

        if (Variants.Any(v => string.IsNullOrWhiteSpace(v.Name)) || Variants.Select(v => v.Name).Distinct(StringComparer.Ordinal).Count() != Variants.Count)
        {
            throw new ArgumentException($"{Base.Name}：案（variants）には名前（name）を入れ、同じ名前を2回書きません。");
        }

        var known = BaseConfiguration.StationSerialNumbers(Base.InitialData);
        return [.. Variants.Select(variant =>
        {
            if (variant.AgvCount is { } count && (count < 0 || count > Base.Agvs.Count))
            {
                throw new ArgumentException($"{Base.Name}／{variant.Name}：使う AGV の台数（agvCount）は、0 以上、置く AGV（agvs）の数（{Base.Agvs.Count}）以下にします（{count}）。");
            }

            if (variant.Stations?.Where(id => !known.Contains(id, StringComparer.Ordinal)).ToArray() is { Length: > 0 } unknown)
            {
                throw new ArgumentException($"{Base.Name}／{variant.Name}：もとの構成にないステーションです（{string.Join("、", unknown)}）。");
            }

            return Base with
            {
                Name = $"{Base.Name}／{variant.Name}",
                Agvs = [.. Base.Agvs.Take(variant.AgvCount ?? Base.Agvs.Count)],
                Stations = variant.Stations is { } stations ? new OnlyStations([.. stations]) : new AllStations(),
            };
        })];
    }

    /// <summary>ファイルから読む。もとの構成のファイルは、シナリオのファイルの場所から見た道でよい。</summary>
    /// <exception cref="ArgumentException">中身が正しくないとき。</exception>
    public static ScenarioFile Load(string path)
    {
        var full = Path.GetFullPath(path);
        var text = File.ReadAllText(full);
        Scenario scenario;
        VariantsPart variants;
        try
        {
            // 同じ1つのオブジェクトを、もとのシナリオと、案の並びの2つの形で読む（それぞれ、知らない項目は読み飛ばす）
            scenario = JsonSerializer.Deserialize<Scenario>(text, Json) ?? throw new ArgumentException($"シナリオ {path} が空です。");
            variants = JsonSerializer.Deserialize<VariantsPart>(text, Json)!;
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
        return new ScenarioFile(scenario, variants.Variants);
    }

    /// <summary>ファイルのうち、案の並び。</summary>
    private sealed record VariantsPart
    {
        public IReadOnlyList<ScenarioVariant> Variants { get; init; } = [];
    }
}
