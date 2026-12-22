using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using FlowHub.Consumables.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.HostLink.Contracts;
using FlowHub.Traffic.Contracts;
using FlowHub.Works.Contracts;

namespace FlowHub.Api.Observability;

/// <summary>
/// メトリクス（P2。2026-12-21）。.NET 標準の <see cref="System.Diagnostics.Metrics"/> で数を出す（外へ送る道具は、まだ決めない。
/// dotnet-counters や dotnet-monitor で、メーター <see cref="MeterName"/> を読む）。
/// 様子の数（割り当て待ち、AGV の状態、上位へためた報告）は、読まれたときに各コンテキストの読み口から数え、
/// 起きたことの数（割り当てまでの時間、外との通信の失敗）は、イベントを受けて記録する（各コンテキストの中は変えない）。
/// </summary>
/// <remarks>
/// 応答時間は、ASP.NET Core が標準で出す <c>http.server.request.duration</c>（メーター <c>Microsoft.AspNetCore.Hosting</c>）を使う
/// （AGV の通知も画面の操作も HTTP なので、窓口ごとに出る）。起きたことの数は、プロセスを起動してからの数（再起動で 0 に戻る）。
/// </remarks>
internal sealed class FlowHubMetrics : IDisposable
{
    /// <summary>メーターの名前（dotnet-counters の <c>--counters FlowHub</c> で読む）。</summary>
    public const string MeterName = "FlowHub";

    private readonly Histogram<double> _assignment;
    private readonly Counter<long> _failures;

    // 一度出した要求元（割り当て待ちが 0 件になっても、0 件として出し続ける）
    private readonly ConcurrentDictionary<string, bool> _requesters = new(StringComparer.Ordinal);

    /// <param name="transports">配車の搬送の一覧（割り当て待ちを数える）。</param>
    /// <param name="agvs">交通整理の AGV の様子。</param>
    /// <param name="pendingHostReports">上位へまだ届いていない報告の数。上位とつながないときは null（その数は出さない）。</param>
    public FlowHubMetrics(Func<IReadOnlyList<TransportListing>> transports, Func<IReadOnlyList<AgvView>> agvs, Func<int>? pendingHostReports)
    {
        ArgumentNullException.ThrowIfNull(transports);
        ArgumentNullException.ThrowIfNull(agvs);
        Meter = new Meter(MeterName);
        Meter.CreateObservableGauge("flowhub.transports.waiting", () => WaitingTransports(transports()), "{transport}", "割り当て待ちの搬送の件数（要求元ごと）");
        Meter.CreateObservableGauge("flowhub.agvs", () => AgvsByState(agvs()), "{agv}", "AGV の台数（状態ごと）");
        Meter.CreateObservableGauge("flowhub.agvs.waiting", () => WaitingAgvs(agvs()), "{agv}", "走る途中で予約（順番）を待っている AGV の台数（待ちの種類ごと）");
        if (pendingHostReports is not null)
        {
            Meter.CreateObservableGauge("flowhub.host.reports.pending", pendingHostReports, "{report}", "上位へまだ届いていない報告の数");
        }

        _assignment = Meter.CreateHistogram<double>("flowhub.transport.assignment.duration", "s", "搬送を頼まれてから AGV を割り当てるまでの時間（要求元ごと）");
        _failures = Meter.CreateCounter<long>("flowhub.external_calls.failed", "{call}", "外（装置、ステーション、ローダー、上位）との通信の失敗の数（相手の種類と通信の中身ごと）");
    }

    /// <summary>このメトリクスのメーター（テストが、ほかのメーターと分けて読むのに使う）。</summary>
    public Meter Meter { get; }

    /// <summary>割り当てまでの時間を記録する（付け替えで割り当て直したときも、はじめに頼まれた時刻から）。</summary>
    public void RecordAssigned(TransportAssigned assigned)
    {
        ArgumentNullException.ThrowIfNull(assigned);
        _assignment.Record((assigned.Metadata.OccurredAt - assigned.RequestedAt).TotalSeconds, new KeyValuePair<string, object?>("flowhub.requester", assigned.Requester));
    }

