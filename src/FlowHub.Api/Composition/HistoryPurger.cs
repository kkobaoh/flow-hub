using FlowHub.Consumables.Application;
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
    private readonly ITimer _timer;

    /// <summary>すぐに1回消し、そのあと <see cref="Interval"/> ごとに消す。</summary>
    /// <param name="retention">残す期間（0より長い）。</param>
    public HistoryPurger(ConsumablesService consumables, TimeSpan retention, TimeProvider timeProvider, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(consumables);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(retention, TimeSpan.Zero);
        _consumables = consumables;
        _retention = retention;
        _logger = logger;

        _consumables.PurgeHistory(_retention); // 起動したとき。失敗したら起動を止める（DB が使えないため）
        _timer = timeProvider.CreateTimer(_ => PurgeOnTimer(), null, Interval, Interval);
    }

    public void Dispose() => _timer.Dispose();

    /// <summary>タイマーで消す。失敗したら、ログに残して、次の回にまた試す（記録は消えずに残るだけ）。</summary>
    private void PurgeOnTimer()
    {
        try
        {
            _consumables.PurgeHistory(_retention);
        }
        catch (Exception exception) when (exception is InvalidOperationException or System.Data.Common.DbException or Microsoft.EntityFrameworkCore.DbUpdateException)
        {
            LogPurgeFailed(_logger, exception);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "消耗品のこれまでの動きの古い記録を消せませんでした。次の回にまた試します。")]
    private static partial void LogPurgeFailed(ILogger logger, Exception exception);
}
