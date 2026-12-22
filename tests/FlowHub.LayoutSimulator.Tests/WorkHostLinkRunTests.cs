using FlowHub.Equipment.Contracts;
using FlowHub.HostLink.Contracts;
using FlowHub.Map.Contracts;
using FlowHub.Traffic.Contracts;
using FlowHub.Works.Contracts;
using static FlowHub.LayoutSimulator.Tests.WorkHostLinkSite;

namespace FlowHub.LayoutSimulator.Tests;

/// <summary>
/// 上位と連携するモード（ワークのスタンダードとコネクテッド。docs/domain/host-link.md）を、AGV を実際に走らせて通す確かめ。
/// 仮の上位が搬送を頼み、配車が AGV を割り当て、交通整理がパネルを予約して走らせ、仮のローダーと装置が受け渡しを終えるまでを、仮の時刻で流す
/// （現場と流し方は <see cref="WorkHostLinkSite"/>）。組み立てのテスト（tests/FlowHub.Api.Tests の FlowHubSystemWork…Tests）は、
/// AGV を走らせずに配車の知らせを直に流すので、走行・予約・受け渡しを通した確かめは、ここに置く。
/// </summary>
public sealed class WorkHostLinkRunTests
{
    private static readonly WorkId W1 = new("W-1");
    private static readonly WorkId W2 = new("W-2");
    private static readonly WorkId W4 = new("W-4");
    private static readonly HostCommandId C1 = new("C-1");
    private static readonly HostCommandId C2 = new("C-2");
    private static readonly HostWorkPlace AtLoader1 = HostWorkPlace.Of(WorkAcceptor.Loader(Ld1));
    private static readonly HostWorkPlace AtDevice = HostWorkPlace.Of(WorkAcceptor.Device(Aa1));

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>ワークを、ローダー LD0001 から装置 AA0001 へ（知らない ID なので、搬送元を添える）。</summary>
    private static HostWorkTransportRequest IntoDevice(HostCommandId command, WorkId work) =>
        new(command, work, WorkAcceptor.Device(Aa1)) { Source = HostRequestedSource.At(WorkAcceptor.Loader(Ld1)) };

    /// <summary>ワークを、今いるところ（装置 AA0001）からローダー LD0001 へ。</summary>
    private static HostWorkTransportRequest OutToLoader(HostCommandId command, WorkId work) => new(command, work, WorkAcceptor.Loader(Ld1));

    /// <summary>知らない ID のワークを、ローダー LD0001 から、ほかのローダーへ（装置を使わない搬送）。</summary>
    private static HostWorkTransportRequest BetweenLoaders(HostCommandId command, WorkId work, LoaderSerialNumber destination) =>
        new(command, work, WorkAcceptor.Loader(destination)) { Source = HostRequestedSource.At(WorkAcceptor.Loader(Ld1)) };

    private static HostTransportProgressReport Progress(HostCommandId command, HostTransportProgress progress) => new(command, progress);

    /// <summary>運び終えた頼みの、進み具合の報告の並び（受けた → AGV を割り当てた → 積んだ → 降ろした → 終わった）。</summary>
    private static HostTransportProgressReport[] Carried(HostCommandId command) =>
    [
        Progress(command, HostTransportProgress.Accepted),
        Progress(command, HostTransportProgress.AgvAssigned),
        Progress(command, HostTransportProgress.Loaded),
        Progress(command, HostTransportProgress.Unloaded),
        Progress(command, HostTransportProgress.Completed),
    ];

    private static readonly HostRequestAccepted AcceptedNow = new(HostWaitingReason.NotWaiting);

