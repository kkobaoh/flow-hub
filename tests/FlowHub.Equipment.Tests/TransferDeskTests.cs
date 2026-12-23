using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Application;
using FlowHub.Equipment.Contracts;
using FlowHub.Traffic.Contracts;
using Microsoft.Extensions.Time.Testing;

namespace FlowHub.Equipment.Tests;

/// <summary>
/// 受け渡しの窓口（通信の口）のテスト。許可を覚えてから相手へ送り、完了を受けたら、許可を出した要求元へイベントで届ける。
/// 1つの搬送には、積むと降ろすの2回の受け渡しがあるので、搬送と向きの組で覚える。
/// </summary>
public class TransferDeskTests
{
    private static readonly TransportId T1 = new(1);
    private static readonly TransferPartner Device = TransferPartner.Device(new DeviceSerialNumber("FR0001"));
    private static readonly TransferPartner Loader = TransferPartner.Loader(new LoaderSerialNumber("LD0001"));

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private sealed record Contents(string Value) : TransferContents;

    private sealed record Items(string Value) : TransferredItems;

    private static readonly DateTimeOffset Now = new(2026, 12, 9, 9, 0, 0, TimeSpan.Zero);

    private static (TransferDesk Desk, RecordingGateway Gateway, RecordingPublisher Events) Setup()
    {
        var gateway = new RecordingGateway();
        var events = new RecordingPublisher();
        return (new TransferDesk(gateway, events, new FakeTimeProvider(Now)), gateway, events);
    }

    [Fact]
    public async Task 許可を送る時間の上限は呼ぶ側が決めトークンをそのまま相手への口に渡す()
    {
        var (desk, gateway, _) = Setup();
        using var timeout = new CancellationTokenSource(); // 呼ぶ側（消耗品の管理、ワークの管理）が、時間切れ付きで作る

        await desk.GrantAsync("works", Loader, T1, TransferSide.Load, new Contents("W-1"), timeout.Token);

        Assert.Equal(timeout.Token, Assert.Single(gateway.Tokens)); // 受け渡しの窓口は、時間を決めない（2026-12-21）
    }

    [Fact]
    public async Task 許可を相手へ送り完了を許可を出した要求元へ届ける()
    {
        var (desk, gateway, events) = Setup();

        await desk.GrantAsync("works", Loader, T1, TransferSide.Load, new Contents("W-1"), Token);
        var result = await desk.ReportTransferCompletedAsync(T1, TransferSide.Load, new Items("W-1"), Token);

        Assert.Equal((Loader, T1, TransferSide.Load, (TransferContents)new Contents("W-1")), Assert.Single(gateway.Grants));
        Assert.Equal(TransferReportResult.Delivered, result);
        var reported = Assert.Single(events.Published.OfType<TransferReported>());
        Assert.Equal((T1, "works", Loader, TransferSide.Load, (TransferredItems)new Items("W-1")), (reported.Transport, reported.Requester, reported.Partner, reported.Side, reported.Transferred));
    }

    [Fact]
    public async Task 積むと降ろすは別々に覚え重なった完了は届け先へ届け直し許可していない完了は届けない()
    {
        var (desk, _, events) = Setup();
        await desk.GrantAsync("consumables", Loader, T1, TransferSide.Load, new Contents("x"), Token);
        await desk.ReportTransferCompletedAsync(T1, TransferSide.Load, new Items("x"), Token);
        await desk.GrantAsync("consumables", Device, T1, TransferSide.Unload, new Contents("x"), Token);

        var again = await desk.ReportTransferCompletedAsync(T1, TransferSide.Load, new Items("x"), Token);
        var unload = await desk.ReportTransferCompletedAsync(T1, TransferSide.Unload, new Items("x"), Token);
        var notGranted = await desk.ReportTransferCompletedAsync(new TransportId(9), TransferSide.Load, new Items("x"), Token);

        Assert.Equal((TransferReportResult.Redelivered, TransferReportResult.Delivered, TransferReportResult.NotGranted), (again, unload, notGranted));
        Assert.Equal(
            [(TransferSide.Load, "consumables"), (TransferSide.Load, "consumables"), (TransferSide.Unload, "consumables")],
            events.Published.OfType<TransferReported>().Select(e => (e.Side, e.Requester))); // 重なった積み込みの完了も、届け先へ届け直す（届け先が重なりを捨てる）
    }

