using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.HostLink.Contracts;
using FlowHub.Traffic.Contracts;
using FlowHub.Works.Contracts;

namespace FlowHub.HostLink.Tests;

/// <summary>
/// 上位との連携の窓口（ワークのコネクテッド）：装置とローダーの知らせを受けるだけ受けて覚え、搬送先の装置が受け入れできない頼みと、
/// 搬送元の装置の加工が終わっていない頼みを、配車へ頼まずに待たせる（docs/domain/host-link.md「コネクテッドの中身」）。
/// ワークの管理は本物（DB に残さない）、配車と上位は代わり。
/// </summary>
public class HostWorkLinkConnectedTests
{
    private static readonly LoaderSerialNumber Ld1 = HostLinkSite.Ld1;
    private static readonly DeviceSerialNumber Fr1 = HostLinkSite.Fr1;
    private static readonly DeviceSerialNumber Dc1 = HostLinkSite.Dc1;
    private static readonly WorkId W1 = new("W-1");
    private static readonly WorkId W2 = new("W-2");
    private static readonly WorkId W9 = new("W-9");
    private static readonly HostCommandId C1 = new("C-1");
    private static readonly HostCommandId C2 = new("C-2");
    private static readonly HostCommandId C3 = new("C-3");
    private static readonly TransportId T1 = new(1);
    private static readonly TransportId T2 = new(2);
    private static readonly AgvSerialNumber Agv1 = new("AG0001");
    private static readonly HostRequestAccepted Carried = new(HostWaitingReason.NotWaiting);
    private static readonly HostRequestAccepted WaitingForDestination = new(HostWaitingReason.DestinationNotAccepting);
    private static readonly HostRequestAccepted WaitingForSource = new(HostWaitingReason.SourceNotFinished);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <param name="sendsBoth">「受け入れできる」も「加工が終わった」も送る装置（どちらの知らせも、前に受けたことがある）。</param>
    private static Task<HostLinkSite> ConnectedAsync(params DeviceSerialNumber[] sendsBoth) => HostLinkSite.CreateConnectedAsync(Token, sendsBoth);

    /// <summary>ワークを、ローダー LD0001 から装置 FR0001 へ（知らない ID なので、搬送元を添える）。</summary>
    private static HostWorkTransportRequest ToFr1(HostCommandId command, WorkId work) =>
        new(command, work, WorkAcceptor.Device(Fr1)) { Source = HostRequestedSource.At(WorkAcceptor.Loader(Ld1)) };

    /// <summary>ワークを、装置 FR0001 から装置 DC0001 へ。</summary>
    private static HostWorkTransportRequest Fr1ToDc1(HostCommandId command, WorkId work) => new(command, work, WorkAcceptor.Device(Dc1));

    private static HostTransportProgressReport Progress(HostCommandId command, HostTransportProgress progress, HostWaitingReason waiting = HostWaitingReason.NotWaiting) =>
        new(command, progress, waiting);

    private static HostDeviceCondition ConditionOf(HostLinkSite site, DeviceSerialNumber device) => site.Link.EquipmentWatch().Devices.Single(d => d.Device == device).Condition;

    private static HostLoaderCondition ConditionOf(HostLinkSite site, LoaderSerialNumber loader) => site.Link.EquipmentWatch().Loaders.Single(l => l.Loader == loader).Condition;

    private static IReadOnlyList<HostTransportProgressReport> ProgressOf(HostLinkSite site, HostCommandId command) =>
        [.. site.Delivered.OfType<HostTransportProgressReport>().Where(p => p.Command == command)];

    /// <summary>積んで、降ろして、終わったことにする。</summary>
    private static async Task CarryAsync(HostLinkSite site, TransportId transport, WorkId work, string from, string to)
    {
        await site.TransferAsync(transport, work, from, TransferSide.Load, Token);
        await site.TransferAsync(transport, work, to, TransferSide.Unload, Token);
        await site.PublishAsync(new TransportCompleted(site.Metadata(transport), transport, HostLinkTransports.WorkRequester), Token);
    }

    [Fact]
    public async Task 知らせを一度も受けていない装置へは待たせずにスタンダードと同じに運ぶ()
    {
        using var site = await ConnectedAsync();

        var answer = await site.Link.RequestTransportAsync(ToFr1(C1, W1), Token);
        await site.SettleAsync(Token);

        Assert.Equal(Carried, answer);
        Assert.Single(site.Dispatching.Orders);
        Assert.Equal(HostDeviceCondition.NeverHeard, ConditionOf(site, Fr1));
        Assert.Equal(HostLoaderCondition.NeverHeard, ConditionOf(site, Ld1));
        Assert.Empty(site.Link.HeldBack());

        // 降ろしても、知らせを送らない装置の様子は「受けていない」のまま。その装置から積む頼みも、待たせない
        await CarryAsync(site, T1, W1, "loader:LD0001", "device:FR0001");
        Assert.Equal(HostDeviceCondition.NeverHeard, ConditionOf(site, Fr1));
        Assert.Equal(Carried, await site.Link.RequestTransportAsync(Fr1ToDc1(C2, W1), Token));
        Assert.Equal(2, site.Dispatching.Orders.Count);
    }