    [Fact]
    public async Task スタンダードで上位の頼みをAGVが搬送元へ走って積み搬送先へ走って降ろし進み具合と所在の変化を連番どおりに報告する()
    {
        await using var site = await WorkHostLinkSite.StartAsync("Standard");
        await site.PlaceAgvAsync(Agv1, D, new Heading(0)); // 装置の受け渡しパネルにいる（搬送元のローダーまで、通路を走る）

        var answer = await site.RequestAsync(IntoDevice(C1, W1));

        // 受けて、すぐ AG0001 を割り当てる。ワークは、まだローダーの上
        Assert.Equal(AcceptedNow, answer);
        Assert.Equal(Agv1, Assert.Single(site.Server.Dispatching.ListAssignments()).Agv);
        Assert.Equal(new OnLoader(Ld1), site.LocationOf(W1));

        // 搬送元（ローダー）へ走って、積む：ワークは AGV の中
        await site.RunUntilAsync(() => site.ProgressOf(C1).Any(p => p.Progress == HostTransportProgress.Loaded), TimeSpan.FromMinutes(2), "積み終えません。");
        Assert.Equal(L, site.PanelOf(Agv1));
        Assert.Equal(3200, site.DistanceOf(Agv1)); // D → P3 → P2 → P1 → L
        Assert.IsType<InAgv>(site.LocationOf(W1));

        // 搬送先（装置）へ走って、降ろして、完了：ワークは装置の上。AGV は空きに戻る
        await site.RunUntilAsync(() => !site.IsActive(C1), TimeSpan.FromMinutes(2), "搬送が終わりません。");
        Assert.Equal(D, site.PanelOf(Agv1));
        Assert.Equal(6400, site.DistanceOf(Agv1));
        Assert.Equal(new OnDevice(Aa1, DeviceWorkPhase.Processing), site.LocationOf(W1));
        Assert.Empty(site.Server.Dispatching.ListAssignments());
        Assert.Empty(site.Server.Dispatching.ListTransports());

        // 上位への報告：受けた → AGV を割り当てた → 積んだ → 降ろした → 終わった、と所在の変化が、起きた順に、連番どおりに届く
        Assert.Equal(
            [
                new HostOperationReport(HostOperationState.Stopped), // 起動したときの停止
                new HostOperationReport(HostOperationState.Started),
                new HostWorkLocationReport(W1, HostWorkPlace.Outside, AtLoader1),
                Progress(C1, HostTransportProgress.Accepted),
                Progress(C1, HostTransportProgress.AgvAssigned),
                Progress(C1, HostTransportProgress.Loaded),
                new HostWorkLocationReport(W1, AtLoader1, HostWorkPlace.Agv),
                Progress(C1, HostTransportProgress.Unloaded),
                new HostWorkLocationReport(W1, HostWorkPlace.Agv, AtDevice),
                Progress(C1, HostTransportProgress.Completed),
            ],
            site.Reports.Select(r => r.Content));
        Assert.Equal(Enumerable.Range(1, 10).Select(i => (long)i), site.Reports.Select(r => r.Sequence));
        Assert.Equal(site.Reports.Select(r => r.At).Order(), site.Reports.Select(r => r.At));
        Assert.True(site.Reports[5].At > site.Reports[4].At && site.Reports[7].At > site.Reports[5].At, "積んだ・降ろしたの報告の時刻が、走った時間のぶん進んでいません。");
    }

    [Fact]
    public async Task スタンダードで画面でスタートしてすぐ停止しスタートの知らせが遅れて届いても上位へはスタートと停止を起きた順に1回ずつ報告する()
    {
        await using var site = await WorkHostLinkSite.StartAsync("Standard");
        await site.StartAndStopOnScreenWhileDeliveryHeldAsync();

        Assert.Equal(
            [HostOperationState.Stopped, HostOperationState.Started, HostOperationState.Stopped, HostOperationState.Started, HostOperationState.Stopped], // はじめの2つは、起動したときの停止とスタート
            site.Reports.Select(r => r.Content).OfType<HostOperationReport>().Select(r => r.State));
    }