    [Fact]
    public async Task 送れなかったら例外をそのまま伝え許可は残して完了が届けば届ける()
    {
        var (desk, gateway, events) = Setup();
        gateway.Fail = true;

        await Assert.ThrowsAsync<IOException>(() => desk.GrantAsync("works", Device, T1, TransferSide.Unload, new Contents("W-1"), Token));
        var result = await desk.ReportTransferCompletedAsync(T1, TransferSide.Unload, new Items("W-1"), Token);

        Assert.Equal(TransferReportResult.Delivered, result);
        Assert.Single(events.Published.OfType<TransferReported>());
    }

    [Fact]
    public async Task 搬送を取りやめたら許可を忘れあとから届いた完了は届けない()
    {
        var (desk, _, events) = Setup();
        await desk.GrantAsync("works", Device, T1, TransferSide.Unload, new Contents("W-1"), Token);

        await desk.OnTransportCanceledAsync(new TransportCanceled(EventMetadata.CreateRoot("transport:1", new FakeTimeProvider(Now)), T1, "works", new AgvSerialNumber("AG0001"), Loaded: true, CargoLost: true), Token);
        var result = await desk.ReportTransferCompletedAsync(T1, TransferSide.Unload, new Items("W-1"), Token);

        Assert.Equal(TransferReportResult.NotGranted, result);
        Assert.Empty(events.Published.OfType<TransferReported>());
    }

    [Fact]
    public async Task 届けた完了は決めた件数まで覚えそれより古いものは忘れる()
    {
        var desk = new TransferDesk(new RecordingGateway(), new RecordingPublisher(), new FakeTimeProvider(Now)) { ReportedKept = 1 };
        var t2 = new TransportId(2);
        await desk.GrantAsync("works", Loader, T1, TransferSide.Load, new Contents("W-1"), Token);
        await desk.ReportTransferCompletedAsync(T1, TransferSide.Load, new Items("W-1"), Token);
        Assert.Equal(TransferReportResult.Redelivered, await desk.ReportTransferCompletedAsync(T1, TransferSide.Load, new Items("W-1"), Token));

        await desk.GrantAsync("works", Loader, t2, TransferSide.Load, new Contents("W-2"), Token);
        await desk.ReportTransferCompletedAsync(t2, TransferSide.Load, new Items("W-2"), Token);

        Assert.Equal(TransferReportResult.Redelivered, await desk.ReportTransferCompletedAsync(t2, TransferSide.Load, new Items("W-2"), Token));
        Assert.Equal(TransferReportResult.NotGranted, await desk.ReportTransferCompletedAsync(T1, TransferSide.Load, new Items("W-1"), Token)); // 古いほうは忘れた
    }

    [Fact]
    public async Task 完了が届かない許可も決めた件数まで覚えそれより古いものは忘れる()
    {
        using var desk = new TransferDesk(new RecordingGateway(), new RecordingPublisher(), new FakeTimeProvider(Now)) { GrantedKept = 2 };
        TransportId[] transports = [T1, new TransportId(2), new TransportId(3)];
        await desk.GrantAsync("works", Loader, transports[0], TransferSide.Load, new Contents("x"), Token);
        await desk.GrantAsync("works", Loader, transports[1], TransferSide.Load, new Contents("x"), Token);
        await desk.GrantAsync("works", Loader, transports[0], TransferSide.Load, new Contents("x"), Token); // 出し直したので、T1 がいちばん新しい

        await desk.GrantAsync("works", Loader, transports[2], TransferSide.Load, new Contents("x"), Token); // 3件めで、いちばん古い2番を忘れる

        Assert.Equal(TransferReportResult.Delivered, await desk.ReportTransferCompletedAsync(transports[0], TransferSide.Load, new Items("x"), Token));
        Assert.Equal(TransferReportResult.NotGranted, await desk.ReportTransferCompletedAsync(transports[1], TransferSide.Load, new Items("x"), Token));
        Assert.Equal(TransferReportResult.Delivered, await desk.ReportTransferCompletedAsync(transports[2], TransferSide.Load, new Items("x"), Token));
    }

