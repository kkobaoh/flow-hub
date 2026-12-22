using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.HostLink.Contracts;
using FlowHub.HostLink.Domain;
using FlowHub.Map.Contracts;
using FlowHub.Traffic.Contracts;
using FlowHub.Works.Contracts;

namespace FlowHub.HostLink.Tests;

/// <summary>
/// 上位との連携の窓口（ワークのコネクテッド）の先回りと、時間の実績（docs/domain/host-link.md「コネクテッドの中身」の「先回り」「見える化」）。
/// ワークの管理は本物（DB に残さない）、配車（搬送と、寄せておく頼み）と上位は代わり。加工は、どれも 10 分。寄せる AGV が動く時間は 60 秒。
/// </summary>
public class HostWorkLinkPrepositionTests
{
    private static readonly LoaderSerialNumber Ld1 = HostLinkSite.Ld1;
    private static readonly DeviceSerialNumber Fr1 = HostLinkSite.Fr1;
    private static readonly AgvSerialNumber Agv1 = new("AG0001");
    private static readonly TimeSpan Processing = TimeSpan.FromMinutes(10);
    private static readonly WorkId W4 = new("W-4");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static Task<HostLinkSite> ConnectedAsync() => HostLinkSite.CreateAsync(Token, mode: HostLinkMode.Connected);

    private static IReadOnlyList<HostPrepositionChanged> Changes(HostLinkSite site) => [.. site.Bus.Published.OfType<HostPrepositionChanged>()];

    private static IReadOnlyList<HostPrepositionStep> StepsOf(HostLinkSite site, WorkId work) => [.. Changes(site).Where(c => c.Work == work).Select(c => c.Step)];

    /// <summary>時刻を、見直す間隔（10 秒）ずつ進める（タイマーの処理を、そのつど終わらせる）。</summary>
    private static async Task AdvanceAsync(HostLinkSite site, TimeSpan time)
    {
        for (var left = time; left > TimeSpan.Zero; left -= TimeSpan.FromSeconds(10))
        {
            site.Time.Advance(left < TimeSpan.FromSeconds(10) ? left : TimeSpan.FromSeconds(10));
            await site.SettleAsync(Token);
        }
    }

    /// <summary>装置が受け入れできると知らせ、上位の頼みで、ローダーから装置 FR0001 へ運んで降ろす（加工の始まり）。</summary>
    private static async Task UnloadAtFr1Async(HostLinkSite site, WorkId work)
    {
        await site.Link.ReportDeviceAcceptingAsync(Fr1, Token);
        var answer = await site.Link.RequestTransportAsync(
            new HostWorkTransportRequest(new HostCommandId($"IN-{work.Value}"), work, WorkAcceptor.Device(Fr1)) { Source = HostRequestedSource.At(WorkAcceptor.Loader(Ld1)) }, Token);
        Assert.Equal(new HostRequestAccepted(HostWaitingReason.NotWaiting), answer);
        var transport = site.Dispatching.Orders[^1].Id;
        await site.TransferAsync(transport, work, "loader:LD0001", TransferSide.Load, Token);
        await site.TransferAsync(transport, work, "device:FR0001", TransferSide.Unload, Token);
        await site.PublishAsync(new TransportCompleted(site.Metadata(transport), transport, HostLinkTransports.WorkRequester), Token);
    }

    /// <summary>上位が、装置 FR0001 からローダーへ運ぶよう頼む。</summary>
    private static Task<HostRequestAnswer> RequestPickupAsync(HostLinkSite site, WorkId work) =>
        site.Link.RequestTransportAsync(new HostWorkTransportRequest(new HostCommandId($"OUT-{work.Value}"), work, WorkAcceptor.Loader(Ld1)), Token);

    /// <summary>上位の頼みで、装置 FR0001 から積んで、ローダーへ降ろす。</summary>
    private static async Task PickUpAsync(HostLinkSite site, WorkId work)
    {
        Assert.Equal(new HostRequestAccepted(HostWaitingReason.NotWaiting), await RequestPickupAsync(site, work));
        var transport = site.Dispatching.Orders[^1].Id;
        await site.TransferAsync(transport, work, "device:FR0001", TransferSide.Load, Token);
        await site.TransferAsync(transport, work, "loader:LD0001", TransferSide.Unload, Token);
        await site.PublishAsync(new TransportCompleted(site.Metadata(transport), transport, HostLinkTransports.WorkRequester), Token);
    }

