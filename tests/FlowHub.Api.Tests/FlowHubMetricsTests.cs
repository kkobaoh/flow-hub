using System.Diagnostics.Metrics;
using FlowHub.Api.Observability;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Consumables.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.HostLink.Contracts;
using FlowHub.Map.Contracts;
using FlowHub.Traffic.Contracts;
using FlowHub.Works.Contracts;
using Microsoft.Extensions.Time.Testing;

namespace FlowHub.Api.Tests;

/// <summary>メトリクス（P2。.NET 標準の System.Diagnostics.Metrics で出す数）のテスト。</summary>
public sealed class FlowHubMetricsTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 21, 9, 0, 0, TimeSpan.Zero);

    private readonly List<TransportListing> _transports = [];
    private readonly List<AgvView> _agvs = [];
    private int _pendingReports;
    private readonly FlowHubMetrics _metrics;
    private readonly MeterListener _listener = new();
    private readonly List<(string Name, double Value, Dictionary<string, object?> Tags)> _measured = [];

    public FlowHubMetricsTests()
    {
        _metrics = new FlowHubMetrics(() => _transports, () => _agvs, () => _pendingReports);
        _listener.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter == _metrics.Meter)
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        _listener.SetMeasurementEventCallback<int>((i, v, tags, _) => Record(i, v, tags));
        _listener.SetMeasurementEventCallback<long>((i, v, tags, _) => Record(i, v, tags));
        _listener.SetMeasurementEventCallback<double>((i, v, tags, _) => Record(i, v, tags));
        _listener.Start();
    }

    public void Dispose()
    {
        _listener.Dispose();
        _metrics.Dispose();
    }

    private void Record(Instrument instrument, double value, ReadOnlySpan<KeyValuePair<string, object?>> tags) =>
        _measured.Add((instrument.Name, value, tags.ToArray().ToDictionary(t => t.Key, t => t.Value)));

    private List<(double Value, Dictionary<string, object?> Tags)> Observe(string name)
    {
        _measured.Clear();
        _listener.RecordObservableInstruments();
        return [.. _measured.Where(m => m.Name == name).Select(m => (m.Value, m.Tags))];
    }

    private static TransportListing Listing(int id, string requester, TransportProgress progress) =>
        new(new TransportId(id), requester, [], new SourceTransferPoint(new PanelId("S"), "station:S1"), new PanelId("D"), "device:D1", Now, progress);

    private static AgvView Agv(string id, AgvState state, AgvWaiting? waiting = null) =>
        new(new AgvSerialNumber(id), AgvPosition.Unknown, state, CarrierRaised: true, CumulativeDistanceMm: 0) { Waiting = waiting ?? AgvWaiting.None };

    [Fact]
    public void 割り当て待ちの搬送の件数を要求元ごとに出し一度出した要求元は0件でも出す()
    {
        _transports.AddRange([
            Listing(1, "consumables", new WaitingForAgv()),
            Listing(2, "consumables", new WaitingForAgv()),
            Listing(3, "works", new AssignedTo(new AgvSerialNumber("AG0001"), AssignedTransportStage.MovingToSource, Paused: false)),
            Listing(4, "works", new WaitingForAgv()),
        ]);

        Assert.Equal([("consumables", 2.0), ("works", 1.0)], Observe("flowhub.transports.waiting").Select(m => ((string)m.Tags["flowhub.requester"]!, m.Value)).Order());

        _transports.Clear();
        Assert.Equal([("consumables", 0.0), ("works", 0.0)], Observe("flowhub.transports.waiting").Select(m => ((string)m.Tags["flowhub.requester"]!, m.Value)).Order());
    }

    [Fact]
    public void AGVの台数を状態ごとに出し予約を待っているAGVを待ちの種類ごとに出す()
    {
        _agvs.AddRange([
            Agv("AG0001", AgvState.Idle),
            Agv("AG0002", AgvState.Moving, AgvWaiting.Blocked),
            Agv("AG0003", AgvState.Moving, AgvWaiting.For(new AgvSerialNumber("AG0002"), new PanelId("P1"))),
            Agv("AG0004", AgvState.Error),
        ]);

        var byState = Observe("flowhub.agvs").ToDictionary(m => (string)m.Tags["flowhub.agv.state"]!, m => m.Value);
        Assert.Equal(1, byState["idle"]);
        Assert.Equal(2, byState["moving"]);
        Assert.Equal(1, byState["error"]);
        Assert.Equal(0, byState["emergencyStopped"]); // いない状態も 0 台として出す
        Assert.Equal(Enum.GetValues<AgvState>().Length, byState.Count);

        var waiting = Observe("flowhub.agvs.waiting").ToDictionary(m => (string)m.Tags["flowhub.wait"]!, m => m.Value);
        Assert.Equal(new Dictionary<string, double> { ["blocked"] = 1, ["turn"] = 1 }, waiting);
    }

    [Fact]
    public void 上位へまだ届いていない報告の数を出す()
    {
        _pendingReports = 3;

        Assert.Equal([3.0], Observe("flowhub.host.reports.pending").Select(m => m.Value));
    }

    [Fact]
    public void 上位とつながないときは上位への報告の数を出さない()
    {
        using var metrics = new FlowHubMetrics(() => [], () => [], pendingHostReports: null);

        Assert.Contains("flowhub.agvs", InstrumentsOf(metrics));
        Assert.DoesNotContain("flowhub.host.reports.pending", InstrumentsOf(metrics));
    }

    [Fact]
    public void 頼まれてから割り当てまでの時間を要求元ごとに秒で記録する()
    {
        var meta = EventMetadata.CreateRoot("transport:1", new FakeTimeProvider(Now.AddSeconds(90)));

        _metrics.RecordAssigned(new TransportAssigned(meta, new TransportId(1), "works", new AgvSerialNumber("AG0001"), Now));

        var (name, value, tags) = Assert.Single(_measured);
        Assert.Equal(("flowhub.transport.assignment.duration", 90.0, "works"), (name, value, (string)tags["flowhub.requester"]!));
    }

    [Fact]
    public void 外との通信の失敗を相手の種類と通信の中身ごとに数える()
    {
        var meta = EventMetadata.CreateRoot("x", new FakeTimeProvider(Now));

        _metrics.RecordFailure(new ExternalCallFailed(meta, new StationPartner(new StationSerialNumber("ST0001")), ExternalCall.Shipment));
        _metrics.RecordFailure(new WorkTransferGrantFailed(meta, new TransportId(1), new WorkId("W-1"), "loader:LD0001", "時間切れ"));
        _metrics.RecordFailure(new ContainerTransferGrantFailed(meta, new TransportId(2), new ContainerId("C-1"), "device:FR0001", "時間切れ"));
        _metrics.RecordFailure(new ProcessingRequestFailed(meta, new DeviceSerialNumber("FR0001"), new WorkId("W-1"), ProcessingFailure.NoReply, "返事がない"));
        _metrics.RecordFailure(new ProcessingRequestFailed(meta, new DeviceSerialNumber("FR0001"), new WorkId("W-1"), ProcessingFailure.Refused, "断った")); // 業務の断りは、通信の失敗ではない
        _metrics.RecordFailure(new HostConnectionChanged(meta, Connected: false, "届かない"));
        _metrics.RecordFailure(new HostConnectionChanged(meta, Connected: true, "届いた")); // つながったのは、失敗ではない

        Assert.Equal(
            [("device", "processingRequest"), ("device", "transferPermission"), ("host", "report"), ("loader", "transferPermission"), ("station", "shipment")],
            _measured.Select(m => ((string)m.Tags["flowhub.partner"]!, (string)m.Tags["flowhub.call"]!)).Order());
        Assert.All(_measured, m => Assert.Equal(("flowhub.external_calls.failed", 1.0), (m.Name, m.Value)));
    }

    private static List<string> InstrumentsOf(FlowHubMetrics metrics)
    {
        List<string> names = [];
        using var listener = new MeterListener
        {
            InstrumentPublished = (instrument, _) =>
            {
                if (instrument.Meter == metrics.Meter)
                {
                    names.Add(instrument.Name);
                }
            },
        };
        listener.Start();
        return names;
    }
}

