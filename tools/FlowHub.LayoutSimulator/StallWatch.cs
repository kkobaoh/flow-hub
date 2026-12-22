using System.Globalization;
using FlowHub.Map.Contracts;
using FlowHub.Traffic.Contracts;

namespace FlowHub.LayoutSimulator;

/// <summary>現場が固まったか。</summary>
internal abstract record StallResult;

/// <summary>固まっていない。</summary>
internal sealed record NotStalled : StallResult;

/// <summary>固まった（搬送が残っているのに、長いあいだ1件も届かない）。</summary>
/// <param name="Reason">固まったとみなしたわけと、動かせなくなっていた AGV。</param>
internal sealed record Stalled(string Reason) : StallResult;

/// <summary>
/// 長時間の負荷試験で、現場が固まったか（すべての AGV が待ち合って、搬送が届かなくなったか）を見張る。
/// 固まった現場は、何もしないので記録も増えない。そのまま「増え続けていない」と見立てないために、固まったら試験を失敗にする。
/// </summary>
/// <remarks>
/// 人がアラームクリアや位置リセットをする役はいないので、一度動かせなくなった AGV（充電切れなど）は、終わりまで通路を塞ぐ。初めて見た時刻と様子を覚えておき、報告に書く。
/// </remarks>
internal sealed class StallWatch
{
    /// <summary>固まったとみなす、1件も届かない時間（仮の時刻で）。</summary>
    private static readonly TimeSpan Limit = TimeSpan.FromHours(2);

    private readonly Dictionary<AgvSerialNumber, string> _stopped = [];
    private TimeSpan _progressAt;

    /// <summary>今の見立て。</summary>
    public StallResult Result { get; private set; } = new NotStalled();

    /// <summary>動かせなくなった AGV と、初めて見たときの様子（見た順）。</summary>
    public IReadOnlyList<string> StoppedAgvs => [.. _stopped.Values];

    /// <summary>最後に見たときの、すべての AGV の様子。</summary>
    public IReadOnlyList<string> LastAgvs { get; private set; } = [];

    /// <summary>搬送が届いた。</summary>
    /// <param name="simulated">流し始めてからの時間。</param>
    public void Delivered(TimeSpan simulated) => _progressAt = simulated;

    /// <summary>今の様子を見る。</summary>
    /// <param name="simulated">流し始めてからの時間。</param>
    /// <param name="remaining">まだ届いていない搬送の数。</param>
    public void Observe(TimeSpan simulated, int remaining, IReadOnlyList<AgvView> agvs)
    {
        ArgumentNullException.ThrowIfNull(agvs);
        foreach (var agv in agvs.Where(agv => agv.State is AgvState.EmergencyStopped or AgvState.Error))
        {
            _stopped.TryAdd(agv.Id, string.Create(CultureInfo.InvariantCulture, $"{agv.Id}（{simulated.TotalHours:F1}時間から{State(agv)}、{Place(agv)}、{Battery(agv)}）"));
        }

        if (remaining == 0)
        {
            _progressAt = simulated;
        }

        if (simulated - _progressAt < Limit)
        {
            return;
        }

        LastAgvs = [.. agvs.Select(agv => $"{agv.Id}：{State(agv)}、{Place(agv)}、{Battery(agv)}、{Waiting(agv)}")];
        var stopped = _stopped.Count == 0 ? "動かせなくなった AGV は、いません" : $"動かせなくなった AGV：{string.Join("、", StoppedAgvs)}";
        Result = new Stalled($"現場が固まりました。搬送が {Limit.TotalHours:F0}時間、1件も届いていません（残り {remaining}件）。{stopped}");
    }

    private static string State(AgvView agv) => agv.State switch
    {
        AgvState.Unregistered => "位置がわからない",
        AgvState.ResettingPosition => "位置リセット中",
        AgvState.Idle => "止まっている",
        AgvState.Moving => "走行中",
        AgvState.EmergencyStopped => "緊急停止中",
        AgvState.Error => "異常",
        _ => throw new InvalidOperationException($"想定していない AGV の状態です：{agv.State}"),
    };

    private static string Place(AgvView agv) => agv.Position is KnownAgvPosition known ? $"パネル {known.Panel}" : "パネルはわからない";

    private static string Battery(AgvView agv) => agv.Battery is BatteryReported reported ? $"充電残量 {reported.Percent}%" : "充電残量はわからない";

    private static string Waiting(AgvView agv) => agv.Waiting switch
    {
        NotWaiting => "待っていない",
        BlockedByOthers => "塞がれていて行けない",
        WaitingForTurn turn => $"パネル {turn.Panel} を {turn.Agv} が通るのを待っている",
        _ => throw new InvalidOperationException($"想定していない待ちです：{agv.Waiting}"),
    };
}