    public void RecordFailure(ExternalCallFailed failed)
    {
        ArgumentNullException.ThrowIfNull(failed);
        var partner = failed.Partner switch
        {
            DevicePartner => "device",
            StationPartner => "station",
            UpstreamPartner => "upstream",
            _ => throw new ArgumentOutOfRangeException(nameof(failed), failed.Partner, "知らない通信の相手です。"),
        };
        Fail(partner, CamelCase(failed.Call.ToString()));
    }

    public void RecordFailure(WorkTransferGrantFailed failed)
    {
        ArgumentNullException.ThrowIfNull(failed);
        Fail(PartnerKindOf(failed.Partner), "transferPermission");
    }

    public void RecordFailure(ContainerTransferGrantFailed failed)
    {
        ArgumentNullException.ThrowIfNull(failed);
        Fail(PartnerKindOf(failed.Partner), "transferPermission");
    }

    /// <summary>加工のリクエストは、返事がなかったときだけ数える（装置が断ったのと、ワークの記録がないのは、通信の失敗ではない）。</summary>
    public void RecordFailure(ProcessingRequestFailed failed)
    {
        ArgumentNullException.ThrowIfNull(failed);
        if (failed.Failure == ProcessingFailure.NoReply)
        {
            Fail("device", "processingRequest");
        }
    }

    /// <summary>上位へ報告が届かなくなったときに数える（届くようになったのは数えない）。</summary>
    public void RecordFailure(HostConnectionChanged changed)
    {
        ArgumentNullException.ThrowIfNull(changed);
        if (!changed.Connected)
        {
            Fail("host", "report");
        }
    }

    public void Dispose() => Meter.Dispose();

    private void Fail(string partner, string call) =>
        _failures.Add(1, new KeyValuePair<string, object?>("flowhub.partner", partner), new KeyValuePair<string, object?>("flowhub.call", call));

    /// <summary>受け渡しの相手の参照（<c>device:…</c> など）から、相手の種類。読めなければ unknown。</summary>
    private static string PartnerKindOf(string reference) =>
        TransferPartnerReference.TryParse(reference, out var partner)
            ? partner switch
            {
                DeviceTransferPartner => "device",
                StationTransferPartner => "station",
                LoaderTransferPartner => "loader",
                _ => throw new ArgumentOutOfRangeException(nameof(reference), reference, "知らない受け渡しの相手です。"),
            }
            : "unknown";

    private IEnumerable<Measurement<int>> WaitingTransports(IReadOnlyList<TransportListing> transports)
    {
        var waiting = transports.Where(t => t.Progress is WaitingForAgv).GroupBy(t => t.Requester, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        foreach (var requester in waiting.Keys)
        {
            _requesters.TryAdd(requester, true);
        }

        return _requesters.Keys.Select(r => new Measurement<int>(waiting.GetValueOrDefault(r), new KeyValuePair<string, object?>("flowhub.requester", r)));
    }

    private static IEnumerable<Measurement<int>> AgvsByState(IReadOnlyList<AgvView> agvs) =>
        Enum.GetValues<AgvState>().Select(state =>
            new Measurement<int>(agvs.Count(a => a.State == state), new KeyValuePair<string, object?>("flowhub.agv.state", CamelCase(state.ToString()))));

    private static IEnumerable<Measurement<int>> WaitingAgvs(IReadOnlyList<AgvView> agvs) =>
    [
        new(agvs.Count(a => a.Waiting is BlockedByOthers), new KeyValuePair<string, object?>("flowhub.wait", "blocked")),
        new(agvs.Count(a => a.Waiting is WaitingForTurn), new KeyValuePair<string, object?>("flowhub.wait", "turn")),
    ];

    private static string CamelCase(string name) => string.Concat(char.ToLowerInvariant(name[0]).ToString(), name[1..]);
}