    /// <summary>加工を1回（10 分）：降ろす、加工が終わったと知らせる、2 分待たせてから積む。</summary>
    private static async Task ProcessOnceAsync(HostLinkSite site, WorkId work)
    {
        await UnloadAtFr1Async(site, work);
        await AdvanceAsync(site, Processing);
        Assert.Equal(HostSignalResult.Recorded, await site.Link.ReportProcessingFinishedAsync(Fr1, work, Token));
        await AdvanceAsync(site, TimeSpan.FromMinutes(2));
        await PickUpAsync(site, work);
    }

    /// <summary>
    /// 実績を3回ためてから、4個めを降ろす（加工の始まり）。終わる見込みの時刻を返す。
    /// 実績をためるあいだの寄せ（見積もれないので、「加工が終わった」の知らせで寄せる）は、数えない。
    /// </summary>
    private static async Task<DateTimeOffset> StartFourthAsync(HostLinkSite site)
    {
        foreach (var work in new[] { "W-1", "W-2", "W-3" })
        {
            await ProcessOnceAsync(site, new WorkId(work));
        }

        site.Approaches.Forget();
        await UnloadAtFr1Async(site, W4);
        return site.Time.GetUtcNow() + Processing;
    }

    private static HostDeviceTiming TimingOf(HostLinkSite site, DeviceSerialNumber device) => site.Link.TimingWatch().Devices.Single(d => d.Device == device);

