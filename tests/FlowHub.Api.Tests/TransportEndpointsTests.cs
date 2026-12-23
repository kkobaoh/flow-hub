using System.Net;
using FlowHub.Api.Composition;
using FlowHub.Consumables.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.HostLink.Contracts;
using FlowHub.Identity.Contracts;
using FlowHub.Map.Contracts;

namespace FlowHub.Api.Tests;

/// <summary>
/// 搬送の HTTP の窓口が、画面へ返す結果と、守り方のテスト（システムは起動せず、窓口だけを開く。<see cref="EndpointHost"/>）。
/// 進んでいる搬送の取りやめの結果は、上位の窓口（docs/host-protocol.md「2. 搬送を取りやめる」）と同じ言葉にそろえる（2026-12-16 に決定）。
/// </summary>
public sealed class TransportEndpointsTests
{
    [Theory]
    [InlineData(TransportCancelResult.Canceled, "canceled")]
    [InlineData(TransportCancelResult.Canceling, "stoppingAfterTransfer")] // 受け渡しを終えてから止める
    [InlineData(TransportCancelResult.Completing, "completingTransport")] // 最後まで終えて完了にする
    [InlineData(TransportCancelResult.NotCancelable, "notCancelable")]
    public void 取りやめの結果を上位の窓口と同じ言葉で返す(TransportCancelResult result, string expected)
    {
        Assert.Equal(expected, TransportEndpoints.CancelResultText(result));
    }

    [Fact]
    public void 知らない搬送の取りやめの結果はnotFound()
    {
        // 業務の断りは 200 と result（上位の窓口と同じ形。2026-12-21）
        Assert.Equal("notFound", TransportEndpoints.CancelResultText(TransportCancelResult.UnknownTransport));
    }

    private const string View = PermissionName.ViewTransports;
    private const string Operate = PermissionName.TransportCancel;

    [Fact]
    public async Task 中断した搬送のやり直しは配車の結果を返す()
    {
        var dispatching = new FakeDispatching { Interrupted = _ => InterruptedTransportResult.AgvNotReady };
        await using var host = await StartAsync(dispatching, View, Operate);

        var (status, body) = await host.PostAsync("/transports/5/retry");

        Assert.Equal((HttpStatusCode.OK, "agvNotReady"), (status, (string?)body!["result"]));
        Assert.Equal(["retry 5"], dispatching.Calls);
    }

    [Fact]
    public async Task 上位の頼みの搬送はやり直しを断り取りやめは受ける()
    {
        var dispatching = new FakeDispatching
        {
            Transports = [Listing(5, HostLinkTransports.WorkRequester)],
            Interrupted = _ => InterruptedTransportResult.Canceled,
        };
        await using var host = await StartAsync(dispatching, View, Operate);

        var retry = await host.PostAsync("/transports/5/retry");
        var cancel = await host.PostAsync("/transports/5/cancel-interrupted");

        Assert.Equal(("hostRequested", "canceled"), ((string?)retry.Body!["result"], (string?)cancel.Body!["result"]));
        Assert.Equal(["cancel 5"], dispatching.Calls); // やり直しは、配車へ頼まない
    }

    [Fact]
    public async Task 知らない中断した搬送はnotFound()
    {
        var dispatching = new FakeDispatching { Interrupted = id => throw new InvalidOperationException($"搬送 {id} はありません。") };
        await using var host = await StartAsync(dispatching, View, Operate);

        var (status, body) = await host.PostAsync("/transports/9/retry");

        Assert.Equal((HttpStatusCode.OK, "notFound"), (status, (string?)body!["result"]));
    }

    [Fact]
    public async Task コマンドIDのない待たせている頼みの取りやめは400()
    {
        await using var host = await StartAsync(new FakeDispatching(), View, Operate);

        var empty = await host.PostAsync("/transports/held/cancel", """{"commandId":" "}""");
        var known = await host.PostAsync("/transports/held/cancel", """{"commandId":"C-1"}""");

        Assert.Equal(HttpStatusCode.BadRequest, empty.Status);
        Assert.Equal("notHeld", (string?)known.Body!["result"]);
    }

    [Fact]
    public async Task ログインとパーミッションとトークンがそろわなければ配車へ頼まない()
    {
        var dispatching = new FakeDispatching { Interrupted = _ => InterruptedTransportResult.Resumed };
        await using var host = await StartAsync(dispatching, View, Operate);
        await using var viewer = await StartAsync(dispatching, View);
        await using var operatorWithoutView = await StartAsync(dispatching, Operate);

        Assert.Equal(HttpStatusCode.Unauthorized, (await host.PostAsync("/transports/5/retry", signedIn: false)).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await host.PostAsync("/transports/5/retry", validToken: false)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PostAsync("/transports/5/retry")).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await operatorWithoutView.PostAsync("/transports/5/retry")).Status);
        Assert.Empty(dispatching.Calls);
    }

    private static Task<EndpointHost> StartAsync(FakeDispatching dispatching, params string[] permissions) =>
        EndpointHost.StartAsync(
            endpoints => endpoints.MapTransportEndpoints(
                dispatching, dispatching, (_, _) => Task.FromResult<PermissionRetryResult>(PermissionRetryResult.NotRefused), (_, _) => Task.FromResult(HostHeldCancelResult.NotHeld)),
            permissions);

    private static TransportListing Listing(long id, string requester) =>
        new(new TransportId(id), requester, [], new SourceTransferPoint(new PanelId("S"), "ST"), new PanelId("D"), "DV", DateTimeOffset.UnixEpoch, new WaitingForAgv());

    /// <summary>中断した搬送の操作を覚え、決めた結果を返す配車。</summary>
    private sealed class FakeDispatching : IDispatchingService, IInterruptedTransports
    {
        public List<string> Calls { get; } = [];

        public IReadOnlyList<TransportListing> Transports { get; init; } = [];

        public Func<TransportId, InterruptedTransportResult> Interrupted { get; init; } = _ => throw new NotSupportedException();

        public bool IsRunning => true;

        public IReadOnlyList<TransportListing> ListTransports() => Transports;

        public Task<InterruptedTransportResult> RetryInterruptedAsync(TransportId id, CancellationToken cancellationToken) => Answer("retry", id);

        public Task<InterruptedTransportResult> CancelInterruptedAsync(TransportId id, CancellationToken cancellationToken) => Answer("cancel", id);

        private Task<InterruptedTransportResult> Answer(string call, TransportId id)
        {
            Calls.Add($"{call} {id}");
            return Task.FromResult(Interrupted(id));
        }

        public Task<TransportId> RequestTransportAsync(TransportOrder order, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<AgvTransportRequestResult> RequestTransportFromAgvAsync(AgvTransportOrder order, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<TransportCancelResult> CancelAsync(TransportId id, TransportCancelScope scope, CancellationToken cancellationToken) => throw new NotSupportedException();

        public TransferReadiness TransferReadinessOf(TransportId id) => throw new NotSupportedException();

        public Task<TransferCompletionResult> ReportTransferCompletedAsync(TransportId id, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<TravelDistance> EstimateDistanceAsync(DistanceStart from, PanelId destination, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
