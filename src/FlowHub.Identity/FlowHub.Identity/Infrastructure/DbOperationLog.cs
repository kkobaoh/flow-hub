using FlowHub.Identity.Contracts;
using Microsoft.EntityFrameworkCore;

namespace FlowHub.Identity.Infrastructure;

/// <summary>画面の操作の記録を残す先（DB）。</summary>
internal sealed class DbOperationLog(DbContextOptions<IdentityDbContext> options) : IOperationLog
{
    public async Task AddAsync(OperationRecord record, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(record);
        await using var db = new IdentityDbContext(options);
        db.Operations.Add(new OperationRow
        {
            AtUtcTicks = record.At.UtcTicks,
            UserId = record.UserId,
            Operation = record.Operation,
            Target = record.Target,
            Detail = record.Detail,
            Succeeded = record.Succeeded,
            Result = record.Result,
        });
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<OperationPage> FindAsync(OperationQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(query.Limit);
        await using var db = new IdentityDbContext(options);
        var (from, until) = (query.From.UtcTicks, query.Until.UtcTicks);
        var rows = db.Operations.AsNoTracking().Where(o => o.Id < query.Before && o.AtUtcTicks >= from && o.AtUtcTicks < until);
        if (query.UserId.Length > 0)
        {
            rows = rows.Where(o => o.UserId == query.UserId);
        }

        if (query.Text.Length > 0)
        {
            rows = rows.Where(o => o.Operation.Contains(query.Text) || o.Target.Contains(query.Text) || query.Operations.Contains(o.Operation));
        }

        // 1件多く読んで、まだ続きがあるかを確かめる
        var found = await rows.OrderByDescending(o => o.Id).Take(query.Limit + 1).ToListAsync(cancellationToken).ConfigureAwait(false);
        return new OperationPage(
            [
                .. found.Take(query.Limit).Select(o => new OperationEntry(
                    o.Id, new OperationRecord(new DateTimeOffset(o.AtUtcTicks, TimeSpan.Zero), o.UserId, o.Operation, o.Target, o.Detail, o.Succeeded, o.Result))),
            ],
            found.Count > query.Limit);
    }

    public async Task PurgeAsync(DateTimeOffset before, CancellationToken cancellationToken)
    {
        await using var db = new IdentityDbContext(options);
        var cutoff = before.UtcTicks;
        await db.Operations.Where(o => o.AtUtcTicks < cutoff).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
    }
}