    [Fact]
    public async Task 搬送先が受け入れできなければ積まずに待ち加工が終わっていなければ終わるまで待ち知らせが来たら配車へ頼む()
    {
        using var site = await ConnectedAsync(Fr1); // FR0001 は、「受け入れできる」も「加工が終わった」も送る装置

        // 装置が「受け入れできる」と知らせた：1個めは、その知らせを押さえて運ぶ
        Assert.Equal(HostSignalResult.Recorded, await site.Link.ReportDeviceAcceptingAsync(Fr1, Token));
        Assert.Equal(Carried, await site.Link.RequestTransportAsync(ToFr1(C1, W1), Token));
        Assert.Equal(HostDeviceCondition.Heard(HostHeardSignals.Both, true, [], []), ConditionOf(site, Fr1));

        // 2個め：知らせは1回で1個なので、受けるが、積まずに待つ（配車へ頼まない）
        Assert.Equal(WaitingForDestination, await site.Link.RequestTransportAsync(ToFr1(C2, W2), Token));
        await site.SettleAsync(Token);
        Assert.Single(site.Dispatching.Orders);
        Assert.Equal(new OnLoader(Ld1), site.Ledger.Works().Single(w => w.Id == W2).Location); // ワークは、搬送元に置いたまま（記録は、上位が言うとおりに作る）
        Assert.Equal([Progress(C2, HostTransportProgress.Accepted), Progress(C2, HostTransportProgress.Waiting, HostWaitingReason.DestinationNotAccepting)], ProgressOf(site, C2));
        var waiting = new HostTransportStatus(
            C2, W2, HostWorkPlace.Of(WorkAcceptor.Loader(Ld1)), HostWorkPlace.Of(WorkAcceptor.Device(Fr1)), HostTransportProgress.Waiting, HostWaitingReason.DestinationNotAccepting);
        Assert.Equal([waiting], site.Link.HeldBack());
        Assert.Contains(waiting, site.Link.Transports()); // 上位の問い合わせ（搬送の一覧）にも、待っているわけを出す
        Assert.Equal(T1, Assert.Single(site.Link.ActiveTrips().Keys)); // 配車の搬送があるのは、1個めだけ

        // 1個めを降ろし終えたら、知らせを使い切り、装置は加工中
        await CarryAsync(site, T1, W1, "loader:LD0001", "device:FR0001");
        Assert.Equal(HostDeviceCondition.Heard(HostHeardSignals.Both, false, [W1], []), ConditionOf(site, Fr1));
        Assert.Single(site.Dispatching.Orders); // 2個めは、まだ待つ

        // 加工が終わっていないのに、装置から積む頼みが来た：受けるが、終わるまで待つ
        Assert.Equal(WaitingForSource, await site.Link.RequestTransportAsync(Fr1ToDc1(C3, W1), Token));
        await site.SettleAsync(Token);
        Assert.Single(site.Dispatching.Orders);
        Assert.Equal([Progress(C3, HostTransportProgress.Accepted), Progress(C3, HostTransportProgress.Waiting, HostWaitingReason.SourceNotFinished)], ProgressOf(site, C3));

        // 「加工が終わった」が来たら、配車へ頼む（待ちが解けたことを、進み具合「受けた」で報告する）
        Assert.Equal(HostSignalResult.Recorded, await site.Link.ReportProcessingFinishedAsync(Fr1, W1, Token));
        await site.SettleAsync(Token);
        Assert.Equal(HostDeviceCondition.Heard(HostHeardSignals.Both, false, [], [W1]), ConditionOf(site, Fr1));
        Assert.Equal(2, site.Dispatching.Orders.Count);
        Assert.Equal(("device:FR0001", "device:DC0001"), (site.Dispatching.Orders[1].Order.SourceEndpoint, site.Dispatching.Orders[1].Order.DestinationEndpoint));
        Assert.Equal(Progress(C3, HostTransportProgress.Accepted), ProgressOf(site, C3)[^1]);
        Assert.Equal(3, ProgressOf(site, C3).Count);

        // 積み終えたら、装置は空（まだ「受け入れできる」と知らせていない）。2個めは、まだ待つ
        await site.TransferAsync(T2, W1, "device:FR0001", TransferSide.Load, Token);
        Assert.Equal(HostDeviceCondition.Heard(HostHeardSignals.Both, false, [], []), ConditionOf(site, Fr1));
        Assert.Equal(2, site.Dispatching.Orders.Count);

        // 装置がまた「受け入れできる」と知らせたら、2個めを配車へ頼む
        Assert.Equal(HostSignalResult.Recorded, await site.Link.ReportDeviceAcceptingAsync(Fr1, Token));
        await site.SettleAsync(Token);
        Assert.Equal(3, site.Dispatching.Orders.Count);
        Assert.Equal("device:FR0001", site.Dispatching.Orders[2].Order.DestinationEndpoint);
        Assert.Equal(Progress(C2, HostTransportProgress.Accepted), ProgressOf(site, C2)[^1]);
        Assert.Empty(site.Link.HeldBack());
    }

    // ---- 待たせるかは、知らせの種類ごとに見る（送ってくる種類の知らせだけを待つ） ----

    [Fact]
    public async Task 受け入れできるだけを送る装置から積む頼みは待たせずに配車へ頼む()
    {
        using var site = await ConnectedAsync();

        // FR0001 は「受け入れできる」だけを送る装置：その知らせで、1個めを運んで降ろす
        Assert.Equal(HostSignalResult.Recorded, await site.Link.ReportDeviceAcceptingAsync(Fr1, Token));
        Assert.Equal(Carried, await site.Link.RequestTransportAsync(ToFr1(C1, W1), Token));
        await CarryAsync(site, T1, W1, "loader:LD0001", "device:FR0001");
        Assert.Equal(HostDeviceCondition.Heard(HostHeardSignals.AcceptanceOnly, false, [W1], []), ConditionOf(site, Fr1));

        // 「加工が終わった」は一度も来ていない：その装置から積む頼みは、待たせない（待たせる期限まで待たない）
        Assert.Equal(Carried, await site.Link.RequestTransportAsync(Fr1ToDc1(C2, W1), Token));
        await site.SettleAsync(Token);

        Assert.Equal(2, site.Dispatching.Orders.Count);
        Assert.Equal(("device:FR0001", "device:DC0001"), (site.Dispatching.Orders[1].Order.SourceEndpoint, site.Dispatching.Orders[1].Order.DestinationEndpoint));
        Assert.Empty(site.Link.HeldBack());
        Assert.Equal([Progress(C2, HostTransportProgress.Accepted)], ProgressOf(site, C2));
        Assert.Empty(site.Delivered.OfType<HostAlarmReport>());

        // 送ってくる種類の知らせ（受け入れできる）は、今までどおり待つ
        Assert.Equal(WaitingForDestination, await site.Link.RequestTransportAsync(ToFr1(C3, W2), Token));
    }

