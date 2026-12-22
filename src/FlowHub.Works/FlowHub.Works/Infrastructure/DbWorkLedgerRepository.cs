using System.ComponentModel.DataAnnotations.Schema;
using System.ComponentModel.DataAnnotations;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.Works.Application;
using FlowHub.Works.Contracts;
using FlowHub.Works.Domain;
using Microsoft.EntityFrameworkCore;

namespace FlowHub.Works.Infrastructure;

/// <summary>ワークの記録。指定を待っているあいだは、レシピ・サイズの列が null（DB の行の中だけ）。</summary>
[Table("works")]
[Index(nameof(Number), IsUnique = true)]
internal sealed class WorkRow
{
    [Key]
    [MaxLength(100)]
    public string Id { get; set; } = string.Empty;

    /// <summary>ワークの変わらない内部の番号（ID を直しても変わらない。重ならない）。</summary>
    public long Number { get; set; }

    [MaxLength(20)]
    public string Form { get; set; } = string.Empty;

    /// <summary>所在の種類（<c>loader</c>、<c>device</c>、<c>agv</c>、<c>unknown</c>）。</summary>
    [MaxLength(20)]
    public string LocationKind { get; set; } = string.Empty;

    /// <summary>所在がローダーなら、そのローダー。</summary>
    [MaxLength(100)]
    public string? LocationLoader { get; set; }

    /// <summary>所在が装置なら、その装置。</summary>
    [MaxLength(100)]
    public string? LocationDevice { get; set; }

    /// <summary>所在が装置なら、その段階（<see cref="DeviceWorkPhase"/> の名前）。</summary>
    [MaxLength(20)]
    public string? DevicePhase { get; set; }

    /// <summary>所在が AGV の中なら、積んだ搬送の番号。</summary>
    public long? LocationTransport { get; set; }

    /// <summary>所在がわからなければ、そのわけ（<see cref="WorkLostReason"/> の名前）。</summary>
    [MaxLength(30)]
    public string? LostReason { get; set; }

    /// <summary>入庫のもとの種類（<c>loader</c>：入庫したローダー、<c>device</c>：上位が知らせた装置）。</summary>
    [MaxLength(20)]
    public string EntrySourceKind { get; set; } = string.Empty;

    /// <summary>入庫のもとの、ローダーか装置のシリアルナンバー。</summary>
    [MaxLength(100)]
    public string EntrySource { get; set; } = string.Empty;

    public long EnteredAtUtcTicks { get; set; }

    public long WaitingSinceUtcTicks { get; set; }

    [MaxLength(100)]
    public string? RecipeId { get; set; }

    [MaxLength(100)]
    public string? Size { get; set; }

    /// <summary>優先度の順位（順位なしは null）。</summary>
    public int? PriorityRank { get; set; }

    public int CompletedSteps { get; set; }

    /// <summary>ID の出どころ（<see cref="WorkIdOrigin"/> の名前）。</summary>
    [MaxLength(20)]
    public string Origin { get; set; } = nameof(WorkIdOrigin.Read);
}

/// <summary>ワークに写したレシピの工程の装置。</summary>
[Table("work_recipe_steps")]
[PrimaryKey(nameof(WorkId), nameof(Step), nameof(Position))]
internal sealed class WorkRecipeStepRow
{
    [MaxLength(100)]
    public string WorkId { get; set; } = string.Empty;

    public int Step { get; set; }

    public int Position { get; set; }

    [MaxLength(100)]
    public string DeviceSerialNumber { get; set; } = string.Empty;

    [MaxLength(200)]
    public string DeviceData { get; set; } = string.Empty;
}

/// <summary>ワークの直す前の ID（直した順に 1 から）。</summary>
[Table("work_previous_ids")]
[PrimaryKey(nameof(WorkId), nameof(Position))]
internal sealed class WorkPreviousIdRow
{
    [MaxLength(100)]
    public string WorkId { get; set; } = string.Empty;

    public int Position { get; set; }

    [MaxLength(100)]
    public string PreviousId { get; set; } = string.Empty;
}

/// <summary>まだ使っていない「受け入れできる」の知らせ（相手ごとに1行）。</summary>
[Table("acceptance_signals")]
[PrimaryKey(nameof(AcceptorKind), nameof(SerialNumber))]
internal sealed class AcceptanceRow
{
    /// <summary>相手の種類（<c>device</c> か <c>loader</c>）。</summary>
    [MaxLength(20)]
    public string AcceptorKind { get; set; } = string.Empty;

