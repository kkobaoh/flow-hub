using FlowHub.Equipment.Contracts;
using FlowHub.Works.Application;
using FlowHub.Works.Contracts;
using Microsoft.EntityFrameworkCore;

namespace FlowHub.Works.Infrastructure;

/// <summary>ワークの記録。指定を待っているあいだは、レシピ・サイズの列が null（DB の行の中だけ）。</summary>
internal sealed class WorkRow
{
    public string Id { get; set; } = string.Empty;

    public string Form { get; set; } = string.Empty;

    /// <summary>所在の種類（今は <c>loader</c> だけ）。</summary>
    public string LocationKind { get; set; } = string.Empty;

    /// <summary>所在がローダーなら、そのローダー。</summary>
    public string? LocationLoader { get; set; }

    public string EntryLoader { get; set; } = string.Empty;

    public long EnteredAtUtcTicks { get; set; }

    public long WaitingSinceUtcTicks { get; set; }

    public string? RecipeId { get; set; }

    public string? Size { get; set; }

    /// <summary>優先度の順位（順位なしは null）。</summary>
    public int? PriorityRank { get; set; }

    public int CompletedSteps { get; set; }

    /// <summary>ID の出どころ（<see cref="WorkIdOrigin"/> の名前）。</summary>
    public string Origin { get; set; } = nameof(WorkIdOrigin.Read);
}

/// <summary>ワークに写したレシピの工程の装置。</summary>
internal sealed class WorkRecipeStepRow
{
    public string WorkId { get; set; } = string.Empty;

    public int Step { get; set; }

    public int Position { get; set; }

    public string DeviceSerialNumber { get; set; } = string.Empty;

    public string DeviceData { get; set; } = string.Empty;
}

/// <summary>最後に付けた仮の ID の通し番号（1 行だけ）。</summary>
internal sealed class TemporaryNumberRow
{
    public int Id { get; set; }

    public int Last { get; set; }
}

/// <summary>ワークの記録を残す先（DB）。</summary>
internal sealed class DbWorkLedgerRepository(Func<WorksDbContext> createContext) : IWorkLedgerRepository
{
    private const int CounterId = 1;
    private const string OnLoaderKind = "loader";

