using System.Text.Json.Serialization;
using FlowHub.AgvSimulator;
using FlowHub.Api.Composition;

namespace FlowHub.LayoutSimulator;

/// <summary>AGV を置く場所（位置リセットするパネルと向き）。行き止まりのパネルなら、向きは入ってくる向き。</summary>
internal sealed record AgvPlacement(string SerialNumber, string Panel, int Heading);

/// <summary>
/// 流す1回ぶんのシナリオ。ファイルに書いたものは <see cref="ScenarioFile"/> で読み、案ごとにこの形へ広げる。
/// </summary>
internal sealed record Scenario
{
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

    /// <summary>使うステーション（案を広げたときに決まる。ファイルのこの場所には書けないので、読まない）。</summary>
    [JsonIgnore]
    public StationChoice Stations { get; init; } = new AllStations();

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
