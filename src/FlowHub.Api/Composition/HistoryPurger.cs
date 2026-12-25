using FlowHub.Consumables.Application;
using FlowHub.Identity.Contracts;
using FlowHub.Notifications.Contracts;
using Microsoft.Extensions.Logging;

namespace FlowHub.Api.Composition;

/// <summary>
/// 消耗品のこれまでの動きと、画面の操作の記録のうち、残す期間より古いものを、起動したときと、そのあと1日に1回消す。
/// </summary>
internal sealed partial class HistoryPurger : IDisposable
{
    /// <summary>消す間隔。</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromDays(1);

    private readonly ConsumablesService _consumables;
    private readonly TimeSpan _retention;
    private readonly IOperationLog _operations;
    private readonly TimeSpan _operationRetention;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger _logger;
    private readonly INoticeBoard _notices;
    private readonly Func<CancellationToken, Task> _afterWork;
    private readonly ITimer _timer;

    /// <summary>消耗品のこれまでの動きをすぐに1回消し（操作の記録は <see cref="PurgeOperationsAsync"/> で）、そのあと <see cref="Interval"/> ごとに消す。</summary>
    /// <param name="retention">残す期間（0より長い）。</param>
    /// <param name="operationRetention">画面の操作の記録を残す期間（0より長い）。</param>
    /// <param name="notices">消せなかったことを、画面で知らせる先。</param>
    /// <param name="afterWork">知らせたあとの後始末（画面へ様子を送る）。</param>
    public HistoryPurger(ConsumablesService consumables, TimeSpan retention, IOperationLog operations, TimeSpan operationRetention, TimeProvider timeProvider, ILogger logger, INoticeBoard notices, Func<CancellationToken, Task> afterWork)
    {
        ArgumentNullException.ThrowIfNull(consumables);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(notices);
        ArgumentNullException.ThrowIfNull(afterWork);
        ArgumentNullException.ThrowIfNull(operations);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(retention, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(operationRetention, TimeSpan.Zero);
        _consumables = consumables;
        _retention = retention;
        _operations = operations;
        _operationRetention = operationRetention;
        _timeProvider = timeProvider;
        _logger = logger;
        _notices = notices;
        _afterWork = afterWork;

        _consumables.PurgeHistory(_retention); // 起動したとき。失敗したら起動を止める（DB が使えないため）
        _timer = timeProvider.CreateTimer(_ => _ = PurgeOnTimerAsync(), null, Interval, Interval);
    }

    public void Dispose() => _timer.Dispose();

    /// <summary>残す期間より古い、画面の操作の記録を消す（ちょうどの時刻は残す）。</summary>
    public Task PurgeOperationsAsync(CancellationToken cancellationToken) =>
        _operations.PurgeAsync(_timeProvider.GetUtcNow() - _operationRetention, cancellationToken);

    /// <summary>
    /// タイマーで消す。失敗したら、ログに残し、管理者に画面で知らせて、次の回にまた試す（記録は消えずに残るだけ。基本の原則5）。
    /// </summary>
    internal async Task PurgeOnTimerAsync()
    {
        // 片方が消せなくても、もう片方は消す
        await PurgeAsync(new("消耗品のこれまでの動き", "consumable history"), _retention, NoticeAudience.WithPermission(PermissionName.ViewConsumables), () =>
        {
            _consumables.PurgeHistory(_retention);
            return Task.CompletedTask;
        }).ConfigureAwait(false);
        await PurgeAsync(new("画面の操作の記録", "screen operation records"), _operationRetention, NoticeAudience.Administrators, () => PurgeOperationsAsync(CancellationToken.None)).ConfigureAwait(false);
    }

    private async Task PurgeAsync(LocalizedText what, TimeSpan retention, NoticeAudience audience, Func<Task> purge)
    {
        try
        {
            await purge().ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is InvalidOperationException or System.Data.Common.DbException or Microsoft.EntityFrameworkCore.DbUpdateException)
        {
            LogPurgeFailed(_logger, exception, what.Japanese);
            await _notices.PostAsync(
                new("古い記録を消せませんでした", "Old records could not be deleted"),
                new($"{what.Japanese}のうち、残す期間（{retention.TotalDays:F0}日）より古い記録を消せませんでした。1日後にまた試します。続くときは、DB の様子とログを確かめてください。", $"Records older than the retention period ({retention.TotalDays:F0} days) could not be deleted from the {what.English}. It will be tried again in one day. If this continues, check the database and the server log."),
                audience,
                CancellationToken.None).ConfigureAwait(false);
            await _afterWork(CancellationToken.None).ConfigureAwait(false);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "{What}の古い記録を消せませんでした。次の回にまた試します。")]
    private static partial void LogPurgeFailed(ILogger logger, Exception exception, string what);
}