    public async Task<WorkLedgerSnapshot> LoadAsync(CancellationToken cancellationToken)
    {
        await using var context = createContext();
        var works = await context.Works.AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false);
        var steps = await context.WorkRecipeSteps.AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false);
        var counter = await context.TemporaryNumbers.FindAsync([CounterId], cancellationToken).ConfigureAwait(false);
        return new WorkLedgerSnapshot([.. works.Select(row => ToRecord(row, steps))], counter?.Last ?? 0);
    }

    public async Task SaveWorkAsync(WorkRecord work, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(work);
        await using var context = createContext();
        var row = await context.Works.FindAsync([work.Id.Value], cancellationToken).ConfigureAwait(false);
        if (row is null)
        {
            row = new WorkRow { Id = work.Id.Value };
            context.Works.Add(row);
        }

        Fill(context, row, work);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task DeleteWorkAsync(WorkId work, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(work);
        await using var context = createContext();
        await context.WorkRecipeSteps.Where(s => s.WorkId == work.Value).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await context.Works.Where(w => w.Id == work.Value).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task RenameWorkAsync(WorkId before, WorkRecord after, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        await using var context = createContext();
        context.WorkRecipeSteps.RemoveRange(context.WorkRecipeSteps.Where(s => s.WorkId == before.Value));
        if (await context.Works.FindAsync([before.Value], cancellationToken).ConfigureAwait(false) is { } old)
        {
            context.Works.Remove(old);
        }

        var row = new WorkRow { Id = after.Id.Value };
        context.Works.Add(row);
        Fill(context, row, after);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>記録の中身を、行と、写したレシピの行に書く。</summary>
    private static void Fill(WorksDbContext context, WorkRow row, WorkRecord work)
    {
        row.Form = work.Form.ToString();
        row.Origin = work.Origin.ToString();
        (row.LocationKind, row.LocationLoader) = work.Location switch
        {
            OnLoader { Loader: var loader } => (OnLoaderKind, loader.Value),
            _ => throw new InvalidOperationException($"知らないワークの所在です（{work.Location}）。"),
        };
        row.EntryLoader = work.EntryLoader.Value;
        row.EnteredAtUtcTicks = work.EnteredAt.UtcTicks;
        row.WaitingSinceUtcTicks = work.WaitingSince.UtcTicks;
        context.WorkRecipeSteps.RemoveRange(context.WorkRecipeSteps.Where(s => s.WorkId == work.Id.Value));
        switch (work.Stage)
        {
            case AwaitingDesignation:
                (row.RecipeId, row.Size, row.PriorityRank, row.CompletedSteps) = (null, null, null, 0);
                break;
            case WorkDesignated designated:
                row.RecipeId = designated.Recipe.Id.Value;
                row.Size = designated.Size.Value;
                row.PriorityRank = designated.Priority switch
                {
                    RankedPriority { Order: var rank } => rank,
                    UnrankedPriority => null,
                    _ => throw new InvalidOperationException($"知らない優先度です（{designated.Priority}）。"),
                };
                row.CompletedSteps = designated.CompletedSteps;
                context.WorkRecipeSteps.AddRange(designated.Recipe.Steps.SelectMany((step, i) => step.Devices.Select((d, j) => new WorkRecipeStepRow
                {
                    WorkId = work.Id.Value,
                    Step = i + 1,
                    Position = j + 1,
                    DeviceSerialNumber = d.Device.Value,
                    DeviceData = d.Data.Value,
                })));
                break;
            default:
                throw new InvalidOperationException($"知らないワークの進み具合です（{work.Stage}）。");
        }
    }

    public async Task SaveTemporaryNumberAsync(int number, CancellationToken cancellationToken)
    {
        await using var context = createContext();
        var row = await context.TemporaryNumbers.FindAsync([CounterId], cancellationToken).ConfigureAwait(false);
        if (row is null)
        {
            context.TemporaryNumbers.Add(new TemporaryNumberRow { Id = CounterId, Last = number });
        }
        else
        {
            row.Last = number;
        }

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    private static WorkRecord ToRecord(WorkRow row, List<WorkRecipeStepRow> steps)
    {
        WorkLocation location = row.LocationKind switch
        {
            OnLoaderKind => new OnLoader(new LoaderSerialNumber(row.LocationLoader ?? throw new InvalidOperationException($"ワーク {row.Id} の所在のローダーがありません。"))),
            _ => throw new InvalidOperationException($"ワーク {row.Id} の所在の種類 {row.LocationKind} を知りません。"),
        };
        WorkStage stage = row.RecipeId is null
            ? new AwaitingDesignation()
            : new WorkDesignated(
                new Recipe(
                    new RecipeId(row.RecipeId),
                    [.. steps.Where(s => s.WorkId == row.Id).GroupBy(s => s.Step).OrderBy(g => g.Key)
                        .Select(g => new RecipeStep([.. g.OrderBy(s => s.Position).Select(s => new RecipeStepDevice(new DeviceSerialNumber(s.DeviceSerialNumber), new DeviceDataName(s.DeviceData)))]))]),
                new WorkSizeId(row.Size ?? throw new InvalidOperationException($"ワーク {row.Id} のサイズがありません。")),
                row.PriorityRank is { } rank ? WorkPriority.Rank(rank) : WorkPriority.None,
                row.CompletedSteps);
        return new WorkRecord(
            new WorkId(row.Id),
            Enum.Parse<WorkForm>(row.Form),
            location,
            new LoaderSerialNumber(row.EntryLoader),
            new DateTimeOffset(row.EnteredAtUtcTicks, TimeSpan.Zero),
            new DateTimeOffset(row.WaitingSinceUtcTicks, TimeSpan.Zero),
            stage)
        {
            Origin = Enum.Parse<WorkIdOrigin>(row.Origin),
        };
    }
}