    [Fact]
    public async Task スタンダードでAGVが搬送元へ向かっている途中に上位が取りやめると取りやめたと報告しAGVは空きに戻る()
    {
        await using var site = await WorkHostLinkSite.StartAsync("Standard");
        await site.PlaceAgvAsync(Agv1, D, new Heading(0));
        Assert.Equal(AcceptedNow, await site.RequestAsync(IntoDevice(C1, W1)));

        // 搬送元へ向かって、通路の途中（P2）まで来たところで、上位が取りやめる
        await site.RunUntilAsync(() => site.AgvOf(Agv1).Position is KnownAgvPosition { Panel: var at } && at == P2, TimeSpan.FromMinutes(1), "P2 まで来ません。");
        var canceled = await site.Host.CancelAsync(C1, Token);
        await site.SettleAsync();

        Assert.Equal(HostCancelResult.Canceled, canceled);
        Assert.False(site.IsActive(C1));
        Assert.Equal([Progress(C1, HostTransportProgress.Accepted), Progress(C1, HostTransportProgress.AgvAssigned), Progress(C1, HostTransportProgress.Canceled)], site.ProgressOf(C1));
        Assert.Equal(Progress(C1, HostTransportProgress.Canceled), site.Reports[^1].Content);
        Assert.Empty(site.Server.Dispatching.ListAssignments());
        Assert.Empty(site.Server.Dispatching.ListTransports());
        Assert.Equal(new OnLoader(Ld1), site.LocationOf(W1)); // 積む前なので、ワークはローダーの上のまま

        // AGV は、渡した区間を走り終えたところで止まり、そのまま動かない
        await site.RunUntilAsync(() => site.AgvOf(Agv1).State == AgvState.Idle, TimeSpan.FromMinutes(1), "AGV が止まりません。");
        var (stoppedAt, distance) = (site.PanelOf(Agv1), site.DistanceOf(Agv1));
        await site.RunForAsync(TimeSpan.FromMinutes(2));
        Assert.Equal((stoppedAt, distance), (site.PanelOf(Agv1), site.DistanceOf(Agv1)));
        Assert.Equal(AgvState.Idle, site.AgvOf(Agv1).State);

        // 空きに戻った AGV は、次の頼みに割り当たって、運び終える
        Assert.Equal(AcceptedNow, await site.RequestAsync(IntoDevice(C2, W1)));
        Assert.Equal(Agv1, Assert.Single(site.Server.Dispatching.ListAssignments()).Agv);
        await site.RunUntilAsync(() => !site.IsActive(C2), TimeSpan.FromMinutes(3), "次の頼みが終わりません。");
        Assert.Equal(new OnDevice(Aa1, DeviceWorkPhase.Processing), site.LocationOf(W1));
        Assert.Equal(Carried(C2), site.ProgressOf(C2));
    }

    [Fact]
    public async Task コネクテッドで装置が受け入れできると知らせるまではAGVを動かさず知らせが来たら走って運び終える()
    {
        // 仮の装置は、この確かめのあいだには「加工が終わった」を知らせない（加工の時間が長い）
        await using var site = await WorkHostLinkSite.StartAsync("Connected", processingDelay: "08:00:00");
        await site.PlaceAgvAsync(Agv1, L2, new Heading(180));
        Assert.True(site.Device.Accepting); // 起動したときに、装置が一度「受け入れできる」と知らせている

        // 1個めが、装置の「受け入れできる」の知らせを使って運ばれる。2個めは、次の知らせを待つ
        Assert.Equal(AcceptedNow, await site.RequestAsync(IntoDevice(C1, W1)));
        Assert.Equal(new HostRequestAccepted(HostWaitingReason.DestinationNotAccepting), await site.RequestAsync(IntoDevice(C2, W2)));
        await site.RunUntilAsync(() => !site.IsActive(C1), TimeSpan.FromMinutes(3), "1個めの搬送が終わりません。");
        Assert.Equal(new OnDevice(Aa1, DeviceWorkPhase.Processing), site.LocationOf(W1));
        Assert.False(site.Device.Accepting);
        Assert.Equal(D, site.PanelOf(Agv1));
        var distance = site.DistanceOf(Agv1);

        // 装置が知らせないあいだ（待たせる期限の 30分より前）：2個めは配車へ頼まず、AGV は動かない。ワークはローダーの上のまま
        await site.RunForAsync(TimeSpan.FromMinutes(20));
        Assert.Equal((D, distance), (site.PanelOf(Agv1), site.DistanceOf(Agv1)));
        Assert.Empty(site.Server.Dispatching.ListTransports());
        Assert.Equal(new OnLoader(Ld1), site.LocationOf(W2));
        Assert.Equal("C-2", Assert.Single(site.Watch.Waiting).CommandId);

        // 上位が 1個めを外へ出し、装置が「受け入れできる」と知らせた（仮の装置は、AGV が積んだときにだけ知らせるので、ここでは、装置の代わりに知らせる）
        Assert.Equal(HostTakenOutResult.Removed, await site.Host.ReportTakenOutAsync(W1, Token));
        await site.SettleAsync();
        await site.Server.WorkHostLink.EquipmentSignalsTo(site.Server.WorkLedger).ReportDeviceAcceptingAsync(Aa1, Token);
        await site.SettleAsync();

        // 知らせが来たら、配車へ頼み、AGV が走って運び終える
        Assert.Empty(site.Watch.Waiting);
        Assert.Equal(Agv1, Assert.Single(site.Server.Dispatching.ListAssignments()).Agv);
        await site.RunUntilAsync(() => !site.IsActive(C2), TimeSpan.FromMinutes(3), "2個めの搬送が終わりません。");
        Assert.Equal(new OnDevice(Aa1, DeviceWorkPhase.Processing), site.LocationOf(W2));
        Assert.Equal((D, distance + 6400), (site.PanelOf(Agv1), site.DistanceOf(Agv1))); // D → L → D
        Assert.Equal(
            [
                Progress(C2, HostTransportProgress.Accepted),
                new HostTransportProgressReport(C2, HostTransportProgress.Waiting, HostWaitingReason.DestinationNotAccepting),
                .. Carried(C2), // 待ちが解けたことは、「受けた」をもう一度報告して知らせる
            ],
            site.ProgressOf(C2));
    }

