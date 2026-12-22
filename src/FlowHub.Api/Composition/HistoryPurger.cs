using FlowHub.Consumables.Application;
using FlowHub.Identity.Contracts;
using FlowHub.Notifications.Contracts;
using Microsoft.Extensions.Logging;

namespace FlowHub.Api.Composition;

/// <summary>
/// 消耗品のこれまでの動きのうち、残す期間より古い記録を、起動したときと、そのあと1日に1回消す。
/// </summary>
internal sealed partial class HistoryPurger : IDisposable
{
    /// <summary>消す間隔。</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromDays(1);

    private readonly ConsumablesService _consumables;
    private readonly TimeSpan _retention;
    private readonly ILogger _logger;
    private readonly INoticeBoard _notices;
    private readonly Func<CancellationToken, Task> _afterWork;
    private readonly ITimer _timer;

    /// <summary>すぐに1回消し、そのあと <see cref="Interval"/> ごとに消す。</summary>
    /// <param name="retention">残す期間（0より長い）。</param>
    /// <param name="notices">消せなかったことを、画面で知らせる先。</param>
    /// <param name="afterWork">知らせたあとの後始末（画面へ様子を送る）。</param>
    public HistoryPurger(ConsumablesService consumables, TimeSpan retention, TimeProvider timeProvider, ILogger logger, INoticeBoard notices, Func<CancellationToken, Task> afterWork)
    {
        ArgumentNullException.ThrowIfNull(consumables);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(notices);
        ArgumentNullException.ThrowIfNull(afterWork);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(retention, TimeSpan.Zero);
        _consumables = consumables;
        _retention = retention;
        _logger = logger;
        _notices = notices;
        _afterWork = afterWork;

        _consumables.PurgeHistory(_retention); // 起動したとき。失敗したら起動を止める（DB が使えないため）
        _timer = timeProvider.CreateTimer(_ => _ = PurgeOnTimerAsync(), null, Interval, Interval);
    }

    public void Dispose() => _timer.Dispose();

    /// <summary>
    /// タイマーで消す。失敗したら、ログに残し、管理者に画面で知らせて、次の回にまた試す（記録は消えずに残るだけ。基本の原則5）。
    /// </summary>
    internal async Task PurgeOnTimerAsync()
    {
        try
        {
            _consumables.PurgeHistory(_retention);
        }
        catch (Exception exception) when (exception is InvalidOperationException or System.Data.Common.DbException or Microsoft.EntityFrameworkCore.DbUpdateException)
        {
            LogPurgeFailed(_logger, exception);
            await _notices.PostAsync(
                "古い記録を消せませんでした",
                $"消耗品のこれまでの動きのうち、残す期間（{_retention.TotalDays:F0}日）より古い記録を消せませんでした。1日後にまた試します。続くときは、DB の様子とログを確かめてください。",
                NoticeAudience.WithPermission(PermissionName.ViewConsumables),
                CancellationToken.None).ConfigureAwait(false);
            await _afterWork(CancellationToken.None).ConfigureAwait(false);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "消耗品のこれまでの動きの古い記録を消せませんでした。次の回にまた試します。")]
    private static partial void LogPurgeFailed(ILogger logger, Exception exception);
}