    [Fact]
    public async Task 実績が3回に足りないあいだは見積もらず加工が終わった知らせをきっかけに寄せる()
    {
        using var site = await ConnectedAsync();
        var w3 = new WorkId("W-3");

        await ProcessOnceAsync(site, new WorkId("W-1"));
        await ProcessOnceAsync(site, new WorkId("W-2"));
        site.Approaches.Forget();
        await UnloadAtFr1Async(site, w3);
        await AdvanceAsync(site, Processing);

        // 加工中は、見積もれないので、寄せない
        Assert.Equal(0, site.Approaches.Estimates);
        Assert.Empty(site.Approaches.Requests);
        Assert.Equal(HostFinishForecast.None, TimingOf(site, Fr1).Forecast);
        Assert.Equal([HostPrepositionStep.NotPlanned], StepsOf(site, w3));
        Assert.Contains("2 回", Changes(site)[^1].Detail, StringComparison.Ordinal);
        Assert.Equal([Processing, Processing], site.Processes.Runs[Fr1].Select(r => r.Duration)); // 実績は、残してある

        // 「加工が終わった」が来たら、その場で寄せる（積む頼みは、まだない）
        var finishedAt = site.Time.GetUtcNow();
        await site.Link.ReportProcessingFinishedAsync(Fr1, w3, Token);
        await site.SettleAsync(Token);

        var (approach, order) = Assert.Single(site.Approaches.Requests);
        Assert.Equal(new ApproachOrder(HostLinkTransports.WorkRequester, new PanelId("P1"), new CarrierTypeId("frame-carrier")), order);
        Assert.Equal([new HostPrepositionedAgv(Fr1, Agv1, w3, HostPrepositionBasis.Finished(finishedAt))], site.Link.TimingWatch().Prepositions);
        Assert.Equal([HostPrepositionStep.NotPlanned, HostPrepositionStep.Planned, HostPrepositionStep.Approaching], StepsOf(site, w3));
        Assert.Contains(Changes(site), c => c.Work == w3 && c.Step == HostPrepositionStep.Planned && c.Detail.Contains("加工が終わった", StringComparison.Ordinal));

        // 加工が終わった時刻から 5 分過ぎても、積む頼みが来なければ、やめる
        await AdvanceAsync(site, TimeSpan.FromSeconds(290));
        Assert.Empty(site.Approaches.Canceled);
        await AdvanceAsync(site, TimeSpan.FromSeconds(10));
        Assert.Equal([approach], site.Approaches.Canceled);
        Assert.Empty(site.Link.TimingWatch().Prepositions);
        Assert.Contains("GaveUp", Changes(site)[^1].Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 加工が終わったを送らない装置では実績がたまらないので何回運んでも先回りしない()
    {
        using var site = await ConnectedAsync();

        // FR0001 は「受け入れできる」だけを送る装置：降ろして、10 分たってから積む（積む頼みは、待たせない）を、4 回くり返す
        for (var i = 1; i <= 4; i++)
        {
            var work = new WorkId($"W-{i}");
            await UnloadAtFr1Async(site, work);
            await AdvanceAsync(site, Processing);
            await PickUpAsync(site, work);
        }

        var last = new WorkId("W-5");
        await UnloadAtFr1Async(site, last);
        await AdvanceAsync(site, Processing + TimeSpan.FromMinutes(10));

        // 加工の終わりを知らないので、加工の時間の実績はたまらず、見積もりでも、「加工が終わった」の知らせでも、寄せない
        Assert.Empty(site.Approaches.Requests);
        Assert.Equal(0, site.Approaches.Estimates);
        Assert.Empty(site.Processes.Runs);
        Assert.Empty(site.Link.TimingWatch().Prepositions);
        Assert.All(site.Link.TimingWatch().Devices, d => Assert.IsType<HostFinishNotForecast>(d.Forecast));
    }

    [Fact]
    public async Task 加工が終わった知らせで寄せたAGVは積む頼みが来たら役目を終える()
    {
        using var site = await ConnectedAsync();
        var w1 = new WorkId("W-1");
        await UnloadAtFr1Async(site, w1);
        await AdvanceAsync(site, Processing);
        await site.Link.ReportProcessingFinishedAsync(Fr1, w1, Token);
        await site.SettleAsync(Token);
        var (approach, _) = Assert.Single(site.Approaches.Requests);

        await RequestPickupAsync(site, w1);
        await site.SettleAsync(Token);

        Assert.Equal([approach], site.Approaches.Canceled);
        Assert.Contains("Served", Changes(site)[^1].Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 加工が終わったときその装置から積む頼みがもうあれば寄せない()
    {
        using var site = await HostLinkSite.CreateConnectedAsync(Token, Fr1); // FR0001 は、「加工が終わった」も送る装置（積む頼みは、加工が終わるまで待つ）
        var w1 = new WorkId("W-1");
        await UnloadAtFr1Async(site, w1);
        Assert.Equal(new HostRequestAccepted(HostWaitingReason.SourceNotFinished), await RequestPickupAsync(site, w1)); // 加工が終わる前に、上位が積む頼みを出した
        await AdvanceAsync(site, Processing);

        await site.Link.ReportProcessingFinishedAsync(Fr1, w1, Token);
        await site.SettleAsync(Token);
        await AdvanceAsync(site, TimeSpan.FromMinutes(1));

        Assert.Empty(site.Approaches.Requests);
        Assert.Equal(0, site.Approaches.Estimates);
        Assert.Contains(Changes(site), c => c.Work == w1 && c.Step == HostPrepositionStep.NotPlanned && c.Detail.Contains("積む頼み", StringComparison.Ordinal));
    }

    [Fact]
    public async Task 加工が終わった知らせで寄せるとき空いているAGVがなければやめる時刻までは見直し空いたら寄せる()
    {
        using var site = await ConnectedAsync();
        site.Approaches.Estimate = new ApproachUnavailable(ApproachRefusal.NoFreeAgv);
        var w1 = new WorkId("W-1");
        await UnloadAtFr1Async(site, w1);
        await AdvanceAsync(site, Processing);
        await site.Link.ReportProcessingFinishedAsync(Fr1, w1, Token);

        await AdvanceAsync(site, TimeSpan.FromSeconds(280));
        Assert.Empty(site.Approaches.Requests);
        Assert.True(site.Approaches.Estimates > 25, $"見直した回数：{site.Approaches.Estimates}"); // 10 秒ごとに見直す
        Assert.Equal([HostPrepositionStep.NotPlanned, HostPrepositionStep.Planned, HostPrepositionStep.Waiting], StepsOf(site, w1));

        site.Approaches.Estimate = new ApproachTravelTime(TimeSpan.FromSeconds(60)); // AGV が空いた
        await AdvanceAsync(site, TimeSpan.FromSeconds(10));

        Assert.Single(site.Approaches.Requests);
    }

    [Fact]
    public async Task 加工が終わった知らせで寄せるときやめる時刻までに寄せられなければ寄せない()
    {
        using var site = await ConnectedAsync();
        site.Approaches.Estimate = new ApproachUnavailable(ApproachRefusal.NoFreeAgv);
        var w1 = new WorkId("W-1");
        await UnloadAtFr1Async(site, w1);
        await AdvanceAsync(site, Processing);
        await site.Link.ReportProcessingFinishedAsync(Fr1, w1, Token);

        await AdvanceAsync(site, TimeSpan.FromMinutes(5)); // 加工が終わった時刻から、ちょうど 5 分
        site.Approaches.Estimate = new ApproachTravelTime(TimeSpan.FromSeconds(60));
        await AdvanceAsync(site, TimeSpan.FromMinutes(1));

        Assert.Empty(site.Approaches.Requests);
        Assert.Contains("GiveUpTimePassed", Changes(site)[^1].Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 運転が停止のあいだに加工が終わっても寄せずスタートしてもやり直さない()
    {
        using var site = await ConnectedAsync();
        var w1 = new WorkId("W-1");
        await UnloadAtFr1Async(site, w1);
        await AdvanceAsync(site, Processing);

        site.Dispatching.IsRunning = false;
        await site.Link.NoticeStoppedOnScreenAsync(wasRunning: true, Token);
        await site.Link.ReportProcessingFinishedAsync(Fr1, w1, Token);
        await site.SettleAsync(Token);
        site.Dispatching.IsRunning = true;
        await site.PublishAsync(new OperationStarted(site.Metadata(new TransportId(99))), Token);
        await AdvanceAsync(site, TimeSpan.FromSeconds(30));

        Assert.Empty(site.Approaches.Requests);
        Assert.Contains(Changes(site), c => c.Work == w1 && c.Step == HostPrepositionStep.NotPlanned && c.Detail.Contains("停止", StringComparison.Ordinal));
    }

    [Fact]
    public async Task 運転の停止でやめた先回りは加工が終わってもやり直さない()
    {
        using var site = await ConnectedAsync();
        await StartFourthAsync(site);
        await AdvanceAsync(site, TimeSpan.FromSeconds(540));
        Assert.Single(site.Approaches.Requests);

        site.Dispatching.IsRunning = false;
        await site.Link.NoticeStoppedOnScreenAsync(wasRunning: true, Token);
        await site.SettleAsync(Token);
        site.Dispatching.IsRunning = true;
        await site.PublishAsync(new OperationStarted(site.Metadata(new TransportId(99))), Token);
        await site.Link.ReportProcessingFinishedAsync(Fr1, W4, Token);
        await AdvanceAsync(site, TimeSpan.FromSeconds(30));

        Assert.Single(site.Approaches.Requests);
        Assert.Contains("やり直しません", Changes(site)[^1].Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 見込みの時刻までに寄せられずにやめた加工も加工が終わった知らせが来たら寄せる()
    {
        using var site = await ConnectedAsync();
        site.Approaches.Estimate = new ApproachUnavailable(ApproachRefusal.NoFreeAgv);
        await StartFourthAsync(site);
        await AdvanceAsync(site, Processing + TimeSpan.FromMinutes(1)); // 見込みの時刻を過ぎた（寄せられなかった）
        Assert.Empty(site.Approaches.Requests);

        site.Approaches.Estimate = new ApproachTravelTime(TimeSpan.FromSeconds(60));
        await site.Link.ReportProcessingFinishedAsync(Fr1, W4, Token); // 見込みより遅く終わった
        await site.SettleAsync(Token);

        Assert.Single(site.Approaches.Requests);
    }

    [Fact]
    public async Task 実績が3回たまったら4回めの加工の終わる見込みの前にAGVを寄せ積む頼みが来たら役目を終える()
    {
        using var site = await ConnectedAsync();
        var expected = await StartFourthAsync(site);

        // 見込みは、降ろし終えた時刻 ＋ 直近の実績の真ん中の値（10 分）
        Assert.Equal(HostFinishForecast.Expected(W4, expected), TimingOf(site, Fr1).Forecast);
        Assert.Empty(site.Link.TimingWatch().Prepositions);

        // AGV が動く時間（60 秒）ぶん前までは、寄せない
        await AdvanceAsync(site, TimeSpan.FromSeconds(530));
        Assert.Empty(site.Approaches.Requests);

        await AdvanceAsync(site, TimeSpan.FromSeconds(10));
        var (approach, order) = Assert.Single(site.Approaches.Requests);
        Assert.Equal(new ApproachOrder(HostLinkTransports.WorkRequester, new PanelId("P1"), new CarrierTypeId("frame-carrier")), order); // 装置の受け渡しパネルの近くへ、出す形を運べる AGV を
        Assert.Equal([new HostPrepositionedAgv(Fr1, Agv1, W4, HostPrepositionBasis.Forecast(expected))], site.Link.TimingWatch().Prepositions);
        Assert.Equal([HostPrepositionStep.Planned, HostPrepositionStep.Approaching], StepsOf(site, W4));
        Assert.Empty(site.Dispatching.Orders.Skip(7)); // 先回りでは、搬送を頼まない（積み込みは、上位の頼みが来てから）

        // 加工が終わっても、頼みが来るまでは、寄せたまま
        await AdvanceAsync(site, TimeSpan.FromSeconds(60));
        await site.Link.ReportProcessingFinishedAsync(Fr1, W4, Token);
        await site.SettleAsync(Token);
        Assert.Empty(site.Approaches.Canceled);
        Assert.Equal(HostFinishForecast.None, TimingOf(site, Fr1).Forecast);

        // 積む頼みが来たら、ふつうに配車へ頼み、先回りは役目を終える（配車の寄せておく頼みを取りやめる。割り当ては、配車がふつうに選ぶ）
        await RequestPickupAsync(site, W4);
        await site.SettleAsync(Token);
        Assert.Equal(8, site.Dispatching.Orders.Count);
        Assert.Equal([approach], site.Approaches.Canceled);
        Assert.Empty(site.Link.TimingWatch().Prepositions);
        Assert.Equal(HostPrepositionStep.Ended, StepsOf(site, W4)[^1]);
        Assert.Contains("Served", Changes(site)[^1].Detail, StringComparison.Ordinal);

        // そのあと、時刻が進んでも、寄せ直さない
        await AdvanceAsync(site, TimeSpan.FromMinutes(10));
        Assert.Single(site.Approaches.Requests);
    }

    [Fact]
    public async Task 見込みの時刻を5分過ぎても積む頼みが来なければ先回りをやめる()
    {
        using var site = await ConnectedAsync();
        await StartFourthAsync(site);
        await AdvanceAsync(site, TimeSpan.FromSeconds(540));
        var (approach, _) = Assert.Single(site.Approaches.Requests);

        await AdvanceAsync(site, TimeSpan.FromSeconds(60 + 290)); // 見込みの時刻の 4 分 50 秒あと
        Assert.Empty(site.Approaches.Canceled);

        await AdvanceAsync(site, TimeSpan.FromSeconds(10)); // ちょうど 5 分

        Assert.Equal([approach], site.Approaches.Canceled);
        Assert.Empty(site.Link.TimingWatch().Prepositions);
        Assert.Contains("GaveUp", Changes(site)[^1].Detail, StringComparison.Ordinal);
        await AdvanceAsync(site, TimeSpan.FromMinutes(10));
        Assert.Single(site.Approaches.Requests); // やめたあとは、寄せ直さない
    }

    [Fact]
    public async Task その装置から積む頼みがもうあれば寄せない()
    {
        using var site = await ConnectedAsync();
        await StartFourthAsync(site);

        // 加工が終わる前に、上位が積む頼みを出した（終わるまで待たせる）
        Assert.Equal(new HostRequestAccepted(HostWaitingReason.SourceNotFinished), await RequestPickupAsync(site, W4));
        await AdvanceAsync(site, Processing);

        Assert.Empty(site.Approaches.Requests);
        Assert.Equal([HostPrepositionStep.Planned, HostPrepositionStep.Ended], StepsOf(site, W4));
    }

    [Fact]
    public async Task もう積み終えた頼みはその装置から積む頼みに数えず次の加工には先回りする()
    {
        using var site = await ConnectedAsync();
        await StartFourthAsync(site);
        await AdvanceAsync(site, Processing);
        await site.Link.ReportProcessingFinishedAsync(Fr1, W4, Token);
        Assert.Single(site.Approaches.Requests);

        // 4個めを積み終えた（ローダーへ運んでいる途中。頼みは、まだ終わっていない）
        await RequestPickupAsync(site, W4);
        await site.TransferAsync(site.Dispatching.Orders[^1].Id, W4, "device:FR0001", TransferSide.Load, Token);

        // 5個めを降ろした：前の頼みは、もう装置から積み終えているので、先回りする
        var w5 = new WorkId("W-5");
        await UnloadAtFr1Async(site, w5);
        await AdvanceAsync(site, TimeSpan.FromSeconds(540));

        Assert.Equal([HostPrepositionStep.Planned, HostPrepositionStep.Approaching], StepsOf(site, w5));
        Assert.Equal(2, site.Approaches.Requests.Count);
    }

    [Fact]
    public async Task 寄せられるAGVがいなければ見込みの時刻までは見直し空いたら寄せる()
    {
        using var site = await ConnectedAsync();
        site.Approaches.Estimate = new ApproachUnavailable(ApproachRefusal.NoFreeAgv);
        await StartFourthAsync(site);

        await AdvanceAsync(site, TimeSpan.FromSeconds(570));
        Assert.Empty(site.Approaches.Requests);
        Assert.True(site.Approaches.Estimates > 50, $"見直した回数：{site.Approaches.Estimates}"); // 10 秒ごとに見直す
        Assert.Equal([HostPrepositionStep.Planned, HostPrepositionStep.Waiting], StepsOf(site, W4)); // 待つわけは、待ちはじめに1回だけ残す

        site.Approaches.Estimate = new ApproachTravelTime(TimeSpan.FromSeconds(60)); // AGV が空いた
        await AdvanceAsync(site, TimeSpan.FromSeconds(10));

        Assert.Single(site.Approaches.Requests); // 動く時間が足りなくても、見込みの時刻までは寄せる
    }

    [Fact]
    public async Task 見込みの時刻までに寄せられなければ先回りしない()
    {
        using var site = await ConnectedAsync();
        site.Approaches.Estimate = new ApproachUnavailable(ApproachRefusal.NoFreeAgv);
        await StartFourthAsync(site);

        await AdvanceAsync(site, Processing);
        site.Approaches.Estimate = new ApproachTravelTime(TimeSpan.FromSeconds(60));
        await AdvanceAsync(site, TimeSpan.FromMinutes(1));

        Assert.Empty(site.Approaches.Requests);
        Assert.Contains("ExpectedTimePassed", Changes(site)[^1].Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 見積もりでは寄せられたのに頼んだら寄せられなかったときも見直す()
    {
        using var site = await ConnectedAsync();
        site.Approaches.Refusals.Add(ApproachRefusal.NoFreeAgv);
        await StartFourthAsync(site);

        await AdvanceAsync(site, TimeSpan.FromSeconds(560));
        Assert.Empty(site.Approaches.Requests);
        site.Approaches.Refusals.Clear();
        await AdvanceAsync(site, TimeSpan.FromSeconds(10));

        Assert.Single(site.Approaches.Requests);
    }

    [Theory]
    [InlineData(ApproachEndReason.TakenByTransport)]
    [InlineData(ApproachEndReason.Charging)]
    [InlineData(ApproachEndReason.AgvUnavailable)]
    public async Task 寄せたAGVを配車が使えなくなったら見込みの時刻までは寄せ直す(ApproachEndReason reason)
    {
        using var site = await ConnectedAsync();
        var expected = await StartFourthAsync(site);
        await AdvanceAsync(site, TimeSpan.FromSeconds(540));
        var (first, _) = Assert.Single(site.Approaches.Requests);
        site.Approaches.Agv = new AgvSerialNumber("AG0002");

        var ended = new ApproachEnded(site.Metadata(new TransportId(99)), first, HostLinkTransports.WorkRequester, Agv1, reason);
        await site.PublishAsync(ended, Token);
        await site.PublishAsync(ended, Token); // 同じ知らせが2回届いても、1回ぶん

        Assert.Equal(2, site.Approaches.Requests.Count);
        Assert.Empty(site.Approaches.Canceled); // 終わった寄せは、取りやめない
        Assert.Equal([new HostPrepositionedAgv(Fr1, new AgvSerialNumber("AG0002"), W4, HostPrepositionBasis.Forecast(expected))], site.Link.TimingWatch().Prepositions);
    }

    [Fact]
    public async Task 寄せたAGVがどかされたら寄せ直さない()
    {
        using var site = await ConnectedAsync();
        await StartFourthAsync(site);
        await AdvanceAsync(site, TimeSpan.FromSeconds(540));
        var (approach, _) = Assert.Single(site.Approaches.Requests);

        await site.PublishAsync(new ApproachEnded(site.Metadata(new TransportId(99)), approach, HostLinkTransports.WorkRequester, Agv1, ApproachEndReason.Displaced), Token);
        await AdvanceAsync(site, TimeSpan.FromSeconds(30));

        Assert.Single(site.Approaches.Requests);
        Assert.Empty(site.Approaches.Canceled);
        Assert.Empty(site.Link.TimingWatch().Prepositions);
    }

    [Fact]
    public async Task 運転を停止にしたら先回りをやめスタートしてもやり直さない()
    {
        using var site = await ConnectedAsync();
        await StartFourthAsync(site);
        await AdvanceAsync(site, TimeSpan.FromSeconds(540));
        var (approach, _) = Assert.Single(site.Approaches.Requests);

        site.Dispatching.IsRunning = false;
        await site.Link.NoticeStoppedOnScreenAsync(wasRunning: true, Token);
        await site.SettleAsync(Token);
        Assert.Equal([approach], site.Approaches.Canceled);
        Assert.Empty(site.Link.TimingWatch().Prepositions);

        site.Dispatching.IsRunning = true;
        await site.PublishAsync(new OperationStarted(site.Metadata(new TransportId(99))), Token);
        await AdvanceAsync(site, TimeSpan.FromSeconds(30));

        Assert.Single(site.Approaches.Requests);
    }

    [Fact]
    public async Task 見込みより早く加工が終わってまだ寄せていなかったらその場で寄せ終わった時刻から5分でやめる()
    {
        using var site = await ConnectedAsync();
        await StartFourthAsync(site);

        await AdvanceAsync(site, TimeSpan.FromMinutes(5));
        Assert.Empty(site.Approaches.Requests);
        var finishedAt = site.Time.GetUtcNow();
        await site.Link.ReportProcessingFinishedAsync(Fr1, W4, Token); // 見込みより早い
        await site.SettleAsync(Token);

        var (approach, _) = Assert.Single(site.Approaches.Requests);
        Assert.Equal([new HostPrepositionedAgv(Fr1, Agv1, W4, HostPrepositionBasis.Finished(finishedAt))], site.Link.TimingWatch().Prepositions);
        Assert.Equal([HostPrepositionStep.Planned, HostPrepositionStep.Planned, HostPrepositionStep.Approaching], StepsOf(site, W4));
        Assert.Equal(TimeSpan.FromMinutes(5), site.Processes.Runs[Fr1][^1].Duration); // 早く終わった加工も、実績に数える

        // やめるのは、見込みの時刻からではなく、加工が終わった時刻から 5 分
        await AdvanceAsync(site, TimeSpan.FromSeconds(290));
        Assert.Empty(site.Approaches.Canceled);
        await AdvanceAsync(site, TimeSpan.FromSeconds(10));
        Assert.Equal([approach], site.Approaches.Canceled);
        Assert.Contains("GaveUp", Changes(site)[^1].Detail, StringComparison.Ordinal);
        await AdvanceAsync(site, TimeSpan.FromMinutes(10));
        Assert.Single(site.Approaches.Requests); // やめたあとは、寄せ直さない
    }

    [Fact]
    public async Task もう寄せたあとで見込みより早く加工が終わったら終わった時刻から5分でやめる()
    {
        using var site = await ConnectedAsync();
        await StartFourthAsync(site);
        await AdvanceAsync(site, TimeSpan.FromSeconds(540));
        var (approach, _) = Assert.Single(site.Approaches.Requests);

        var finishedAt = site.Time.GetUtcNow();
        await site.Link.ReportProcessingFinishedAsync(Fr1, W4, Token); // 見込みより 60 秒早い。もう寄せている
        await site.SettleAsync(Token);

        // 寄せた AGV は、そのまま（寄せ直さない）。先回りのもとは、「加工が終わった」の知らせに替わる
        Assert.Single(site.Approaches.Requests);
        Assert.Empty(site.Approaches.Canceled);
        Assert.Equal([new HostPrepositionedAgv(Fr1, Agv1, W4, HostPrepositionBasis.Finished(finishedAt))], site.Link.TimingWatch().Prepositions);

        // やめるのは、見込みの時刻からではなく、加工が終わった時刻から 5 分（ちょうどで、やめる）
        await AdvanceAsync(site, TimeSpan.FromSeconds(290));
        Assert.Empty(site.Approaches.Canceled);
        await AdvanceAsync(site, TimeSpan.FromSeconds(10));
        Assert.Equal([approach], site.Approaches.Canceled);
        Assert.Contains("GaveUp", Changes(site)[^1].Detail, StringComparison.Ordinal);
        Assert.Contains("加工が終わった時刻", Changes(site)[^1].Detail, StringComparison.Ordinal);
        await AdvanceAsync(site, TimeSpan.FromMinutes(10));
        Assert.Single(site.Approaches.Requests); // やめたあとは、寄せ直さない
    }

    [Fact]
    public async Task 見込みより遅く加工が終わったら終わった時刻から数え直してやめる時刻が延びる()
    {
        using var site = await ConnectedAsync();
        await StartFourthAsync(site);
        await AdvanceAsync(site, TimeSpan.FromSeconds(540));
        var (approach, _) = Assert.Single(site.Approaches.Requests);

        // 見込みの時刻を 3 分過ぎて（見込み ＋ 5 分より前に）、「加工が終わった」が来た
        await AdvanceAsync(site, TimeSpan.FromSeconds(60 + 180));
        Assert.Empty(site.Approaches.Canceled);
        await site.Link.ReportProcessingFinishedAsync(Fr1, W4, Token);
        await site.SettleAsync(Token);

        // 見込みの時刻 ＋ 5 分を過ぎても、やめない（終わった時刻から数え直す）
        await AdvanceAsync(site, TimeSpan.FromSeconds(290));
        Assert.Empty(site.Approaches.Canceled);
        Assert.Single(site.Link.TimingWatch().Prepositions);

        // 終わった時刻 ＋ 5 分ちょうどで、やめる
        await AdvanceAsync(site, TimeSpan.FromSeconds(10));
        Assert.Equal([approach], site.Approaches.Canceled);
        Assert.Single(site.Approaches.Requests);
    }

    [Fact]
    public async Task 加工が終わったが来ないあいだは見込みの時刻から5分でやめる()
    {
        using var site = await ConnectedAsync();
        await StartFourthAsync(site);
        await AdvanceAsync(site, TimeSpan.FromSeconds(540));
        var (approach, _) = Assert.Single(site.Approaches.Requests);

        await AdvanceAsync(site, TimeSpan.FromSeconds(60 + 290));
        Assert.Empty(site.Approaches.Canceled);
        await AdvanceAsync(site, TimeSpan.FromSeconds(10));

        Assert.Equal([approach], site.Approaches.Canceled);
        Assert.Contains("見込みの時刻", Changes(site)[^1].Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 加工中のワークを人が取り除いたら先回りをやめ実績にも数えない()
    {
        using var site = await ConnectedAsync();
        await StartFourthAsync(site);
        await AdvanceAsync(site, TimeSpan.FromSeconds(540));
        var (approach, _) = Assert.Single(site.Approaches.Requests);

        Assert.Equal(WorkChangeResult.Saved, await site.Ledger.RemoveAsync(W4, Token));
        await site.SettleAsync(Token);

        Assert.Equal([approach], site.Approaches.Canceled);
        Assert.Equal(HostFinishForecast.None, TimingOf(site, Fr1).Forecast);
        Assert.Equal(3, site.Processes.Runs[Fr1].Count);
    }

    [Fact]
    public async Task 寄せておく頼みに失敗したらその加工の先回りをやめる()
    {
        using var site = await ConnectedAsync();
        site.Approaches.FailRequests = true;
        await StartFourthAsync(site);

        await AdvanceAsync(site, TimeSpan.FromSeconds(540));
        site.Approaches.FailRequests = false;
        await AdvanceAsync(site, TimeSpan.FromSeconds(30));

        Assert.Empty(site.Approaches.Requests); // 寄せたかどうかがわからないので、寄せ直さない
        Assert.Contains("失敗", Changes(site)[^1].Detail, StringComparison.Ordinal);
        Assert.Equal(new HostRequestAccepted(HostWaitingReason.SourceNotFinished), await RequestPickupAsync(site, W4)); // 上位の頼みは、今までどおり受ける
    }

    [Fact]
    public async Task 加工が終わってからAGVが積み終えるまでを待ち時間の実績に数えて残す()
    {
        using var site = await ConnectedAsync();
        var w1 = new WorkId("W-1");

        await ProcessOnceAsync(site, w1);

        var wait = Assert.Single(site.Processes.Waits);
        Assert.Equal((Fr1, TimeSpan.FromMinutes(2)), (wait.Device, wait.Duration));
        Assert.Equal([wait.LoadedAt - TimeSpan.FromDays(30)], site.Processes.PurgedBefore); // 決めた日数より古い記録は、足すときに消す
        Assert.Equal(new HostPickupWaitSummary(1, TimeSpan.FromMinutes(2), HostLatestPickupWait.Of(TimeSpan.FromMinutes(2), wait.LoadedAt)), TimingOf(site, Fr1).Waits);
        Assert.Equal(HostPickupWaitSummary.None, TimingOf(site, HostLinkSite.Dc1).Waits);
    }

    [Fact]
    public async Task 再起動しても実績は残り加工中だったワークは実績に数えず先回りはやり直さない()
    {
        var site = await ConnectedAsync();
        await StartFourthAsync(site);
        await AdvanceAsync(site, TimeSpan.FromSeconds(540));
        Assert.Single(site.Approaches.Requests);
        site.Dispose();

        using var restarted = await HostLinkSite.RestartAsync(site, Token);
        await AdvanceAsync(restarted, TimeSpan.FromMinutes(1));

        // 先回りは覚えていない（やり直さない）。見込みも、始まりを覚えていないので、出さない
        Assert.Empty(restarted.Approaches.Requests);
        Assert.Empty(restarted.Link.TimingWatch().Prepositions);
        Assert.Equal(HostFinishForecast.None, TimingOf(restarted, Fr1).Forecast);
        Assert.Equal(3, TimingOf(restarted, Fr1).Waits.TodayCount); // 待ち時間の実績は、読み直す

        // 実績（3回）は残っているので、次の加工からは、また見積もる
        Assert.Equal(new HostProcessEstimate.Typical(Processing, 3), HostProcessRules.Estimate(restarted.Processes.Runs[Fr1]));
    }

    [Fact]
    public async Task スタンダードでは時間の実績も先回りも持たない()
    {
        using var site = await HostLinkSite.CreateAsync(Token);

        Assert.Equal(HostTimingWatch.Nothing, site.Link.TimingWatch());
    }
}