    /// <summary>
    /// 加工の実績を 3回ためてから、4回めのワーク W-4 を装置へ降ろし（加工の始まり）、AG0001 をほかの頼みで装置から離す（ローダー LD0002 のパネル L2 にいる）。
    /// 加工の時間は、どれも 10分（仮の装置の加工の時間）。
    /// </summary>
    private static async Task StartFourthProcessingAsync(WorkHostLinkSite site)
    {
        await DropFourthWorkAsync(site);

        // AGV は、ほかの頼み（ローダー LD0001 から LD0002 へ）で、装置から離れる
        var away = new HostCommandId("AWAY");
        Assert.Equal(AcceptedNow, await site.RequestAsync(BetweenLoaders(away, new WorkId("W-9"), Ld2)));
        await site.RunUntilAsync(() => !site.IsActive(away), TimeSpan.FromMinutes(3), "AWAY が終わりません。");
        Assert.Equal(L2, site.PanelOf(Agv1));
        Assert.Empty(site.Watch.Prepositions);
    }

    /// <summary>加工の実績を 3回ためてから、4回めのワーク W-4 を装置へ降ろす（加工の始まり）。AG0001 は、降ろしたまま、装置の受け渡しパネル D にいる。</summary>
    private static async Task DropFourthWorkAsync(WorkHostLinkSite site)
    {
        // 実績を 3回：ローダーから装置へ運び、加工が終わったら、ローダーへ運び出して、上位が外へ出す
        for (var i = 1; i <= 3; i++)
        {
            var work = new WorkId($"W-{i}");
            var (into, outOf) = (new HostCommandId($"IN-{i}"), new HostCommandId($"OUT-{i}"));
            Assert.Equal(AcceptedNow, await site.RequestAsync(IntoDevice(into, work)));
            await site.RunUntilAsync(() => !site.IsActive(into), TimeSpan.FromMinutes(3), $"{into} が終わりません。");
            await site.RunUntilAsync(() => site.Device.Finished.Contains(work.Value), TimeSpan.FromMinutes(11), $"{work} の加工が終わりません。");
            Assert.Equal(AcceptedNow, await site.RequestAsync(OutToLoader(outOf, work)));
            await site.RunUntilAsync(() => !site.IsActive(outOf), TimeSpan.FromMinutes(3), $"{outOf} が終わりません。");
            Assert.Equal(HostTakenOutResult.Removed, await site.Host.ReportTakenOutAsync(work, Token));
            await site.SettleAsync();
        }

        // 4回めの加工の始まり
        var into4 = new HostCommandId("IN-4");
        Assert.Equal(AcceptedNow, await site.RequestAsync(IntoDevice(into4, W4)));
        await site.RunUntilAsync(() => !site.IsActive(into4), TimeSpan.FromMinutes(3), "IN-4 が終わりません。");
        Assert.Equal(D, site.PanelOf(Agv1));
    }