/// <summary>メトリクスを記録する購読（イベントを受けて、FlowHubMetrics に記録する）のテスト。</summary>
public sealed class MetricsSubscriptionsTests
{
    [Fact]
    public async Task 割り当てと外との通信の失敗のイベントを購読して記録する()
    {
        var events = new FlowHub.BuildingBlocks.InProcessEvents();
        using var metrics = new FlowHubMetrics(() => [], () => [], pendingHostReports: null);
        var recorded = new List<string>();
        using var listener = new MeterListener
        {
            InstrumentPublished = (instrument, l) =>
            {
                if (instrument.Meter == metrics.Meter)
                {
                    l.EnableMeasurementEvents(instrument);
                }
            },
        };
        listener.SetMeasurementEventCallback<double>((i, _, _, _) => recorded.Add(i.Name));
        listener.SetMeasurementEventCallback<long>((i, _, _, _) => recorded.Add(i.Name));
        listener.Start();

        ApiSubscriptions.RegisterMetrics(events.Subscriptions, metrics);

        Assert.Equal(
            [typeof(TransportAssigned), typeof(ExternalCallFailed), typeof(WorkTransferGrantFailed), typeof(ContainerTransferGrantFailed), typeof(ProcessingRequestFailed), typeof(HostConnectionChanged)],
            events.SubscribedEventTypes);
        var meta = EventMetadata.CreateRoot("x", new FakeTimeProvider(new DateTimeOffset(2026, 12, 21, 9, 0, 0, TimeSpan.Zero)));
        await events.PublishAsync(new TransportAssigned(meta, new TransportId(1), "works", new AgvSerialNumber("AG0001"), meta.OccurredAt), TestContext.Current.CancellationToken);
        await events.PublishAsync(new HostConnectionChanged(meta, Connected: false, "届かない"), TestContext.Current.CancellationToken);
        await events.FlushAsync(TestContext.Current.CancellationToken);
        Assert.Equal(["flowhub.transport.assignment.duration", "flowhub.external_calls.failed"], recorded);
    }
}