    [Fact]
    public async Task 加工が終わっただけを送る装置へ運ぶ頼みは待たせずに配車へ頼む()
    {
        using var site = await ConnectedAsync();

        // FR0001 は「加工が終わった」だけを送る装置（受け入れできるとは、一度も知らせていない）
        Assert.Equal(HostSignalResult.Recorded, await site.Link.ReportProcessingFinishedAsync(Fr1, new WorkId("W-0"), Token));
        Assert.Equal(HostDeviceCondition.Heard(HostHeardSignals.WorkOnly, false, [], [new WorkId("W-0")]), ConditionOf(site, Fr1));

        // その装置へ運ぶ頼みは、待たせない
        Assert.Equal(Carried, await site.Link.RequestTransportAsync(ToFr1(C1, W1), Token));
        await site.SettleAsync(Token);
        Assert.Single(site.Dispatching.Orders);
        Assert.Empty(site.Link.HeldBack());

        // 送ってくる種類の知らせ（加工が終わった）は、今までどおり待つ
        await CarryAsync(site, T1, W1, "loader:LD0001", "device:FR0001");
        Assert.Equal(WaitingForSource, await site.Link.RequestTransportAsync(Fr1ToDc1(C2, W1), Token));
        Assert.Equal(HostSignalResult.Recorded, await site.Link.ReportProcessingFinishedAsync(Fr1, W1, Token));
        await site.SettleAsync(Token);
        Assert.Equal(2, site.Dispatching.Orders.Count);
    }

    [Fact]
    public async Task 両方の知らせを送る装置は今までどおりどちらの知らせも待つ()
    {
        using var site = await ConnectedAsync();

        // FR0001 から、「加工が終わった」と「受け入れできる」の両方を受けた。「受け入れできる」は、1個めが押さえて、降ろし終えたら使い切る
        await site.Link.ReportProcessingFinishedAsync(Fr1, new WorkId("W-0"), Token);
        await site.Link.ReportDeviceAcceptingAsync(Fr1, Token);
        Assert.Equal(HostDeviceCondition.Heard(HostHeardSignals.Both, true, [], [new WorkId("W-0")]), ConditionOf(site, Fr1));
        Assert.Equal(Carried, await site.Link.RequestTransportAsync(ToFr1(C1, W1), Token));
        await CarryAsync(site, T1, W1, "loader:LD0001", "device:FR0001");

        // 降ろす側：次の「受け入れできる」を待つ。積む側：「加工が終わった」を待つ
        Assert.Equal(WaitingForDestination, await site.Link.RequestTransportAsync(ToFr1(C2, W2), Token));
        Assert.Equal(WaitingForSource, await site.Link.RequestTransportAsync(Fr1ToDc1(C3, W1), Token));
        await site.SettleAsync(Token);

        Assert.Single(site.Dispatching.Orders);
        Assert.Equal([C2, C3], site.Link.HeldBack().Select(h => h.Command));
    }