    [Fact]
    public async Task コネクテッドの先回りで降ろしたまま装置の受け渡しパネルに止まっているAGVは動かず積む頼みでそのまま積む()
    {
        await using var site = await WorkHostLinkSite.StartAsync("Connected", processingDelay: "00:10:00");
        await site.PlaceAgvAsync(Agv1, L, new Heading(0));
        await DropFourthWorkAsync(site);
        var distance = site.DistanceOf(Agv1);

        // 降ろしたまま止まっている AG0001 を、動かさずに、寄せ終えた先回りとして覚える（手前のパネル P3 へ下がらせない）
        await site.RunUntilAsync(() => site.Watch.Prepositions.Count == 1, TimeSpan.FromMinutes(1), "降ろしたまま止まっている AGV を、先回りとして覚えていません。");
        Assert.Equal(("AA0001", "AG0001", "W-4"), site.Watch.Prepositions.Select(p => (p.DeviceSerialNumber, p.Agv, p.WorkId)).Single());

        // 加工が終わるまで、動かない
        await site.RunUntilAsync(() => site.Device.Finished.Contains("W-4"), TimeSpan.FromMinutes(11), "W-4 の加工が終わりません。");
        Assert.Equal((D, distance), (site.PanelOf(Agv1), site.DistanceOf(Agv1)));
        Assert.Equal("AG0001", site.Watch.Prepositions.Single().Agv);
        Assert.Empty(site.Server.Dispatching.ListTransports());

        // 積む頼みが来たら、その AGV が、入り直さずに、そのまま積む
        var out4 = new HostCommandId("OUT-4");
        Assert.Equal(AcceptedNow, await site.RequestAsync(OutToLoader(out4, W4)));
        Assert.Equal(Agv1, Assert.Single(site.Server.Dispatching.ListAssignments()).Agv);
        Assert.Empty(site.Watch.Prepositions);
        await site.RunUntilAsync(() => site.ProgressOf(out4).Any(p => p.Progress == HostTransportProgress.Loaded), TimeSpan.FromMinutes(1), "積み終えません。");
        Assert.Equal((D, distance), (site.PanelOf(Agv1), site.DistanceOf(Agv1))); // 積むまで、1 mm も走っていない

        await site.RunUntilAsync(() => !site.IsActive(out4), TimeSpan.FromMinutes(3), "OUT-4 が終わりません。");
        Assert.Equal(new OnLoader(Ld1), site.LocationOf(W4));
        Assert.Equal((L, distance + 3200), (site.PanelOf(Agv1), site.DistanceOf(Agv1))); // D → P3 → P2 → P1 → L
    }

    /// <summary>先回りで、AG0001 が、装置の受け渡しパネルの手前のパネル P3 に着くまで流す。</summary>
    /// <returns>加工が終わる見込みの時刻。</returns>
    private static async Task<DateTimeOffset> RunUntilApproachedAsync(WorkHostLinkSite site)
    {
        await site.RunUntilAsync(() => site.Watch.Prepositions.Count == 1, TimeSpan.FromMinutes(10), "先回りで AGV を寄せていません。");
        var preposition = site.Watch.Prepositions.Single();
        Assert.Equal(("AA0001", "AG0001", "W-4"), (preposition.DeviceSerialNumber, preposition.Agv, preposition.WorkId));
        await site.RunUntilAsync(
            () => site.AgvOf(Agv1) is { State: AgvState.Idle, Position: KnownAgvPosition { Panel: var at } } && at == P3, TimeSpan.FromMinutes(2), "寄せた AGV が、P3 に着きません。");
        return Assert.NotNull(preposition.ExpectedFinishAt);
    }

