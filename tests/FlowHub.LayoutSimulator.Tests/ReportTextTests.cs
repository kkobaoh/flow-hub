using FlowHub.Map.Contracts;
using FlowHub.Traffic.Contracts;

namespace FlowHub.LayoutSimulator.Tests;

/// <summary>数えた結果を、コンソールに出す文にすることのテスト。</summary>
public sealed class ReportTextTests
{
    [Fact]
    public void 四種類の数字を決まった順の文にする()
    {
        var report = new RunReport(
            Measured: TimeSpan.FromHours(2),
            Delivered: 30,
            AverageWait: TimeSpan.FromSeconds(95),
            LongestWait: TimeSpan.FromSeconds(400),
            Canceled: 1,
            Reissued: 7,
            Interrupted: 0,
            Remaining: 3,
            DeviceStopped: new Dictionary<string, TimeSpan> { ["BB0001"] = TimeSpan.FromMinutes(6), ["AA0001"] = TimeSpan.FromMinutes(12) },
            AgvTime: new Dictionary<AgvSerialNumber, IReadOnlyDictionary<AgvActivity, TimeSpan>>
            {
                [new AgvSerialNumber("AG0001")] = new Dictionary<AgvActivity, TimeSpan>
                {
                    [AgvActivity.Carrying] = TimeSpan.FromMinutes(60),
                    [AgvActivity.Idle] = TimeSpan.FromMinutes(30),
                    [AgvActivity.WaitingForReservation] = TimeSpan.FromMinutes(30),
                },
            },
            PanelWaits: new Dictionary<PanelId, PanelWait>
            {
                [new PanelId("P1")] = new(2, TimeSpan.FromSeconds(30)),
                [new PanelId("P2")] = new(5, TimeSpan.FromSeconds(90)),
            },
            BlockedWait: new PanelWait(4, TimeSpan.FromSeconds(80)),
            WaitCycles: 4,
            Escapes: 3);

        Assert.Equal(
            [
                "数えた時間：120分",
                "搬送：届いた 30件（1時間あたり 15.0件）、必要時刻から届くまで 平均 95秒・最大 400秒",
                "届かなかった搬送：取りやめ 1件、中断のまま 0件、残った 3件（割り当て前の出し直し 7回）",
                "装置が止まった時間：AA0001 12.0分（10.0%）、BB0001 6.0分（5.0%）",
                "AG0001：運んでいる 50.0%、空で走っている 0.0%、待機 25.0%、予約待ち 25.0%、充電 0.0%、そのほか 0.0%",
                "予約待ち（時間の長い順）：P2 5回 90秒、P1 2回 30秒",
                "塞がれて計画が立たない待ち：4回 80秒",
                "待ちの輪：立て直し 4回、逃がした 3回",
            ],
            ReportText.Lines(report));
    }

    [Fact]
    public void ワークを流したらワークの数字の文を足す()
    {
        var report = new RunReport(
            TimeSpan.FromHours(2), 30, TimeSpan.FromSeconds(95), TimeSpan.FromSeconds(400), 0, 0, 0, 0,
            new Dictionary<string, TimeSpan>(),
            new Dictionary<AgvSerialNumber, IReadOnlyDictionary<AgvActivity, TimeSpan>>(),
            new Dictionary<PanelId, PanelWait>(),
            new PanelWait(0, TimeSpan.Zero), 0, 0)
        {
            WorksIncluded = true,
            ByKind = new Dictionary<TransportKind, TransportStats>
            {
                [TransportKind.Consumable] = new(20, TimeSpan.FromSeconds(80), TimeSpan.FromSeconds(300)),
                [TransportKind.Work] = new(10, TimeSpan.FromSeconds(125), TimeSpan.FromSeconds(400)),
            },
            WorksShipped = 4,
            AverageLeadTime = TimeSpan.FromMinutes(42.5),
            LongestLeadTime = TimeSpan.FromMinutes(61),
            FinishedWaits = 9,
            AverageFinishedWait = TimeSpan.FromSeconds(70),
            LongestFinishedWait = TimeSpan.FromSeconds(200),
            WorkDeviceIdle = new Dictionary<string, TimeSpan> { ["BB0001"] = TimeSpan.FromMinutes(30), ["AA0001"] = TimeSpan.FromMinutes(12) },
        };

        var lines = ReportText.Lines(report);

        Assert.Contains("搬送の内訳：消耗品 20件（平均 80秒・最大 300秒）、ワーク 10件（平均 125秒・最大 400秒）", lines);
        Assert.Contains("ワーク：出庫 4個（1時間あたり 2.0個）、入庫から出庫まで 平均 42.5分・最大 61.0分", lines);
        Assert.Contains("加工を終えてから運び出されるまで：9回、平均 70秒・最大 200秒", lines);
        Assert.Contains("装置がワークを待った時間：AA0001 12.0分（10.0%）、BB0001 30.0分（25.0%）", lines);
    }

    [Fact]
    public void 止まった装置も予約待ちもなければなしと書く()
    {
        var report = new RunReport(
            TimeSpan.FromHours(1), 0, TimeSpan.Zero, TimeSpan.Zero, 0, 0, 0, 0,
            new Dictionary<string, TimeSpan>(),
            new Dictionary<AgvSerialNumber, IReadOnlyDictionary<AgvActivity, TimeSpan>>(),
            new Dictionary<PanelId, PanelWait>(),
            new PanelWait(0, TimeSpan.Zero), 0, 0);

        var lines = ReportText.Lines(report);

        Assert.Contains("装置が止まった時間：なし", lines);
        Assert.Contains("予約待ち（時間の長い順）：なし", lines);
    }
}