    [MaxLength(100)]
    public string SerialNumber { get; set; } = string.Empty;

    public long SinceUtcTicks { get; set; }
}

/// <summary>最後に付けた仮の ID の通し番号（1 行だけ）。</summary>
[Table("temporary_numbers")]
internal sealed class TemporaryNumberRow
{
    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.None)]
    public int Id { get; set; }

    public int Last { get; set; }
}

/// <summary>最後に付けた、ワークの変わらない内部の番号（1 行だけ）。</summary>
[Table("work_numbers")]
internal sealed class WorkNumberRow
{
    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.None)]
    public int Id { get; set; }

    public long Last { get; set; }
}

/// <summary>ワークの記録を残す先（DB）。</summary>
internal sealed class DbWorkLedgerRepository(Func<WorksDbContext> createContext) : IWorkLedgerRepository
{
    private const int CounterId = 1;
    private const string OnLoaderKind = "loader";
    private const string OnDeviceKind = "device";
    private const string OnAgvKind = "agv";
    private const string UnknownKind = "unknown";

    public async Task<WorkLedgerSnapshot> LoadAsync(CancellationToken cancellationToken)
    {
        await using var context = createContext();
        var works = await context.Works.AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false);
        var steps = await context.WorkRecipeSteps.AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false);
        var previousIds = await context.WorkPreviousIds.AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false);
        var counter = await context.TemporaryNumbers.FindAsync([CounterId], cancellationToken).ConfigureAwait(false);
        var acceptances = await context.Acceptances.AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false);
        var lastNumber = await context.WorkNumbers.FindAsync([CounterId], cancellationToken).ConfigureAwait(false);
        return new WorkLedgerSnapshot([.. works.Select(row => ToRecord(row, steps, previousIds))], counter?.Last ?? 0)
        {
            Acceptances = [.. acceptances.OrderBy(a => a.SinceUtcTicks).Select(ToAcceptance)],
            LastWorkNumber = lastNumber?.Last ?? 0,
        };
    }

    /// <summary>1つの判断で書くものを、1つの DbContext に順に積み、1回の SaveChanges（1つのトランザクション）で残す。</summary>
    public async Task SaveAsync(IReadOnlyList<LedgerWrite> writes, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(writes);
        await using var context = createContext();
        foreach (var write in writes)
        {
            await (write switch
            {
                LedgerWrite.SaveWork { Work: var work } => SaveWorkAsync(context, work, cancellationToken),
                LedgerWrite.SaveTemporaryNumber { Number: var number } => SaveTemporaryNumberAsync(context, number, cancellationToken),
                LedgerWrite.SaveWorkNumber { Number: var number } => SaveWorkNumberAsync(context, number, cancellationToken),
                LedgerWrite.DeleteWork { Work: var work } => DeleteWorkAsync(context, work, cancellationToken),
                LedgerWrite.RenameWork { Before: var before, After: var after } => RenameWorkAsync(context, before, after, cancellationToken),
                LedgerWrite.SaveAcceptance { Acceptance: var acceptance } => SaveAcceptanceAsync(context, acceptance, cancellationToken),
                LedgerWrite.DeleteAcceptance { Acceptor: var acceptor } => DeleteAcceptanceAsync(context, acceptor, cancellationToken),
                _ => throw new InvalidOperationException($"知らない、ワークの記録の保存です（{write}）。"),
            }).ConfigureAwait(false);
        }

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task SaveAcceptanceAsync(WorksDbContext context, AcceptanceSignal acceptance, CancellationToken cancellationToken)
    {
        var (kind, serial) = KeyOf(acceptance.Acceptor);
        var row = await context.Acceptances.FindAsync([kind, serial], cancellationToken).ConfigureAwait(false);
        if (row is null)
        {
            row = new AcceptanceRow { AcceptorKind = kind, SerialNumber = serial };
            context.Acceptances.Add(row);
        }

        row.SinceUtcTicks = acceptance.Since.UtcTicks;
    }

    private static async Task DeleteAcceptanceAsync(WorksDbContext context, WorkAcceptor acceptor, CancellationToken cancellationToken)
    {
        var (kind, serial) = KeyOf(acceptor);
        if (await context.Acceptances.FindAsync([kind, serial], cancellationToken).ConfigureAwait(false) is { } row)
        {
            context.Acceptances.Remove(row);
        }
    }

    private static (string Kind, string SerialNumber) KeyOf(WorkAcceptor acceptor) => acceptor switch
    {
        DeviceAcceptor { SerialNumber: var device } => (OnDeviceKind, device.Value),
        LoaderAcceptor { SerialNumber: var loader } => (OnLoaderKind, loader.Value),
        _ => throw new InvalidOperationException($"知らない、受け入れる相手です（{acceptor}）。"),
    };

    private static AcceptanceSignal ToAcceptance(AcceptanceRow row) => new(
        row.AcceptorKind switch
        {
            OnDeviceKind => WorkAcceptor.Device(new DeviceSerialNumber(row.SerialNumber)),
            OnLoaderKind => WorkAcceptor.Loader(new LoaderSerialNumber(row.SerialNumber)),
            _ => throw new InvalidOperationException($"受け入れる相手の種類 {row.AcceptorKind} を知りません。"),
        },
        new DateTimeOffset(row.SinceUtcTicks, TimeSpan.Zero));

    private static async Task SaveWorkAsync(WorksDbContext context, WorkRecord work, CancellationToken cancellationToken)
    {
        var row = await context.Works.FindAsync([work.Id.Value], cancellationToken).ConfigureAwait(false);
        if (row is null)
        {
            row = new WorkRow { Id = work.Id.Value };
            context.Works.Add(row);
        }

        await FillAsync(context, row, work, cancellationToken).ConfigureAwait(false);
    }

    private static async Task DeleteWorkAsync(WorksDbContext context, WorkId work, CancellationToken cancellationToken)
    {
        await RemoveStepsAsync(context, work.Value, cancellationToken).ConfigureAwait(false);
        await RemovePreviousIdsAsync(context, work.Value, cancellationToken).ConfigureAwait(false);
        if (await context.Works.FindAsync([work.Value], cancellationToken).ConfigureAwait(false) is { } row)
        {
            context.Works.Remove(row);
        }
    }

    /// <summary>古い ID の記録を消し、新しい ID で加える（新しい ID の記録がもうあれば、保存のときに失敗する）。</summary>
    private static async Task RenameWorkAsync(WorksDbContext context, WorkId before, WorkRecord after, CancellationToken cancellationToken)
    {
        await DeleteWorkAsync(context, before, cancellationToken).ConfigureAwait(false);
        var row = new WorkRow { Id = after.Id.Value };
        context.Works.Add(row);
        await FillAsync(context, row, after, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// そのワークの写したレシピの行を消す。DB にある行と、同じまとまりの中で先に加えた（まだ保存していない）行の両方
    /// （1回の保存で、同じワークを二度書くときのため）。
    /// </summary>
    private static async Task RemoveStepsAsync(WorksDbContext context, string work, CancellationToken cancellationToken)
    {
        var saved = await context.WorkRecipeSteps.Where(s => s.WorkId == work).ToListAsync(cancellationToken).ConfigureAwait(false);
        context.WorkRecipeSteps.RemoveRange([.. saved.Union(context.WorkRecipeSteps.Local.Where(s => s.WorkId == work))]);
    }

    /// <summary>そのワークの直す前の ID の行を消す（DB にある行と、同じまとまりの中で先に加えた行の両方）。</summary>
    private static async Task RemovePreviousIdsAsync(WorksDbContext context, string work, CancellationToken cancellationToken)
    {
        var saved = await context.WorkPreviousIds.Where(p => p.WorkId == work).ToListAsync(cancellationToken).ConfigureAwait(false);
        context.WorkPreviousIds.RemoveRange([.. saved.Union(context.WorkPreviousIds.Local.Where(p => p.WorkId == work))]);
    }

    /// <summary>記録の中身を、行と、写したレシピの行と、直す前の ID の行に書く。</summary>
    private static async Task FillAsync(WorksDbContext context, WorkRow row, WorkRecord work, CancellationToken cancellationToken)
    {
        row.Number = work.Number.Value;
        row.Form = work.Form.ToString();
        row.Origin = work.Origin.ToString();
        (row.LocationKind, row.LocationLoader, row.LocationDevice, row.DevicePhase, row.LocationTransport, row.LostReason) = work.Location switch
        {
            OnLoader { Loader: var loader } => (OnLoaderKind, loader.Value, null, null, null, null),
            OnDevice { Device: var device, Phase: var phase } => (OnDeviceKind, (string?)null, device.Value, phase.ToString(), (long?)null, (string?)null),
            InAgv { LoadedBy: var transport } => (OnAgvKind, null, null, null, transport.Value, null),
            WorkLocationUnknown { Reason: var reason } => (UnknownKind, null, null, null, null, reason.ToString()),
            _ => throw new InvalidOperationException($"知らないワークの所在です（{work.Location}）。"),
        };
        (row.EntrySourceKind, row.EntrySource) = work.EntrySource switch
        {
            EnteredAtLoader { SerialNumber: var entered } => (OnLoaderKind, entered.Value),
            ReportedOnDevice { SerialNumber: var reported } => (OnDeviceKind, reported.Value),
            _ => throw new InvalidOperationException($"知らない、入庫のもとです（{work.EntrySource}）。"),
        };
        row.EnteredAtUtcTicks = work.EnteredAt.UtcTicks;
        row.WaitingSinceUtcTicks = work.WaitingSince.UtcTicks;
        await RemoveStepsAsync(context, work.Id.Value, cancellationToken).ConfigureAwait(false);
        await RemovePreviousIdsAsync(context, work.Id.Value, cancellationToken).ConfigureAwait(false);
        context.WorkPreviousIds.AddRange(work.PreviousIds.Ids.Select((id, i) => new WorkPreviousIdRow { WorkId = work.Id.Value, Position = i + 1, PreviousId = id.Value }));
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

    private static async Task SaveTemporaryNumberAsync(WorksDbContext context, int number, CancellationToken cancellationToken)
    {
        var row = await context.TemporaryNumbers.FindAsync([CounterId], cancellationToken).ConfigureAwait(false);
        if (row is null)
        {
            context.TemporaryNumbers.Add(new TemporaryNumberRow { Id = CounterId, Last = number });
        }
        else
        {
            row.Last = number;
        }
    }

    private static async Task SaveWorkNumberAsync(WorksDbContext context, long number, CancellationToken cancellationToken)
    {
        var row = await context.WorkNumbers.FindAsync([CounterId], cancellationToken).ConfigureAwait(false);
        if (row is null)
        {
            context.WorkNumbers.Add(new WorkNumberRow { Id = CounterId, Last = number });
        }
        else
        {
            row.Last = number;
        }
    }

    private static WorkRecord ToRecord(WorkRow row, List<WorkRecipeStepRow> steps, List<WorkPreviousIdRow> previousIds)
    {
        WorkLocation location = row.LocationKind switch
        {
            OnLoaderKind => new OnLoader(new LoaderSerialNumber(row.LocationLoader ?? throw new InvalidOperationException($"ワーク {row.Id} の所在のローダーがありません。"))),
            OnAgvKind => new InAgv(new TransportId(row.LocationTransport ?? throw new InvalidOperationException($"ワーク {row.Id} を積んだ搬送がありません。"))),
            UnknownKind => new WorkLocationUnknown(Enum.Parse<WorkLostReason>(row.LostReason ?? throw new InvalidOperationException($"ワーク {row.Id} の所在不明のわけがありません。"))),
            OnDeviceKind => new OnDevice(
                new DeviceSerialNumber(row.LocationDevice ?? throw new InvalidOperationException($"ワーク {row.Id} の所在の装置がありません。")),
                Enum.Parse<DeviceWorkPhase>(row.DevicePhase ?? throw new InvalidOperationException($"ワーク {row.Id} の装置の上の段階がありません。"))),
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
            new WorkNumber(row.Number),
            new WorkId(row.Id),
            Enum.Parse<WorkForm>(row.Form),
            location,
            row.EntrySourceKind switch
            {
                OnLoaderKind => WorkEntrySource.Loader(new LoaderSerialNumber(row.EntrySource)),
                OnDeviceKind => WorkEntrySource.Device(new DeviceSerialNumber(row.EntrySource)),
                _ => throw new InvalidOperationException($"ワーク {row.Id} の入庫のもとの種類 {row.EntrySourceKind} を知りません。"),
            },
            new DateTimeOffset(row.EnteredAtUtcTicks, TimeSpan.Zero),
            new DateTimeOffset(row.WaitingSinceUtcTicks, TimeSpan.Zero),
            stage)
        {
            Origin = Enum.Parse<WorkIdOrigin>(row.Origin),
            PreviousIds = PreviousWorkIds.Of(previousIds.Where(p => p.WorkId == row.Id).OrderBy(p => p.Position).Select(p => new WorkId(p.PreviousId))),
        };
    }
}