    [Fact]
    public async Task コネクテッドの先回りで見込みの時刻の前に空のAGVが装置の手前のパネルへ走って着き上位の頼みが来たらそのAGVが積んで運ぶ()
    {
        await using var site = await WorkHostLinkSite.StartAsync("Connected", processingDelay: "00:10:00");
        await site.PlaceAgvAsync(Agv1, L, new Heading(0));
        await StartFourthProcessingAsync(site);
        var distance = site.DistanceOf(Agv1);

        // 見込みの時刻の前に、空の AG0001 が、装置の受け渡しパネルの手前のパネル P3 へ、実際に走って着く（積む頼みは、まだない）
        var expected = await RunUntilApproachedAsync(site);

        Assert.True(site.Now < expected, $"着いたのが {site.Now:HH:mm:ss.fff}、見込みが {expected:HH:mm:ss.fff} です。");
        Assert.Equal(distance + 2400, site.DistanceOf(Agv1)); // L2 → P1 → P2 → P3
        Assert.Empty(site.Server.Dispatching.ListTransports());
        Assert.Equal(new OnDevice(Aa1, DeviceWorkPhase.Processing), site.LocationOf(W4));
        Assert.Equal("AG0001", site.Watch.Prepositions.Single().Agv); // 寄せ終えた AGV は、そのまま待つ
        Assert.True(site.Logs.Has("AA0001", "W-4", "Planned", "真ん中の値"));
        Assert.True(site.Logs.Has("AA0001", "W-4", "Approaching", "AG0001"));

        // 加工が終わって、上位の頼みが来たら、ふつうの割り当てで、寄せた AG0001 が選ばれる。先回りは役目を終える
        await site.RunUntilAsync(() => site.Device.Finished.Contains("W-4"), TimeSpan.FromMinutes(1), "W-4 の加工が終わりません。");
        Assert.Equal(P3, site.PanelOf(Agv1));
        var out4 = new HostCommandId("OUT-4");
        Assert.Equal(AcceptedNow, await site.RequestAsync(OutToLoader(out4, W4)));
        Assert.Equal(Agv1, Assert.Single(site.Server.Dispatching.ListAssignments()).Agv);
        Assert.Empty(site.Watch.Prepositions);
        Assert.True(site.Logs.Has("AA0001", "W-4", "Ended", "Served"));

        // 寄せた AGV が、積んで、ローダーへ運び終える
        await site.RunUntilAsync(() => !site.IsActive(out4), TimeSpan.FromMinutes(3), "OUT-4 が終わりません。");
        Assert.Equal(new OnLoader(Ld1), site.LocationOf(W4));
        Assert.Equal((L, distance + 2400 + 4000), (site.PanelOf(Agv1), site.DistanceOf(Agv1))); // P3 → D → P3 → P2 → P1 → L
        Assert.Equal(Carried(out4), site.ProgressOf(out4));
    }

    [Fact]
    public async Task コネクテッドの先回りで寄せたAGVが通り道をふさいでほかのAGVにどかされたら寄せ直さない()
    {
        await using var site = await WorkHostLinkSite.StartAsync("Connected", processingDelay: "00:10:00", Agv1, Agv2);
        await site.PlaceAgvAsync(Agv1, L, new Heading(0)); // AG0002 は、まだ切り離し（あとで置く）
        await StartFourthProcessingAsync(site);
        await RunUntilApproachedAsync(site);
        var distance = site.DistanceOf(Agv1);

        // AG0002 を、ローダー LD0001 のパネルに置く。P3 の先のローダー LD0003 へ運ぶ頼みが来る：通り道の P3 に、寄せた AG0001 がいる
        await site.PlaceAgvAsync(Agv2, L, new Heading(0));
        var pass = new HostCommandId("PASS");
        Assert.Equal(AcceptedNow, await site.RequestAsync(BetweenLoaders(pass, new WorkId("W-8"), Ld3)));
        Assert.Equal(Agv2, Assert.Single(site.Server.Dispatching.ListAssignments()).Agv); // 搬送元に近い AG0002 が運ぶ（寄せた AG0001 は、P3 にいる）

        // 交通整理が、AG0001 を待機パネル W へどかし、AG0002 が P3 を通り抜けて運び終える。先回りは、やめる
        await site.RunUntilAsync(() => !site.IsActive(pass), TimeSpan.FromMinutes(5), "PASS が終わりません。");
        Assert.Equal(L3, site.PanelOf(Agv2));
        Assert.Equal((W, distance + 1600), (site.PanelOf(Agv1), site.DistanceOf(Agv1))); // P3 → P2 → W
        Assert.Empty(site.Watch.Prepositions);
        Assert.True(site.Logs.Has("AA0001", "W-4", "Ended", "Displaced"));

        // どかされた AG0001 は、寄せ直さない（加工が終わっていて、積む頼みがまだなくても。先回りをやめる時刻：終わった時刻 ＋ 5分、を過ぎるまで見る）
        Assert.Contains("W-4", site.Device.Finished);
        await site.RunForAsync(TimeSpan.FromMinutes(6));
        Assert.Equal((W, distance + 1600), (site.PanelOf(Agv1), site.DistanceOf(Agv1)));
        Assert.Empty(site.Watch.Prepositions);
        Assert.Single(site.Logs.Messages, m => m.Contains("W-4", StringComparison.Ordinal) && m.Contains("Approaching", StringComparison.Ordinal));
    }
}