    [Fact]
    public async Task 許可を出し直して届けた完了は新しい覚えとして古いものより後に忘れる()
    {
        using var desk = new TransferDesk(new RecordingGateway(), new RecordingPublisher(), new FakeTimeProvider(Now)) { ReportedKept = 2 };
        var t2 = new TransportId(2);
        var t3 = new TransportId(3);
        await GrantAndReportAsync(desk, T1);
        await GrantAndReportAsync(desk, t2);
        await GrantAndReportAsync(desk, T1); // 許可を出し直して、また完了が届いた（T1 がいちばん新しい）

        await GrantAndReportAsync(desk, t3); // 3件めで、いちばん古い t2 を忘れる

        Assert.Equal(TransferReportResult.Redelivered, await desk.ReportTransferCompletedAsync(T1, TransferSide.Load, new Items("x"), Token));
        Assert.Equal(TransferReportResult.Redelivered, await desk.ReportTransferCompletedAsync(t3, TransferSide.Load, new Items("x"), Token));
        Assert.Equal(TransferReportResult.NotGranted, await desk.ReportTransferCompletedAsync(t2, TransferSide.Load, new Items("x"), Token));
    }

    [Fact]
    public async Task 許可を出し直したまま完了が届いていない受け渡しは覚えの件数に数えない()
    {
        using var desk = new TransferDesk(new RecordingGateway(), new RecordingPublisher(), new FakeTimeProvider(Now)) { ReportedKept = 2 };
        var t2 = new TransportId(2);
        var t3 = new TransportId(3);
        await GrantAndReportAsync(desk, T1);
        await desk.GrantAsync("works", Loader, T1, TransferSide.Load, new Contents("x"), Token); // 出し直した（届けた覚えは消える）
        await GrantAndReportAsync(desk, t2);

        await GrantAndReportAsync(desk, t3); // 覚えは t2 と t3 の2件だけなので、どちらも忘れない

        Assert.Equal(TransferReportResult.Redelivered, await desk.ReportTransferCompletedAsync(t2, TransferSide.Load, new Items("x"), Token));
        Assert.Equal(TransferReportResult.Redelivered, await desk.ReportTransferCompletedAsync(t3, TransferSide.Load, new Items("x"), Token));
    }

    private static async Task GrantAndReportAsync(TransferDesk desk, TransportId transport)
    {
        await desk.GrantAsync("works", Loader, transport, TransferSide.Load, new Contents("x"), Token);
        Assert.Equal(TransferReportResult.Delivered, await desk.ReportTransferCompletedAsync(transport, TransferSide.Load, new Items("x"), Token));
    }

    [Fact]
    public async Task 完了のイベントには完了を受けた時刻と搬送の相関IDを入れる()
    {
        var time = new FakeTimeProvider(Now);
        var events = new RecordingPublisher();
        using var desk = new TransferDesk(new RecordingGateway(), events, time);
        await desk.GrantAsync("works", Loader, T1, TransferSide.Load, new Contents("W-1"), Token);
        time.Advance(TimeSpan.FromMinutes(3)); // 許可を出してから、完了が届くまで

        await desk.ReportTransferCompletedAsync(T1, TransferSide.Load, new Items("W-1"), Token);

        var reported = Assert.Single(events.Published.OfType<TransferReported>());
        Assert.Equal(Now.AddMinutes(3), reported.Metadata.OccurredAt);
        Assert.Equal($"transport:{T1}", reported.Metadata.CorrelationId);
    }

    [Fact]
    public async Task 同じ完了が同時に2つ届いたら1回届けてもう1回は届け直す()
    {
        for (var round = 0; round < 50; round++)
        {
            var events = new RecordingPublisher();
            using var desk = new TransferDesk(new RecordingGateway(), events, new FakeTimeProvider(Now));
            await desk.GrantAsync("works", Loader, T1, TransferSide.Load, new Contents("W-1"), Token);
            using var start = new Barrier(2);

            var results = await Task.WhenAll(
                Task.Run(() => ReportAfter(start, desk), Token),
                Task.Run(() => ReportAfter(start, desk), Token));

            Assert.Single(results, TransferReportResult.Delivered);
            Assert.Single(results, TransferReportResult.Redelivered);
            Assert.Equal(2, events.Published.OfType<TransferReported>().Count()); // 届け先が重なりを捨てる
        }

        static Task<TransferReportResult> ReportAfter(Barrier start, TransferDesk desk)
        {
            start.SignalAndWait(Token); // 2つを、できるだけ同時に始める
            return desk.ReportTransferCompletedAsync(T1, TransferSide.Load, new Items("W-1"), Token);
        }
    }
}