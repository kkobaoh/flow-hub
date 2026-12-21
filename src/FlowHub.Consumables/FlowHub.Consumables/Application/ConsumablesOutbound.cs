using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Consumables.Contracts;
using FlowHub.Equipment.Contracts;

namespace FlowHub.Consumables.Application;

/// <summary>ロックの中で決めた、外部へ出す通信（ロックを外してから送る）。</summary>
internal sealed record OutboundCall(ExternalPartner Partner, ExternalCall Call, Func<CancellationToken, Task> Send);

/// <summary>
/// 消耗品の管理から外へ出すもの：外部（装置、ステーション、上位システム）への通信と、イベントの公開。どちらもロックの外で行う。
/// </summary>
internal sealed class ConsumablesOutbound(IEventPublisher publisher, TimeProvider timeProvider)
{
    /// <summary>外部（装置、ステーション、上位システム）との通信を待つ時間。過ぎたら失敗として扱い、自動ではやり直さない。</summary>
    public TimeSpan ExternalCallTimeout { get; set; } = TimeSpan.FromSeconds(10);

    public Task PublishAsync<TEvent>(TEvent integrationEvent, CancellationToken cancellationToken)
        where TEvent : IIntegrationEvent =>
        publisher.PublishAsync(integrationEvent, cancellationToken);

    /// <summary>通信を、呼び出す側が送るまでためておく（時間切れと失敗の知らせは、送るときに <see cref="SendAsync"/> が受け持つ）。</summary>
    public void Defer(OutboundCalls outbox, OutboundCall call, string correlationId) =>
        outbox.Add(ct => SendAsync([call], correlationId, ct));

    /// <summary>通信をためながら処理し、終わったらすぐ送る（呼び出す側がロックを持っていないとき）。</summary>
    public static async Task<T> SendingAsync<T>(Func<OutboundCalls, Task<T>> work, CancellationToken cancellationToken)
    {
        var outbox = new OutboundCalls();
        var result = await work(outbox).ConfigureAwait(false);
        await outbox.SendAsync(cancellationToken).ConfigureAwait(false);
        return result;
    }

    /// <inheritdoc cref="SendingAsync{T}(Func{OutboundCalls, Task{T}}, CancellationToken)"/>
    public static async Task SendingAsync(Func<OutboundCalls, Task> work, CancellationToken cancellationToken) =>
        await SendingAsync(async outbox =>
        {
            await work(outbox).ConfigureAwait(false);
            return true;
        }, cancellationToken).ConfigureAwait(false);

    /// <summary>
    /// 外部へ通信する（ロックを外してから呼ぶ）。決まった時間で切る。失敗（つながらない、時間切れ）しても、届いたかわからないので、
    /// 状態は戻さず、頼んだものとして扱う（同じ依頼は出し直さない。基本の原則3）。失敗したことは、画面で知らせる（基本の原則5）。
    /// </summary>
    public async Task SendAsync(IReadOnlyList<OutboundCall> calls, string correlationId, CancellationToken cancellationToken)
    {
        foreach (var call in calls)
        {
            var failed = false;
            using var timeout = new CancellationTokenSource(ExternalCallTimeout, timeProvider);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
            try
            {
                await call.Send(linked.Token).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                // 状態は進めたままにする（頼んだものとして扱う）。失敗したことは、下で知らせる
                failed = true;
            }

            if (failed)
            {
                await publisher.PublishAsync(
                    new ExternalCallFailed(EventMetadata.CreateRoot(correlationId, timeProvider), call.Partner, call.Call), CancellationToken.None).ConfigureAwait(false);
            }
        }
    }

    public Task PublishStockChangedAsync(string correlationId, CancellationToken cancellationToken) =>
        publisher.PublishAsync(new StockChanged(EventMetadata.CreateRoot(CorrelationIds.Of("stock", correlationId), timeProvider)), cancellationToken);

    /// <summary>装置からの通知が記録と食い違っていたら、知らせる。</summary>
    public async Task PublishMismatchAsync(DeviceSerialNumber device, DeviceReportKind kind, NotificationReport report, CancellationToken cancellationToken)
    {
        if (report.Mismatched.Count > 0)
        {
            await publisher.PublishAsync(
                new DeviceReportMismatched(EventMetadata.CreateRoot(CorrelationIds.Of("device", device), timeProvider), device, kind, report.Mismatched), cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>ステーションからの知らせが記録と食い違っていたら、知らせる。</summary>
    public async Task PublishMismatchAsync(StationSerialNumber station, StationReportKind kind, NotificationReport report, CancellationToken cancellationToken)
    {
        if (report.Mismatched.Count > 0)
        {
            await publisher.PublishAsync(
                new StationReportMismatched(EventMetadata.CreateRoot(CorrelationIds.Of("station", station), timeProvider), station, kind, report.Mismatched), cancellationToken).ConfigureAwait(false);
        }
    }
}
