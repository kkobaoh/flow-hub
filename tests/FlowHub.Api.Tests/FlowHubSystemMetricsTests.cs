using System.Diagnostics.Metrics;

namespace FlowHub.Api.Tests;

/// <summary>組み立てがメトリクス（P2）をつなぐことのテスト。</summary>
public sealed class FlowHubSystemMetricsTests : FlowHubSystemTestBase
{
    [Fact]
    public async Task 起動するとメトリクスのメーターができ交通整理のAGVを状態ごとに数える()
    {
        var system = await StartAsync(); // 後始末は、テストの土台が行う
        var agvs = new List<int>();
        using var listener = new MeterListener
        {
            InstrumentPublished = (instrument, l) =>
            {
                if (instrument.Meter == system.Metrics.Meter && instrument.Name == "flowhub.agvs")
                {
                    l.EnableMeasurementEvents(instrument);
                }
            },
        };
        listener.SetMeasurementEventCallback<int>((_, value, _, _) => agvs.Add(value));
        listener.Start();

        listener.RecordObservableInstruments();

        Assert.Equal(Enum.GetValues<FlowHub.Traffic.Contracts.AgvState>().Length, agvs.Count); // 状態ごとに1つずつ（いない状態も 0 台として）
        Assert.Equal(system.Traffic.ListAgvs().Count, agvs.Sum());
    }
}