    [Fact]
    public async Task 待たせたわけと運ぶことにしたわけを知らせる()
    {
        using var site = await ConnectedAsync();
        await site.Link.ReportDeviceAcceptingAsync(Fr1, Token);
        await site.Link.RequestTransportAsync(ToFr1(C1, W1), Token);

        await site.Link.RequestTransportAsync(ToFr1(C2, W2), Token);
        await site.TransferAsync(T1, W1, "loader:LD0001", TransferSide.Load, Token);
        await site.TransferAsync(T1, W1, "device:FR0001", TransferSide.Unload, Token);
        await site.Link.ReportDeviceAcceptingAsync(Fr1, Token);
        await site.SettleAsync(Token);

        var held = Assert.Single(site.Bus.Published.OfType<HostTransportHeldBack>());
        Assert.Equal((C2, W2, HostWaitingReason.DestinationNotAccepting), (held.Command, held.Work, held.Reason));
        Assert.Contains("FR0001", held.Detail, StringComparison.Ordinal);
        var released = Assert.Single(site.Bus.Published.OfType<HostTransportReleased>());
        Assert.Equal((C2, W2), (released.Command, released.Work));
        Assert.Contains("FR0001", released.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 待っているあいだに同じコマンドIDの頼みが届いたら前の答えを返し2つめは作らない()
    {
        using var site = await ConnectedAsync(Fr1);
        await site.Link.ReportProcessingFinishedAsync(Fr1, new WorkId("W-0"), Token); // FR0001 は、知らせを送る装置（受け入れできるとは、知らせていない）
        Assert.Equal(WaitingForDestination, await site.Link.RequestTransportAsync(ToFr1(C1, W1), Token));

        Assert.Equal(WaitingForDestination, await site.Link.RequestTransportAsync(ToFr1(C1, W1), Token));
        Assert.Equal(new HostRequestRefused(HostRequestRefusal.CommandIdReused), await site.Link.RequestTransportAsync(ToFr1(C1, W2), Token));
        Assert.Equal(new HostRequestRefused(HostRequestRefusal.AlreadyInTransport), await site.Link.RequestTransportAsync(ToFr1(C2, W1), Token)); // 待っている頼みも、運ぶ搬送に数える
        await site.SettleAsync(Token);

        Assert.Single(site.Link.HeldBack());
        Assert.Equal(2, ProgressOf(site, C1).Count);
        Assert.Empty(site.Dispatching.Orders);
    }

    [Fact]
    public async Task 待っている頼みは取りやめられ取りやめたあとに知らせが来ても運ばない()
    {
        using var site = await ConnectedAsync(Fr1);
        await site.Link.ReportProcessingFinishedAsync(Fr1, new WorkId("W-0"), Token);
        await site.Link.RequestTransportAsync(ToFr1(C1, W1), Token);

        var canceled = await site.Link.CancelAsync(C1, Token);
        var again = await site.Link.CancelAsync(C1, Token);
        await site.Link.ReportDeviceAcceptingAsync(Fr1, Token);
        await site.SettleAsync(Token);

        Assert.Equal((HostCancelResult.Canceled, HostCancelResult.NotCancelable), (canceled, again));
        Assert.Equal(Progress(C1, HostTransportProgress.Canceled), ProgressOf(site, C1)[^1]);
        Assert.Empty(site.Dispatching.Orders);
        Assert.Empty(site.Dispatching.Canceled); // 配車には頼んでいないので、配車の取りやめも頼まない
        Assert.Empty(site.Link.Transports());
        Assert.Equal(HostDeviceCondition.Heard(HostHeardSignals.Both, true, [], [new WorkId("W-0")]), ConditionOf(site, Fr1)); // 知らせは、使わないまま残る
        Assert.Equal(WaitingForDestination, await site.Link.RequestTransportAsync(ToFr1(C1, W1), Token)); // 同じコマンド ID には、前の答え
        Assert.Empty(site.Dispatching.Orders);
    }

    [Fact]
    public async Task 画面からは待たせている頼みだけを取りやめられ取りやめたと上位へ報告する()
    {
        using var site = await ConnectedAsync();
        await site.Link.ReportDeviceAcceptingAsync(Fr1, Token);
        await site.Link.RequestTransportAsync(ToFr1(C1, W1), Token); // 知らせを押さえて、配車へ頼んだ
        await site.Link.RequestTransportAsync(ToFr1(C2, W2), Token); // 待たせている

        var notHeld = await site.Link.CancelHeldAsync(C1, Token); // もう配車へ頼んだ頼みは、この口では取りやめない（搬送の番号で取りやめる）
        var canceled = await site.Link.CancelHeldAsync(C2, Token);
        var again = await site.Link.CancelHeldAsync(C2, Token); // もう終わった
        var unknown = await site.Link.CancelHeldAsync(C3, Token);
        await site.SettleAsync(Token);

        Assert.Equal(
            (HostHeldCancelResult.NotHeld, HostHeldCancelResult.Canceled, HostHeldCancelResult.NotHeld, HostHeldCancelResult.UnknownCommand),
            (notHeld, canceled, again, unknown));
        Assert.Equal(Progress(C2, HostTransportProgress.Canceled), ProgressOf(site, C2)[^1]);
        Assert.Equal(Progress(C1, HostTransportProgress.Accepted), ProgressOf(site, C1)[^1]); // 配車へ頼んだ頼みは、そのまま
        Assert.Empty(site.Dispatching.Canceled); // 配車には頼んでいないので、配車の取りやめも頼まない
        Assert.Empty(site.Link.HeldBack());
        Assert.Equal(C1, Assert.Single(site.Link.Transports()).Command);

        // 取りやめたワークは、搬送元に置いたまま。上位は、新しいコマンド ID で頼み直せる
        Assert.Equal(new OnLoader(Ld1), site.Ledger.Works().Single(w => w.Id == W2).Location);
        Assert.Equal(WaitingForDestination, await site.Link.RequestTransportAsync(ToFr1(C3, W2), Token));
    }

    [Fact]
    public async Task スタンダードでは待たせている頼みがないので画面からの取りやめは待たせていないと答える()
    {
        using var site = await HostLinkSite.CreateAsync(Token);
        await site.Link.RequestTransportAsync(ToFr1(C1, W1), Token);

        Assert.Equal(HostHeldCancelResult.NotHeld, await site.Link.CancelHeldAsync(C1, Token));
        Assert.Equal(HostHeldCancelResult.UnknownCommand, await site.Link.CancelHeldAsync(C2, Token));
        Assert.Empty(site.Dispatching.Canceled);
    }

    [Fact]
    public async Task 待っているワークが外へ出たら頼みを取りやめたと報告する()
    {
        using var site = await ConnectedAsync(Fr1);
        await site.Link.ReportProcessingFinishedAsync(Fr1, new WorkId("W-0"), Token);
        await site.Link.RequestTransportAsync(ToFr1(C1, W1), Token);

        Assert.Equal(HostTakenOutResult.Removed, await site.Link.ReportTakenOutAsync(W1, Token));
        await site.SettleAsync(Token);

        Assert.Equal(Progress(C1, HostTransportProgress.Canceled), ProgressOf(site, C1)[^1]);
        Assert.Empty(site.Link.Transports());
        Assert.Empty(site.Dispatching.Canceled);
    }

    [Fact]
    public async Task 運転が停止でも装置を待つわけを先に知らせ知らせが来たら配車へ頼んで停止で待っていると報告する()
    {
        using var site = await ConnectedAsync(Fr1);
        site.Dispatching.IsRunning = false;
        await site.Link.ReportProcessingFinishedAsync(Fr1, new WorkId("W-0"), Token);

        Assert.Equal(WaitingForDestination, await site.Link.RequestTransportAsync(ToFr1(C1, W1), Token));
        await site.Link.ReportDeviceAcceptingAsync(Fr1, Token);
        await site.SettleAsync(Token);

        Assert.Single(site.Dispatching.Orders);
        Assert.Equal(
            [
                Progress(C1, HostTransportProgress.Accepted),
                Progress(C1, HostTransportProgress.Waiting, HostWaitingReason.DestinationNotAccepting),
                Progress(C1, HostTransportProgress.Waiting, HostWaitingReason.OperationStopped),
            ],
            ProgressOf(site, C1));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task 知らせを押さえた搬送が運ばずに終わったら知らせは次に待っている頼みが使う(bool interrupted)
    {
        using var site = await ConnectedAsync();
        await site.Link.ReportDeviceAcceptingAsync(Fr1, Token);
        await site.Link.RequestTransportAsync(ToFr1(C1, W1), Token);
        Assert.Equal(WaitingForDestination, await site.Link.RequestTransportAsync(ToFr1(C2, W2), Token));

        if (interrupted)
        {
            await site.PublishAsync(new TransportInterrupted(site.Metadata(T1), T1, HostLinkTransports.WorkRequester), Token);
        }
        else
        {
            await site.PublishAsync(new TransportCanceled(site.Metadata(T1), T1, HostLinkTransports.WorkRequester, Agv1, Loaded: false), Token);
        }

        Assert.Equal(2, site.Dispatching.Orders.Count);
        Assert.Equal(Progress(C2, HostTransportProgress.Accepted), ProgressOf(site, C2)[^1]);
        Assert.Equal(HostDeviceCondition.Heard(HostHeardSignals.AcceptanceOnly, true, [], []), ConditionOf(site, Fr1)); // 知らせは、2個めが押さえている
        Assert.Equal(WaitingForDestination, await site.Link.RequestTransportAsync(ToFr1(C3, new WorkId("W-3")), Token)); // 3個めは、次の知らせを待つ
    }

    [Fact]
    public async Task 知らせの前に頼んだ搬送が降ろし終えたらまだ使っていない知らせを使い切る()
    {
        using var site = await ConnectedAsync();
        await site.Link.RequestTransportAsync(ToFr1(C1, W1), Token); // まだ、知らせを一度も受けていない
        await site.Link.ReportDeviceAcceptingAsync(Fr1, Token);

        await CarryAsync(site, T1, W1, "loader:LD0001", "device:FR0001");

        Assert.Equal(HostDeviceCondition.Heard(HostHeardSignals.AcceptanceOnly, false, [W1], []), ConditionOf(site, Fr1));
        Assert.Equal(WaitingForDestination, await site.Link.RequestTransportAsync(ToFr1(C2, W2), Token));
    }

    [Fact]
    public async Task 知らせが重なっても遅れて届いても覚えは崩れない()
    {
        using var site = await ConnectedAsync();
        var unknownDevice = new DeviceSerialNumber("XX0001");

        Assert.Equal(HostSignalResult.Recorded, await site.Link.ReportDeviceAcceptingAsync(Fr1, Token));
        Assert.Equal(HostSignalResult.AlreadyRecorded, await site.Link.ReportDeviceAcceptingAsync(Fr1, Token));
        Assert.Equal(HostSignalResult.NotWorkEquipment, await site.Link.ReportDeviceAcceptingAsync(unknownDevice, Token));
        Assert.Equal(HostSignalResult.NotWorkEquipment, await site.Link.ReportProcessingFinishedAsync(unknownDevice, W1, Token));
        Assert.Equal(HostSignalResult.NotWorkEquipment, await site.Link.ReportLoaderAcceptingAsync(new LoaderSerialNumber("LD0009"), Token));

        // 1個めを FR0001 へ運び、加工が終わって、DC0001 へ運び出す
        await site.Link.RequestTransportAsync(ToFr1(C1, W1), Token);
        await CarryAsync(site, T1, W1, "loader:LD0001", "device:FR0001");
        Assert.Equal(HostSignalResult.Recorded, await site.Link.ReportProcessingFinishedAsync(Fr1, W1, Token));
        Assert.Equal(HostSignalResult.AlreadyRecorded, await site.Link.ReportProcessingFinishedAsync(Fr1, W1, Token));
        Assert.Equal(Carried, await site.Link.RequestTransportAsync(Fr1ToDc1(C2, W1), Token));
        await CarryAsync(site, T2, W1, "device:FR0001", "device:DC0001");

        // 運び出したあとに遅れて届いた「加工が終わった」は、覚えない（記録では、その装置の上にない）
        Assert.Equal(HostSignalResult.WorkNotThere, await site.Link.ReportProcessingFinishedAsync(Fr1, W1, Token));
        Assert.Equal(HostDeviceCondition.Heard(HostHeardSignals.Both, false, [], []), ConditionOf(site, Fr1));

        // このシステムがまだ知らないワークの「加工が終わった」は、覚えておく（上位が、あとから、その装置から運ぶ頼みを出す）
        Assert.Equal(HostSignalResult.Recorded, await site.Link.ReportProcessingFinishedAsync(Fr1, W2, Token));
        Assert.Equal(HostDeviceCondition.Heard(HostHeardSignals.Both, false, [], [W2]), ConditionOf(site, Fr1));
        var request = new HostWorkTransportRequest(C3, W2, WorkAcceptor.Device(Dc1)) { Source = HostRequestedSource.At(WorkAcceptor.Device(Fr1)) };
        Assert.Equal(Carried, await site.Link.RequestTransportAsync(request, Token));
    }

    [Fact]
    public async Task ローダーの知らせは覚えるだけでワークの記録も所在も変えず搬送も待たせない()
    {
        using var site = await ConnectedAsync();

        Assert.Equal(HostSignalResult.Recorded, await site.Link.ReportEnteredAsync(Ld1, ReadWorkId.Of(W1), Token));
        Assert.Equal(HostSignalResult.AlreadyRecorded, await site.Link.ReportEnteredAsync(Ld1, ReadWorkId.Of(W1), Token));
        Assert.Equal(HostSignalResult.Recorded, await site.Link.ReportEnteredAsync(Ld1, ReadWorkId.Of(W2), Token));
        Assert.Equal(HostSignalResult.AlreadyRecorded, await site.Link.ReportEnteredAsync(Ld1, ReadWorkId.Unreadable, Token)); // 読めなかった ID は、覚えない
        await site.SettleAsync(Token);

        Assert.Empty(site.Ledger.Works()); // 記録を作るのは、上位の頼み
        Assert.Empty(site.Delivered); // 上位へも、何も報告しない
        Assert.Equal(HostLoaderCondition.Heard(false, [W1, W2]), ConditionOf(site, Ld1));

        // ローダーが搬送元でも搬送先でも、待たせない（「出庫を受け入れできる」と知らせていなくても）
        Assert.Equal(Carried, await site.Link.RequestTransportAsync(ToFr1(C1, W1), Token));
        await CarryAsync(site, T1, W1, "loader:LD0001", "device:FR0001");
        Assert.Equal(HostLoaderCondition.Heard(false, [W2]), ConditionOf(site, Ld1)); // 運び出したワークは、ローダーの上のものから外す
        Assert.Equal(Carried, await site.Link.RequestTransportAsync(new HostWorkTransportRequest(C2, W1, WorkAcceptor.Loader(Ld1)), Token));

        // 「出庫を受け入れできる」は覚え、出庫し終えたら使い切る
        Assert.Equal(HostSignalResult.Recorded, await site.Link.ReportLoaderAcceptingAsync(Ld1, Token));
        Assert.Equal(HostLoaderCondition.Heard(true, [W2]), ConditionOf(site, Ld1));
        await CarryAsync(site, T2, W1, "device:FR0001", "loader:LD0001");
        Assert.Equal(HostLoaderCondition.Heard(false, [W2]), ConditionOf(site, Ld1));

        // 「取り出された」は、ローダーの上のものから外すだけ（ワークの記録は、上位の「外へ出た」の知らせで外す）
        Assert.Equal(HostSignalResult.Recorded, await site.Link.ReportTakenOutAsync(Ld1, W2, Token));
        Assert.Equal(HostSignalResult.AlreadyRecorded, await site.Link.ReportTakenOutAsync(Ld1, W1, Token));
        Assert.Equal(HostLoaderCondition.Heard(false, []), ConditionOf(site, Ld1));
        Assert.Equal(new OnLoader(Ld1), Assert.Single(site.Ledger.Works()).Location);
    }

    [Fact]
    public async Task 再起動しても装置の知らせの覚えは残り待たせていた頼みは中断したと報告する()
    {
        var first = await ConnectedAsync();
        await first.Link.ReportDeviceAcceptingAsync(Fr1, Token);
        await first.Link.ReportProcessingFinishedAsync(Dc1, W9, Token);
        await first.Link.RequestTransportAsync(ToFr1(C1, W1), Token); // FR0001 の知らせを押さえて、配車へ頼んだ
        Assert.Equal(WaitingForDestination, await first.Link.RequestTransportAsync(ToFr1(C2, W2), Token)); // 待たせている
        await first.SettleAsync(Token);
        first.Dispose();

        using var site = await HostLinkSite.RestartAsync(first, Token);
        await site.SettleAsync(Token);

        Assert.Equal(Progress(C1, HostTransportProgress.Interrupted), ProgressOf(site, C1)[^1]);
        Assert.Equal(Progress(C2, HostTransportProgress.Interrupted), ProgressOf(site, C2)[^1]);
        Assert.Empty(site.Link.Transports());
        Assert.Equal(WaitingForDestination, await site.Link.RequestTransportAsync(ToFr1(C2, W2), Token)); // 同じコマンド ID には、前の答え（2度運ばない）
        Assert.Empty(site.Dispatching.Orders);

        // 覚えは残る。押さえていた知らせは、まだ使っていないに戻る
        Assert.Equal(HostDeviceCondition.Heard(HostHeardSignals.AcceptanceOnly, true, [], []), ConditionOf(site, Fr1)); // 受けたことのある知らせの種類も、残る
        Assert.Equal(HostDeviceCondition.Heard(HostHeardSignals.WorkOnly, false, [], [W9]), ConditionOf(site, Dc1));
        Assert.Equal(Carried, await site.Link.RequestTransportAsync(ToFr1(C3, W1), Token));
        Assert.Equal(WaitingForDestination, await site.Link.RequestTransportAsync(ToFr1(new HostCommandId("C-4"), new WorkId("W-4")), Token));
    }

    [Fact]
    public async Task スタンダードでは装置とローダーの知らせを受けず残っていた覚えがあっても待たせない()
    {
        var connected = await ConnectedAsync();
        await connected.Link.ReportProcessingFinishedAsync(Fr1, new WorkId("W-0"), Token); // FR0001 は、受け入れできると知らせていない
        connected.Dispose();

        using var site = await HostLinkSite.RestartAsync(connected, Token, HostLinkMode.Standard);

        Assert.Equal(HostSignalResult.NotWatching, await site.Link.ReportDeviceAcceptingAsync(Fr1, Token));
        Assert.Equal(HostSignalResult.NotWatching, await site.Link.ReportProcessingFinishedAsync(Fr1, W1, Token));
        Assert.Equal(HostSignalResult.NotWatching, await site.Link.ReportLoaderAcceptingAsync(Ld1, Token));
        Assert.Equal(HostSignalResult.NotWatching, await site.Link.ReportEnteredAsync(Ld1, ReadWorkId.Of(W1), Token));
        Assert.Equal(HostSignalResult.NotWatching, await site.Link.ReportTakenOutAsync(Ld1, W1, Token));
        Assert.Equal(HostEquipmentWatch.Nothing, site.Link.EquipmentWatch());
        Assert.Equal(Carried, await site.Link.RequestTransportAsync(ToFr1(C1, W1), Token));
        Assert.Single(site.Dispatching.Orders);
    }

    [Fact]
    public async Task 待たせていた頼みを配車へ頼めなければ待たせたままにして次の知らせでやり直す()
    {
        using var site = await ConnectedAsync(Fr1);
        await site.Link.ReportProcessingFinishedAsync(Fr1, new WorkId("W-0"), Token);
        await site.Link.RequestTransportAsync(ToFr1(C1, W1), Token);
        site.Dispatching.FailRequests = true;

        await Assert.ThrowsAsync<IOException>(() => site.Link.ReportDeviceAcceptingAsync(Fr1, Token));
        await site.SettleAsync(Token);

        Assert.Single(site.Link.HeldBack()); // 待たせたまま
        Assert.Equal(HostDeviceCondition.Heard(HostHeardSignals.Both, true, [], [new WorkId("W-0")]), ConditionOf(site, Fr1)); // 知らせは覚えた

        site.Dispatching.FailRequests = false;
        Assert.Equal(HostSignalResult.AlreadyRecorded, await site.Link.ReportDeviceAcceptingAsync(Fr1, Token)); // 重なった知らせでも、待たせている頼みを見直す
        Assert.Single(site.Dispatching.Orders);
        Assert.Empty(site.Link.HeldBack());
    }

    // ---- 待たせる期限（頼みを受けた時刻から数える。過ぎたら、スタンダードと同じに運ぶ） ----

    private static readonly TimeSpan HoldLimit = HostLinkSite.HoldSettings.HoldLimit;

    /// <summary>FR0001 の「受け入れできる」を C-1（W-1）が押さえて運び、C-2（W-2）は、次の知らせを待っている。</summary>
    private static async Task<HostLinkSite> OneCarriedOneHeldAsync()
    {
        var site = await ConnectedAsync();
        Assert.Equal(HostSignalResult.Recorded, await site.Link.ReportDeviceAcceptingAsync(Fr1, Token));
        Assert.Equal(Carried, await site.Link.RequestTransportAsync(ToFr1(C1, W1), Token));
        Assert.Equal(WaitingForDestination, await site.Link.RequestTransportAsync(ToFr1(C2, W2), Token));
        await site.SettleAsync(Token);
        return site;
    }

    private static IReadOnlyList<HostTransportReleased> ReleasedOf(HostLinkSite site)
    {
        lock (site.Bus.Published)
        {
            return [.. site.Bus.Published.OfType<HostTransportReleased>()];
        }
    }

    [Fact]
    public async Task 待たせる期限を過ぎたら知らせを待たずに配車へ頼み上位へ警報と進み具合を報告してわけを知らせる()
    {
        using var site = await OneCarriedOneHeldAsync();

        // 期限の前は、待ち続ける
        site.Time.Advance(HoldLimit - TimeSpan.FromSeconds(1));
        await site.SettleAsync(Token);
        Assert.Single(site.Dispatching.Orders);
        Assert.Single(site.Link.HeldBack());

        // 期限ちょうど：スタンダードと同じに、配車へ頼む
        site.Time.Advance(TimeSpan.FromSeconds(1));
        await site.SettleAsync(Token);

        Assert.Equal(2, site.Dispatching.Orders.Count);
        Assert.Equal("device:FR0001", site.Dispatching.Orders[1].Order.DestinationEndpoint);
        Assert.Empty(site.Link.HeldBack());
        Assert.Equal(
            [Progress(C2, HostTransportProgress.Accepted), Progress(C2, HostTransportProgress.Waiting, HostWaitingReason.DestinationNotAccepting), Progress(C2, HostTransportProgress.Accepted)],
            ProgressOf(site, C2));
        var alarm = Assert.Single(site.Delivered.OfType<HostAlarmReport>());
        Assert.Equal(HostAlarm.HoldLimitPassed, alarm.Alarm);
        Assert.Contains("C-2", alarm.Detail, StringComparison.Ordinal);
        Assert.Contains("FR0001", alarm.Detail, StringComparison.Ordinal);

        // 警報は、待ちが解けた進み具合より先に届く
        var contents = site.Delivered.ToList();
        Assert.True(contents.IndexOf(alarm) < contents.LastIndexOf(Progress(C2, HostTransportProgress.Accepted)));

        // 判断のわけ（期限を過ぎた）を、イベントで知らせる（組み立てが、ログと画面のメッセージに出す）
        var released = Assert.Single(ReleasedOf(site));
        Assert.Equal((C2, W2, HostReleaseBasis.HoldLimitPassed), (released.Command, released.Work, released.Basis));
        Assert.Contains("期限", released.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 期限のタイマーがわずかに早く鳴り見直しているあいだに期限を過ぎても頼みを取り残さない()
    {
        var early = TimeSpan.FromMicroseconds(100);
        using var site = await ConnectedAsync();
        site.Time.EarlyBy = early;
        Assert.Equal(HostSignalResult.Recorded, await site.Link.ReportDeviceAcceptingAsync(Fr1, Token));
        Assert.Equal(Carried, await site.Link.RequestTransportAsync(ToFr1(C1, W1), Token));
        Assert.Equal(WaitingForDestination, await site.Link.RequestTransportAsync(ToFr1(C2, W2), Token));
        await site.SettleAsync(Token);

        // 期限のわずかに前に鳴る。「まだ期限の前」と判断してから、次のタイマーを掛けるまでに、期限を過ぎる（時刻は、見るたびに進む）
        site.Time.AutoAdvanceAmount = early;
        site.Time.Advance(HoldLimit - early);
        await site.SettleAsync(Token);

        Assert.Equal(2, site.Dispatching.Orders.Count);
        Assert.Empty(site.Link.HeldBack());
        Assert.Equal(HostReleaseBasis.HoldLimitPassed, Assert.Single(ReleasedOf(site)).Basis);
    }

    [Fact]
    public async Task 知らせが来て運ぶことにした頼みは知らせで運んだと知らせ警報は報告しない()
    {
        using var site = await OneCarriedOneHeldAsync();
        await CarryAsync(site, T1, W1, "loader:LD0001", "device:FR0001");

        Assert.Equal(HostSignalResult.Recorded, await site.Link.ReportDeviceAcceptingAsync(Fr1, Token));
        await site.SettleAsync(Token);

        Assert.Equal(HostReleaseBasis.SignalsReady, Assert.Single(ReleasedOf(site)).Basis);
        Assert.Empty(site.Delivered.OfType<HostAlarmReport>());

        // 期限の時刻が来ても、もう運んでいるので、何も起きない（古いタイマーが鳴っても崩れない）
        site.Time.Advance(HoldLimit);
        await site.SettleAsync(Token);
        Assert.Equal(2, site.Dispatching.Orders.Count);
        Assert.Empty(site.Delivered.OfType<HostAlarmReport>());
    }

    [Fact]
    public async Task 期限の前に取りやめた頼みは期限が来ても運ばない()
    {
        using var site = await OneCarriedOneHeldAsync();
        Assert.Equal(HostCancelResult.Canceled, await site.Link.CancelAsync(C2, Token));

        site.Time.Advance(HoldLimit + TimeSpan.FromMinutes(1));
        await site.SettleAsync(Token);

        Assert.Single(site.Dispatching.Orders);
        Assert.Empty(site.Delivered.OfType<HostAlarmReport>());
        Assert.Empty(ReleasedOf(site));
    }

    [Fact]
    public async Task 期限はそれぞれの頼みを受けた時刻から数え先に受けた頼みから運ぶ()
    {
        using var site = await OneCarriedOneHeldAsync();
        site.Time.Advance(TimeSpan.FromMinutes(10));
        Assert.Equal(WaitingForDestination, await site.Link.RequestTransportAsync(ToFr1(C3, W9), Token)); // 10 分あとに受けた
        await site.SettleAsync(Token);

        site.Time.Advance(HoldLimit - TimeSpan.FromMinutes(10)); // C-2 の期限
        await site.SettleAsync(Token);
        Assert.Equal(2, site.Dispatching.Orders.Count);
        Assert.Equal(C3, Assert.Single(site.Link.HeldBack()).Command);

        site.Time.Advance(TimeSpan.FromMinutes(10)); // C-3 の期限
        await site.SettleAsync(Token);
        Assert.Equal(3, site.Dispatching.Orders.Count);
        Assert.Empty(site.Link.HeldBack());
        Assert.Equal([C2, C3], ReleasedOf(site).Select(r => r.Command));
    }

    [Fact]
    public async Task 期限で運んだ搬送は知らせを押さえず降ろし終えたらだれも押さえていない知らせを使い切る()
    {
        using var site = await OneCarriedOneHeldAsync();
        site.Time.Advance(HoldLimit);
        await site.SettleAsync(Token);
        var overdue = site.Dispatching.Orders[1].Id; // 期限で運んだ C-2 の搬送

        // C-1 が降ろし終えた：C-1 が押さえていた知らせを使い切る
        await CarryAsync(site, T1, W1, "loader:LD0001", "device:FR0001");
        Assert.Equal(HostDeviceCondition.Heard(HostHeardSignals.AcceptanceOnly, false, [W1], []), ConditionOf(site, Fr1));

        // 装置が、また「受け入れできる」と知らせた（だれも押さえていない）。期限で運んだ C-2 が降ろし終えたら、その知らせを使い切る
        Assert.Equal(HostSignalResult.Recorded, await site.Link.ReportDeviceAcceptingAsync(Fr1, Token));
        await CarryAsync(site, overdue, W2, "loader:LD0001", "device:FR0001");

        Assert.Equal(HostDeviceCondition.Heard(HostHeardSignals.AcceptanceOnly, false, [W1, W2], []), ConditionOf(site, Fr1));
    }

    [Fact]
    public async Task 期限で運んだ搬送が運ばずに終わってもほかの搬送が押さえた知らせは手放さない()
    {
        using var site = await OneCarriedOneHeldAsync();
        site.Time.Advance(HoldLimit);
        await site.SettleAsync(Token);
        var overdue = site.Dispatching.Orders[1].Id;
        Assert.Equal(WaitingForDestination, await site.Link.RequestTransportAsync(ToFr1(C3, W9), Token)); // 次の知らせを待つ

        await site.PublishAsync(new TransportCanceled(site.Metadata(overdue), overdue, HostLinkTransports.WorkRequester, Agv1, Loaded: false), Token);

        // 知らせは、C-1 が押さえたまま。C-3 は、待ち続ける
        Assert.Equal(C3, Assert.Single(site.Link.HeldBack()).Command);
        Assert.Equal(2, site.Dispatching.Orders.Count);
    }

    [Fact]
    public async Task 運転が停止のあいだに期限を過ぎたら配車へ頼んで停止で待っていると報告する()
    {
        using var site = await OneCarriedOneHeldAsync();
        site.Dispatching.IsRunning = false;

        site.Time.Advance(HoldLimit);
        await site.SettleAsync(Token);

        Assert.Equal(2, site.Dispatching.Orders.Count);
        Assert.Equal(Progress(C2, HostTransportProgress.Waiting, HostWaitingReason.OperationStopped), ProgressOf(site, C2)[^1]);
        Assert.Equal(HostAlarm.HoldLimitPassed, Assert.Single(site.Delivered.OfType<HostAlarmReport>()).Alarm);
    }

    [Fact]
    public async Task 期限を過ぎた頼みを配車へ頼めなければ待たせたままにして失敗を伝え次の見直しでやり直す()
    {
        using var site = await OneCarriedOneHeldAsync();
        List<string> failures = [];
        site.Link.AttachTimerFailures((work, _) =>
        {
            failures.Add(work);
            return Task.CompletedTask;
        });
        site.Dispatching.FailRequests = true;

        site.Time.Advance(HoldLimit);
        await site.SettleAsync(Token);

        Assert.Single(site.Link.HeldBack()); // 待たせたまま
        Assert.Single(failures);
        Assert.Empty(site.Delivered.OfType<HostAlarmReport>()); // 運んでいないので、まだ報告しない

        site.Dispatching.FailRequests = false;
        Assert.Equal(HostSignalResult.Recorded, await site.Link.ReportLoaderAcceptingAsync(Ld1, Token)); // 次の見直し（どの知らせでも）
        await site.SettleAsync(Token);

        Assert.Equal(2, site.Dispatching.Orders.Count);
        Assert.Empty(site.Link.HeldBack());
        Assert.Equal(HostAlarm.HoldLimitPassed, Assert.Single(site.Delivered.OfType<HostAlarmReport>()).Alarm);
    }

    [Fact]
    public async Task 再起動で待たせていた頼みは期限にかかわらず中断したと報告して終わりにする()
    {
        var before = await OneCarriedOneHeldAsync();
        before.Time.Advance(HoldLimit - TimeSpan.FromMinutes(1));
        before.Dispose();

        using var site = await HostLinkSite.RestartAsync(before, Token);
        site.Time.Advance(TimeSpan.FromMinutes(5));
        await site.SettleAsync(Token);

        Assert.Equal(Progress(C2, HostTransportProgress.Interrupted), ProgressOf(site, C2)[^1]);
        Assert.Empty(site.Dispatching.Orders); // 再起動のあとは、運ばない
        Assert.Empty(site.Delivered.OfType<HostAlarmReport>());
    }
}
