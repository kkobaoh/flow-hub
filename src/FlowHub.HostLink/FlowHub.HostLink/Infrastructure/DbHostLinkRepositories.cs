using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Consumables.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.HostLink.Application;
using FlowHub.HostLink.Contracts;
using FlowHub.HostLink.Domain;
using FlowHub.Traffic.Contracts;
using FlowHub.Works.Contracts;
using Microsoft.EntityFrameworkCore;

namespace FlowHub.HostLink.Infrastructure;

/// <summary>
/// 上位との連携の DB の入り口。DbContext は外に出さず、DB の設定を受け取って、報告の帳面と、上位との連携の窓口を開く。
/// </summary>
/// <remarks>
/// 報告の帳面（<see cref="HostReportChannel"/>）は、組み立てが1つだけ開き、開いた窓口（ワークの搬送の頼みの窓口かセルとしての窓口と、消耗品の搬送の頼みの窓口）で
/// 分け合う（上位の URL は1つなので、連番を1つにつなげる）。
/// </remarks>
public static class HostLinkDatabase
{
    /// <summary>上位との連携のスキーマ名（SQLite ではファイル名）。</summary>
    public const string Schema = "hostlink";

    /// <summary>
    /// DB の作り（マイグレーションを当てたか）だけを見る・当てるために開く。中の記録は読まない。使い終えたら Dispose する。
    /// </summary>
    /// <param name="configure">DB の設定（PostgreSQL か SQLite か、つなぎ先）。</param>
    public static DbContext OpenSchema(Action<DbContextOptionsBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        var builder = new DbContextOptionsBuilder<HostLinkDbContext>();
        configure(builder);
        return new HostLinkDbContext(builder.Options);
    }

    /// <summary>
    /// 起動のときに、前の起動のワークの搬送のモードと比べ、変えていたら前のモードの知らせの覚えを捨てて、今のモードの印を残す
    /// （docs/domain/host-link.md「モードを変えたとき」）。ワークの搬送の窓口を開く前に、どのモードでも呼ぶ。
    /// </summary>
    /// <param name="configure">DB の設定（PostgreSQL か SQLite か、つなぎ先）。</param>
    /// <param name="initialize">DB を使える状態にする（マイグレーションを当てる、テーブルを作る）。</param>
    /// <param name="current">今の起動のモードの印。</param>
    /// <param name="forgetOtherSignals">ワークの管理が持つ「受け入れできる」の知らせを捨て、捨てた数を返す（変えていたときだけ呼ぶ）。</param>
    public static async Task<WorkModeChange> SettleWorkModeAsync(
        Action<DbContextOptionsBuilder> configure,
        Func<DbContext, CancellationToken, Task> initialize,
        WorkModeMark current,
        Func<CancellationToken, Task<int>> forgetOtherSignals,
        CancellationToken cancellationToken)
    {
        var options = await PrepareAsync(configure, initialize, cancellationToken).ConfigureAwait(false);
        return await WorkModeSettlement.SettleAsync(new DbWorkModeMemoryRepository(() => new HostLinkDbContext(options)), current, forgetOtherSignals, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 上位へ届く前の報告を DB に残す、報告の帳面を開く。DB を使える状態にしてから、残してある帳面を読み、間隔を待たずに、裏で送りはじめる。
    /// </summary>
    /// <param name="configure">DB の設定（PostgreSQL か SQLite か、つなぎ先）。</param>
    /// <param name="initialize">DB を使える状態にする（マイグレーションを当てる、テーブルを作る）。</param>
    /// <param name="sink">上位へ報告を送るポート。</param>
    /// <param name="publisher">報告を捨てたこと、上位へ送れなくなったことを知らせる。</param>
    public static async Task<HostReportChannel> OpenReportsAsync(
        Action<DbContextOptionsBuilder> configure,
        Func<DbContext, CancellationToken, Task> initialize,
        IHostReportSink sink,
        IEventPublisher publisher,
        TimeProvider timeProvider,
        HostReportSettings reportSettings,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(sink);
        ArgumentNullException.ThrowIfNull(publisher);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(reportSettings);
        var options = await PrepareAsync(configure, initialize, cancellationToken).ConfigureAwait(false);
        return await HostReportChannel.OpenAsync(new DbHostReportRepository(() => new HostLinkDbContext(options)), sink, publisher, timeProvider, reportSettings, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 受けた頼みを DB に残す、上位との連携の窓口（ワーク）を開く。DB を使える状態にしてから、残してあるものを読む
    /// （終わっていなかった頼みは「中断した」と報告して終わりにする）。報告は、渡した帳面に書く。
    /// </summary>
    /// <param name="reports">報告の帳面（組み立てが開いて、窓口で分け合う）。</param>
    /// <param name="agvs">交通整理（AGV の一覧を読む）。</param>
    /// <param name="publisher">頼みを待たせたわけ、先回りの判断のわけを知らせる。</param>
    /// <param name="workMode">
    /// ワークの搬送のモード（スタンダードかコネクテッド）。コネクテッドなら、装置とローダーの知らせを受けて覚え、残してある覚えを読む。スタンダードなら、知らせを受けず、残っている覚えも読まない。
    /// </param>
    public static async Task<HostWorkLinkService> OpenAsync(
        Action<DbContextOptionsBuilder> configure,
        Func<DbContext, CancellationToken, Task> initialize,
        HostReportChannel reports,
        IWorkRecords works,
        IWorkRecordDesk recordDesk,
        IWorkSettings settings,
        IEquipmentDirectory equipment,
        IDispatchingService dispatching,
        IAgvApproaches approaches,
        IAgvDirectory agvs,
        IEventPublisher publisher,
        TimeProvider timeProvider,
        HostPrepositionSettings prepositionSettings,
        HostHoldSettings holdSettings,
        HostLinkMode workMode,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reports);
        var options = await PrepareAsync(configure, initialize, cancellationToken).ConfigureAwait(false);
        HostLinkDbContext Open() => new(options);
        var service = new HostWorkLinkService(
            new DbHostCommandRepository(Open),
            new DbHostEquipmentRepository(Open),
            new DbHostProcessRepository(Open),
            reports.Book,
            works,
            recordDesk,
            settings,
            equipment,
            dispatching,
            approaches,
            agvs,
            publisher,
            timeProvider,
            prepositionSettings,
            holdSettings,
            workMode);
        await service.LoadAsync(cancellationToken).ConfigureAwait(false);
        return service;
    }

    /// <summary>
    /// セルとしての窓口（上位とつなぐインテグレーテッド）を開く：DB を準備し、残してある指定を読む
    /// （docs/domain/host-link.md「インテグレーテッドで上位と通信する（1台の装置として）」）。報告は、渡した帳面に書く。
    /// </summary>
    /// <param name="reports">報告の帳面（組み立てが開いて、窓口で分け合う）。</param>
    /// <param name="operation">運転状態を切り替えるポート（上位からのスタートと停止）。</param>
    public static async Task<HostCellLinkService> OpenCellAsync(
        Action<DbContextOptionsBuilder> configure,
        Func<DbContext, CancellationToken, Task> initialize,
        HostReportChannel reports,
        IWorkRecords works,
        IWorkDesignationDesk designationDesk,
        IWorkSettings settings,
        IHostOperationSwitch operation,
        IAgvDirectory agvs,
        IEventPublisher publisher,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reports);
        var options = await PrepareAsync(configure, initialize, cancellationToken).ConfigureAwait(false);
        var service = new HostCellLinkService(
            new DbHostDesignationRepository(() => new HostLinkDbContext(options)), reports.Book, works, designationDesk, settings, operation, agvs, publisher, timeProvider);
        await service.LoadAsync(cancellationToken).ConfigureAwait(false);
        return service;
    }

    /// <summary>
    /// 受けた入れ物の頼みを DB に残す、上位との連携の窓口（消耗品のスタンダード）を開く。DB を使える状態にしてから、残してある頼みを読む
    /// （終わっていなかった頼みは「中断した」と報告して終わりにする）。報告は、渡した帳面に書く。
    /// </summary>
    /// <param name="reports">報告の帳面（組み立てが開いて、窓口で分け合う）。</param>
    /// <param name="containers">消耗品の管理の、入れ物の記録。</param>
    /// <param name="systemReporting">AGV の警報と運転の状態を、この窓口が報告するか（ワークの窓口があれば、ワークの窓口が報告する）。</param>
    public static async Task<HostConsumableLinkService> OpenConsumablesAsync(
        Action<DbContextOptionsBuilder> configure,
        Func<DbContext, CancellationToken, Task> initialize,
        HostReportChannel reports,
        IContainerLedger containers,
        IDispatchingService dispatching,
        IAgvDirectory agvs,
        TimeProvider timeProvider,
        HostSystemReporting systemReporting,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reports);
        var options = await PrepareAsync(configure, initialize, cancellationToken).ConfigureAwait(false);
        var service = new HostConsumableLinkService(
            new DbHostContainerCommandRepository(() => new HostLinkDbContext(options)), reports, containers, dispatching, agvs, timeProvider, systemReporting);
        await service.LoadAsync(cancellationToken).ConfigureAwait(false);
        return service;
    }

    /// <summary>DB の設定を読み、DB を使える状態にする。</summary>
    private static async Task<DbContextOptions<HostLinkDbContext>> PrepareAsync(
        Action<DbContextOptionsBuilder> configure, Func<DbContext, CancellationToken, Task> initialize, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(configure);
        ArgumentNullException.ThrowIfNull(initialize);

        var builder = new DbContextOptionsBuilder<HostLinkDbContext>();
        configure(builder);
        var options = builder.Options;
        await using (var context = new HostLinkDbContext(options))
        {
            await initialize(context, cancellationToken).ConfigureAwait(false);
        }

        return options;
    }
}

/// <summary>前の起動のモードの印と、知らせの覚えを捨てる先（DB）。</summary>
internal sealed class DbWorkModeMemoryRepository(Func<HostLinkDbContext> createContext) : IWorkModeMemoryRepository
{
    public async Task<(bool Found, WorkModeMark Mark)> LoadMarkAsync(CancellationToken cancellationToken)
    {
        await using var context = createContext();
        var row = await context.WorkModeMarks.AsNoTracking().SingleOrDefaultAsync(m => m.Id == HostWorkModeMarkRow.OnlyId, cancellationToken).ConfigureAwait(false);
        if (row is null)
        {
            return (false, WorkModeMark.Of(HostLinkMode.Integrated, integratedLinked: false));
        }

        var found = WorkModeMark.TryParse(row.Code, out var mark);
        return (found, mark);
    }

    public async Task<(int Signals, int Designations)> ForgetAsync(CancellationToken cancellationToken)
    {
        await using var context = createContext();
        var awaiting = nameof(HostDesignationStatus.AwaitingEntry);
        var works = await context.SignaledWorks.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        var equipment = await context.HeardEquipment.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        var designations = await context.Designations.Where(d => d.Status == awaiting).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        return (works + equipment, designations);
    }

    public async Task SaveMarkAsync(WorkModeMark mark, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(mark);
        await using var context = createContext();
        var row = await context.WorkModeMarks.SingleOrDefaultAsync(m => m.Id == HostWorkModeMarkRow.OnlyId, cancellationToken).ConfigureAwait(false);
        if (row is null)
        {
            row = new HostWorkModeMarkRow { Id = HostWorkModeMarkRow.OnlyId };
            context.WorkModeMarks.Add(row);
        }

        row.Code = mark.Code;
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>上位から受けた、入庫の指定を残す先（DB）。</summary>
internal sealed class DbHostDesignationRepository(Func<HostLinkDbContext> createContext) : IHostDesignationRepository
{
    public async Task<IReadOnlyList<HostDesignation>> LoadAsync(CancellationToken cancellationToken)
    {
        await using var context = createContext();
        var rows = await context.Designations.AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false);
        return
        [
            .. rows.Select(row => new HostDesignation(
                new HostDesignationRequest(
                    new HostCommandId(row.CommandId),
                    new WorkId(row.WorkId),
                    new RecipeId(row.Recipe),
                    new WorkSizeId(row.Size),
                    row.Priority is { } rank ? WorkPriority.Rank(rank) : WorkPriority.None),
                DbHostReportRepository.Parse<HostDesignationState>(row.Answered),
                DbHostReportRepository.Parse<HostDesignationStatus>(row.Status),
                row.ReceivedAt) { StatusAt = row.StatusAt }),
        ];
    }

    public async Task DeleteAsync(IReadOnlyCollection<HostCommandId> commands, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(commands);
        var ids = commands.Select(c => c.Value).ToArray();
        await using var context = createContext();
        await context.Designations.Where(d => ids.Contains(d.CommandId)).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task SaveAsync(HostDesignation designation, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(designation);
        await using var context = createContext();
        var id = designation.Request.Command.Value;
        var row = await context.Designations.SingleOrDefaultAsync(d => d.CommandId == id, cancellationToken).ConfigureAwait(false);
        if (row is null)
        {
            row = new HostDesignationRow { CommandId = id };
            context.Designations.Add(row);
        }

        var request = designation.Request;
        row.WorkId = request.Work.Value;
        row.Recipe = request.Recipe.Value;
        row.Size = request.Size.Value;
        row.Priority = request.Priority switch
        {
            RankedPriority { Order: var rank } => rank,
            UnrankedPriority => null,
            var other => throw new ArgumentOutOfRangeException(nameof(designation), other, "知らない優先度です。"),
        };
        row.Answered = designation.Answered.ToString();
        row.Status = designation.Status.ToString();
        row.ReceivedAt = designation.ReceivedAt.ToUniversalTime();
        row.StatusAt = designation.StatusAt.ToUniversalTime();
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>受けた頼みを残す先（DB）。</summary>
internal sealed class DbHostCommandRepository(Func<HostLinkDbContext> createContext) : IHostCommandRepository
{
    private const string Device = "device";
    private const string Loader = "loader";

    public async Task<IReadOnlyList<HostCommand>> LoadAsync(CancellationToken cancellationToken)
    {
        await using var context = createContext();
        var rows = await context.Commands.AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. rows.Select(ToCommand)];
    }

    public async Task SaveAsync(HostCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        await using var context = createContext();
        var id = command.Request.Command.Value;
        var row = await context.Commands.SingleOrDefaultAsync(c => c.CommandId == id, cancellationToken).ConfigureAwait(false);
        if (row is null)
        {
            row = new HostCommandRow { CommandId = id };
            context.Commands.Add(row);
        }

        var request = command.Request;
        row.WorkId = request.Work.Value;
        row.WorkNumber = command.Work.Value;
        (row.DestinationKind, row.DestinationSerial) = PlaceText(request.Destination);
        (row.RequestedSourceKind, row.RequestedSourceSerial) = request.Source switch
        {
            SourceGiven { Place: var place } => PlaceText(place),
            SourceNotGiven => ((string?)null, (string?)null),
            var other => throw new ArgumentOutOfRangeException(nameof(command), other, "知らない、添えた搬送元です。"),
        };
        row.Priority = request.Priority switch
        {
            RankedPriority { Order: var rank } => rank,
            UnrankedPriority => null,
            var other => throw new ArgumentOutOfRangeException(nameof(command), other, "知らない優先度です。"),
        };
        row.NeededBy = request.NeededBy switch
        {
            NeededByGiven { Time: var at } => at.ToUniversalTime(),
            NeededByNotGiven => null,
            var other => throw new ArgumentOutOfRangeException(nameof(command), other, "知らない必要時刻です。"),
        };
        (row.SourceKind, row.SourceSerial) = PlaceText(command.Source);
        row.TransportId = command.Dispatch is HostDispatch.Requested { Transport: var transport } ? transport.Value : null;
        row.AnswerWaiting = command.Answer.Waiting.ToString();
        row.Progress = command.Progress.ToString();
        row.Waiting = command.Waiting.ToString();
        row.Ended = command.Ended;
        row.ProgressAt = command.ProgressAt.ToUniversalTime();
        row.AcceptedAt = command.AcceptedAt.ToUniversalTime();
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task DeleteAsync(IReadOnlyCollection<HostCommandId> commands, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(commands);
        var ids = commands.Select(c => c.Value).ToArray();
        await using var context = createContext();
        await context.Commands.Where(c => ids.Contains(c.CommandId)).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
    }

    private static HostCommand ToCommand(HostCommandRow row) =>
        new(
            new HostWorkTransportRequest(new HostCommandId(row.CommandId), new WorkId(row.WorkId), Place(row.DestinationKind, row.DestinationSerial))
            {
                Source = row is { RequestedSourceKind: { } kind, RequestedSourceSerial: { } serial } ? HostRequestedSource.At(Place(kind, serial)) : HostRequestedSource.NotGiven,
                Priority = row.Priority is { } rank ? WorkPriority.Rank(rank) : WorkPriority.None,
                NeededBy = row.NeededBy is { } neededBy ? HostNeededBy.At(neededBy) : HostNeededBy.NotGiven,
            },
            new WorkNumber(row.WorkNumber),
            Place(row.SourceKind, row.SourceSerial),
            row.TransportId is { } transport ? new HostDispatch.Requested(new TransportId(transport)) : HostDispatch.NotRequested,
            new HostRequestAccepted(DbHostReportRepository.Parse<HostWaitingReason>(row.AnswerWaiting)),
            row.AcceptedAt)
        {
            Progress = DbHostReportRepository.Parse<HostTransportProgress>(row.Progress),
            Waiting = DbHostReportRepository.Parse<HostWaitingReason>(row.Waiting),
            Ended = row.Ended,
            ProgressAt = row.ProgressAt,
        };

    /// <summary>装置かローダーを、DB に残す形（種類とシリアルナンバー）にする。</summary>
    internal static (string Kind, string Serial) PlaceText(WorkAcceptor place) => place switch
    {
        DeviceAcceptor { SerialNumber: var device } => (Device, device.Value),
        LoaderAcceptor { SerialNumber: var loader } => (Loader, loader.Value),
        _ => throw new ArgumentOutOfRangeException(nameof(place), place, "知らない、受け入れる相手です。"),
    };

    /// <summary>DB に残した種類とシリアルナンバーを、装置かローダーに戻す。</summary>
    internal static WorkAcceptor Place(string kind, string serial) => kind switch
    {
        Device => WorkAcceptor.Device(new DeviceSerialNumber(serial)),
        Loader => WorkAcceptor.Loader(new LoaderSerialNumber(serial)),
        _ => throw new InvalidOperationException($"DB に、知らない種類の相手があります（{kind}）。"),
    };
}

/// <summary>受けた入れ物の頼みを残す先（DB。消耗品のスタンダード）。</summary>
internal sealed class DbHostContainerCommandRepository(Func<HostLinkDbContext> createContext) : IHostContainerCommandRepository
{
    private const string Station = "station";
    private const string Device = "device";

    public async Task<IReadOnlyList<HostContainerCommand>> LoadAsync(CancellationToken cancellationToken)
    {
        await using var context = createContext();
        var rows = await context.ContainerCommands.AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. rows.Select(ToCommand)];
    }

    public async Task SaveAsync(HostContainerCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        await using var context = createContext();
        var id = command.Request.Command.Value;
        var row = await context.ContainerCommands.SingleOrDefaultAsync(c => c.CommandId == id, cancellationToken).ConfigureAwait(false);
        if (row is null)
        {
            row = new HostContainerCommandRow { CommandId = id };
            context.ContainerCommands.Add(row);
        }

        var request = command.Request;
        row.ContainerId = request.Container.Value;
        row.Kind = request.Kind.Value;
        (row.DestinationKind, row.DestinationSerial) = PlaceText(request.Destination);
        (row.RequestedSourceKind, row.RequestedSourceSerial) = request.Source switch
        {
            ContainerSourceGiven { Place: var place } => PlaceText(place),
            ContainerSourceNotGiven => ((string?)null, (string?)null),
            var other => throw new ArgumentOutOfRangeException(nameof(command), other, "知らない、添えた搬送元です。"),
        };
        row.Priority = request.Priority switch
        {
            RankedPriority { Order: var rank } => rank,
            UnrankedPriority => null,
            var other => throw new ArgumentOutOfRangeException(nameof(command), other, "知らない優先度です。"),
        };
        row.NeededBy = request.NeededBy switch
        {
            NeededByGiven { Time: var at } => at.ToUniversalTime(),
            NeededByNotGiven => null,
            var other => throw new ArgumentOutOfRangeException(nameof(command), other, "知らない必要時刻です。"),
        };
        (row.SourceKind, row.SourceSerial) = PlaceText(command.Source);
        row.TransportId = command.Transport.Value;
        row.AnswerWaiting = command.Answer.Waiting.ToString();
        row.Progress = command.Progress.ToString();
        row.Waiting = command.Waiting.ToString();
        row.Ended = command.Ended;
        row.ProgressAt = command.ProgressAt.ToUniversalTime();
        row.AcceptedAt = command.AcceptedAt.ToUniversalTime();
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task DeleteAsync(IReadOnlyCollection<HostCommandId> commands, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(commands);
        var ids = commands.Select(c => c.Value).ToArray();
        await using var context = createContext();
        await context.ContainerCommands.Where(c => ids.Contains(c.CommandId)).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
    }

    private static HostContainerCommand ToCommand(HostContainerCommandRow row) =>
        new(
            new HostContainerTransportRequest(new HostCommandId(row.CommandId), new ContainerId(row.ContainerId), new PlateTypeId(row.Kind), Place(row.DestinationKind, row.DestinationSerial))
            {
                Source = row is { RequestedSourceKind: { } kind, RequestedSourceSerial: { } serial } ? HostContainerSource.At(Place(kind, serial)) : HostContainerSource.NotGiven,
                Priority = row.Priority is { } rank ? WorkPriority.Rank(rank) : WorkPriority.None,
                NeededBy = row.NeededBy is { } neededBy ? HostNeededBy.At(neededBy) : HostNeededBy.NotGiven,
            },
            Place(row.SourceKind, row.SourceSerial),
            new TransportId(row.TransportId),
            new HostRequestAccepted(DbHostReportRepository.Parse<HostWaitingReason>(row.AnswerWaiting)),
            row.AcceptedAt)
        {
            Progress = DbHostReportRepository.Parse<HostTransportProgress>(row.Progress),
            Waiting = DbHostReportRepository.Parse<HostWaitingReason>(row.Waiting),
            Ended = row.Ended,
            ProgressAt = row.ProgressAt,
        };

    /// <summary>ステーションか装置を、DB に残す形（種類とシリアルナンバー）にする。</summary>
    private static (string Kind, string Serial) PlaceText(ContainerPlace place) => place switch
    {
        StationContainerPlace { SerialNumber: var station } => (Station, station.Value),
        DeviceContainerPlace { SerialNumber: var device } => (Device, device.Value),
        _ => throw new ArgumentOutOfRangeException(nameof(place), place, "知らない、入れ物を受け渡す場所です。"),
    };

    /// <summary>DB に残した種類とシリアルナンバーを、ステーションか装置に戻す。</summary>
    private static ContainerPlace Place(string kind, string serial) => kind switch
    {
        Station => ContainerPlace.Station(new StationSerialNumber(serial)),
        Device => ContainerPlace.Device(new DeviceSerialNumber(serial)),
        _ => throw new InvalidOperationException($"DB に、知らない種類の場所があります（{kind}）。"),
    };
}

/// <summary>装置とローダーの知らせの覚えを残す先（DB。コネクテッド）。</summary>
internal sealed class DbHostEquipmentRepository(Func<HostLinkDbContext> createContext) : IHostEquipmentRepository
{
    public async Task<IReadOnlyList<HostHeardEquipment>> LoadAsync(CancellationToken cancellationToken)
    {
        await using var context = createContext();
        var equipment = await context.HeardEquipment.AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false);
        var works = await context.SignaledWorks.AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false);
        return
        [
            .. equipment.Select(row => new HostHeardEquipment(
                DbHostCommandRepository.Place(row.Kind, row.SerialNumber),
                SignalsOf(row.HeardSignals),
                row.AcceptingSince is { } since ? HostAcceptance.OpenSince(since) : HostAcceptance.NotOpen,
                [.. works.Where(w => w.Kind == row.Kind && w.SerialNumber == row.SerialNumber).OrderBy(w => w.Position).Select(w => new WorkId(w.WorkId))])),
        ];
    }

    public async Task SaveAsync(HostHeardEquipment heard, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(heard);
        var (kind, serial) = DbHostCommandRepository.PlaceText(heard.Place);
        await using var context = createContext();
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var row = await context.HeardEquipment.SingleOrDefaultAsync(e => e.Kind == kind && e.SerialNumber == serial, cancellationToken).ConfigureAwait(false);
        if (row is null)
        {
            row = new HostHeardEquipmentRow { Kind = kind, SerialNumber = serial };
            context.HeardEquipment.Add(row);
        }

        row.HeardSignals = TextOf(heard.Signals);
        row.AcceptingSince = heard.Acceptance switch
        {
            HostAcceptance.Open { Since: var since } => since.ToUniversalTime(),
            HostAcceptance.None => null,
            var other => throw new ArgumentOutOfRangeException(nameof(heard), other, "知らない、受け入れできるの知らせです。"),
        };

        // 知らせてきたワークは、丸ごと入れ替える（相手ごとに数個なので、DB に頼む検索は単純に保つ）
        await context.SignaledWorks.Where(w => w.Kind == kind && w.SerialNumber == serial).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        context.SignaledWorks.AddRange(heard.Works.Select((work, position) => new HostSignaledWorkRow { Kind = kind, SerialNumber = serial, WorkId = work.Value, Position = position }));
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>「受け入れできる」だけを受けたことがある。</summary>
    internal const string AcceptanceOnly = "acceptance";

    /// <summary>ワークの知らせだけを受けたことがある。</summary>
    internal const string WorkOnly = "work";

    /// <summary>どちらも受けたことがある。</summary>
    internal const string Both = "both";

    private static string TextOf(HostHeardSignals signals) => signals switch
    {
        HostHeardSignals.AcceptanceOnly => AcceptanceOnly,
        HostHeardSignals.WorkOnly => WorkOnly,
        HostHeardSignals.Both => Both,
        _ => throw new ArgumentOutOfRangeException(nameof(signals), signals, "知らない、知らせの種類です。"),
    };

    private static HostHeardSignals SignalsOf(string text) => text switch
    {
        AcceptanceOnly => HostHeardSignals.AcceptanceOnly,
        WorkOnly => HostHeardSignals.WorkOnly,
        Both => HostHeardSignals.Both,
        _ => throw new InvalidOperationException($"DB に、知らない、知らせの種類があります（{text}）。"),
    };
}

/// <summary>加工の時間と、取りに来るまで待った時間の実績を残す先（DB。コネクテッド）。</summary>
internal sealed class DbHostProcessRepository(Func<HostLinkDbContext> createContext) : IHostProcessRepository
{
    public async Task<HostProcessRecords> LoadAsync(DateTimeOffset waitsSince, CancellationToken cancellationToken)
    {
        await using var context = createContext();
        var runs = await context.ProcessRuns.AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false);

        // 待った時間は、まとめに要るぶん（決めた時刻からあと）と、装置ごとの直近の1件だけを読む（DB に頼む検索は単純に保つ）
        var since = waitsSince.UtcTicks;
        var recent = await context.PickupWaits.AsNoTracking().Where(w => w.LoadedAtUtcTicks >= since).ToListAsync(cancellationToken).ConfigureAwait(false);
        var devices = await context.PickupWaits.AsNoTracking().Select(w => w.SerialNumber).Distinct().ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var device in devices.Where(d => recent.TrueForAll(w => w.SerialNumber != d)))
        {
            var latest = await context.PickupWaits.AsNoTracking()
                .Where(w => w.SerialNumber == device)
                .OrderByDescending(w => w.LoadedAtUtcTicks)
                .FirstAsync(cancellationToken).ConfigureAwait(false);
            recent.Add(latest);
        }

        return new HostProcessRecords(
            [.. runs.OrderBy(r => r.SerialNumber, StringComparer.Ordinal).ThenBy(r => r.Position).Select(r => new HostProcessRun(new DeviceSerialNumber(r.SerialNumber), At(r.StartedAtUtcTicks), At(r.FinishedAtUtcTicks)))],
            [.. recent.OrderBy(w => w.LoadedAtUtcTicks).Select(w => new HostPickupWait(new DeviceSerialNumber(w.SerialNumber), At(w.FinishedAtUtcTicks), At(w.LoadedAtUtcTicks)))]);
    }

    public async Task SaveRunsAsync(DeviceSerialNumber device, IReadOnlyList<HostProcessRun> runs, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(runs);
        var serial = device.Value;
        await using var context = createContext();
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        // 装置ごとに数回なので、丸ごと入れ替える
        await context.ProcessRuns.Where(r => r.SerialNumber == serial).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        context.ProcessRuns.AddRange(runs.Select((run, position) => new HostProcessRunRow
        {
            SerialNumber = serial,
            Position = position,
            StartedAtUtcTicks = run.StartedAt.UtcTicks,
            FinishedAtUtcTicks = run.FinishedAt.UtcTicks,
        }));
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task AddWaitAsync(HostPickupWait wait, DateTimeOffset purgeBefore, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(wait);
        var cutoff = purgeBefore.UtcTicks;
        await using var context = createContext();
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        context.PickupWaits.Add(new HostPickupWaitRow { SerialNumber = wait.Device.Value, FinishedAtUtcTicks = wait.FinishedAt.UtcTicks, LoadedAtUtcTicks = wait.LoadedAt.UtcTicks });
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await context.PickupWaits.Where(w => w.LoadedAtUtcTicks < cutoff).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    private static DateTimeOffset At(long utcTicks) => new(utcTicks, TimeSpan.Zero);
}

/// <summary>報告の帳面を残す先（DB）。</summary>
internal sealed class DbHostReportRepository(Func<HostLinkDbContext> createContext) : IHostReportRepository
{
    private const string Progress = "progress";
    private const string Location = "location";
    private const string IdMismatch = "idMismatch";
    private const string Alarm = "alarm";
    private const string Operation = "operation";
    private const string Entered = "entered";
    private const string Designated = "designated";
    private const string DesignationRefused = "designationRefused";
    private const string Step = "step";
    private const string ReadyToExit = "readyToExit";
    private const string TakenOut = "takenOut";
    private const string CellTransport = "cellTransport";
    private const string Renamed = "renamed";
    private const string ContainerProgress = "containerProgress";
    private const string ContainerLocation = "containerLocation";
    private const string ContainerIdMismatch = "containerIdMismatch";

    public async Task<HostReportQueue> LoadAsync(CancellationToken cancellationToken)
    {
        await using var context = createContext();
        var counter = await context.ReportCounters.AsNoTracking().SingleOrDefaultAsync(c => c.Id == HostReportCounterRow.OnlyId, cancellationToken).ConfigureAwait(false);
        var rows = await context.Reports.AsNoTracking().OrderBy(r => r.Sequence).ToListAsync(cancellationToken).ConfigureAwait(false);
        HostReport[] pending = [.. rows.Select(ToReport)];

        // 連番は、残した最後の連番と、残っている報告の連番の大きいほうから続ける（同じ連番を二度付けない）
        return new HostReportQueue(Math.Max(counter?.LastSequence ?? 0, pending.Length == 0 ? 0 : pending[^1].Sequence), pending);
    }

    public async Task SaveAsync(long lastSequence, IReadOnlyList<HostReport> added, IReadOnlyList<long> dropped, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(added);
        ArgumentNullException.ThrowIfNull(dropped);
        await using var context = createContext();
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var counter = await context.ReportCounters.SingleOrDefaultAsync(c => c.Id == HostReportCounterRow.OnlyId, cancellationToken).ConfigureAwait(false);
        if (counter is null)
        {
            counter = new HostReportCounterRow { Id = HostReportCounterRow.OnlyId };
            context.ReportCounters.Add(counter);
        }

        counter.LastSequence = lastSequence;
        context.Reports.AddRange(added.Select(ToRow));
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        if (dropped.Count > 0)
        {
            // 捨てるのは、いつも古いほうから続いた報告（DB に頼む検索は単純に保つ）
            var newestDropped = dropped.Max();
            await context.Reports.Where(r => r.Sequence <= newestDropped).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task DeleteAsync(long sequence, CancellationToken cancellationToken)
    {
        await using var context = createContext();
        await context.Reports.Where(r => r.Sequence == sequence).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>DB に残した enum の名前を読む。</summary>
    /// <exception cref="InvalidOperationException">決めていない名前のとき。</exception>
    internal static TEnum Parse<TEnum>(string? name)
        where TEnum : struct, Enum =>
        Enum.TryParse<TEnum>(name, out var value) && Enum.IsDefined(value) ? value : throw new InvalidOperationException($"DB に、知らない値があります（{typeof(TEnum).Name}：{name}）。");

    private static HostReportRow ToRow(HostReport report)
    {
        var row = new HostReportRow { Sequence = report.Sequence, At = report.At.ToUniversalTime() };
        switch (report.Content)
        {
            case HostTransportProgressReport progress:
                row.Kind = Progress;
                row.CommandId = progress.Command.Value;
                row.Code = progress.Progress.ToString();
                row.Waiting = progress.Waiting.ToString();
                break;
            case HostWorkLocationReport location:
                row.Kind = Location;
                row.WorkId = location.Work.Value;
                (row.BeforeKind, row.BeforeSerial) = (location.Before.Kind.ToString(), location.Before.SerialNumber);
                (row.AfterKind, row.AfterSerial) = (location.After.Kind.ToString(), location.After.SerialNumber);
                break;
            case HostIdMismatchReport mismatch:
                row.Kind = IdMismatch;
                row.CommandId = mismatch.Command.Value;
                row.WorkId = mismatch.Expected.Value;
                row.ReportedWorkId = mismatch.Reported.Value;
                break;
            case HostAlarmReport alarm:
                row.Kind = Alarm;
                row.Code = alarm.Alarm.ToString();

                // くわしいわけは、列の長さまでを残す（送れなかったわけなど、外から来た文が長いことがある）
                row.Detail = alarm.Detail.Length <= HostLinkDbContext.DetailLength ? alarm.Detail : alarm.Detail[..HostLinkDbContext.DetailLength];
                break;
            case HostOperationReport operation:
                row.Kind = Operation;
                row.Code = operation.State.ToString();
                break;
            case HostWorkEnteredReport entered:
                row.Kind = Entered;
                row.WorkId = entered.Work.Value;
                row.AfterSerial = entered.Loader.Value;
                row.Code = entered.Designation.ToString();
                break;
            case HostWorkDesignatedReport designated:
                row.Kind = Designated;
                row.WorkId = designated.Work.Value;
                row.Recipe = designated.Recipe.Value;
                row.Code = designated.By.ToString();
                break;
            case HostDesignationRefusedReport refused:
                row.Kind = DesignationRefused;
                row.CommandId = refused.Command.Value;
                row.WorkId = refused.Work.Value;
                row.Code = refused.Reason.ToString();
                break;
            case HostProcessStepReport step:
                row.Kind = Step;
                row.WorkId = step.Work.Value;
                row.Step = step.Step;
                row.AfterSerial = step.Device.Value;
                row.Code = step.State.ToString();
                break;
            case HostWorkReadyToExitReport ready:
                row.Kind = ReadyToExit;
                row.WorkId = ready.Work.Value;
                row.AfterSerial = ready.Loader.Value;
                break;
            case HostWorkTakenOutReport takenOut:
                row.Kind = TakenOut;
                row.WorkId = takenOut.Work.Value;
                break;
            case HostWorkRenamedReport renamed:
                // 直したあとの ID は運ぶものの ID の列に、直す前の ID は届いた ID の列に残す
                row.Kind = Renamed;
                row.WorkId = renamed.Work.Value;
                row.ReportedWorkId = renamed.Previous.Value;
                break;
            case HostCellTransportReport trip:
                row.Kind = CellTransport;
                row.TransportId = trip.Transport;
                row.WorkId = trip.Work.Value;
                row.Code = trip.Progress.ToString();
                break;

            // ---- 消耗品の入れ物（運ぶものの ID の列に、入れ物の ID を残す） ----
            case HostContainerProgressReport progress:
                row.Kind = ContainerProgress;
                row.CommandId = progress.Command.Value;
                row.WorkId = progress.Container.Value;
                row.Code = progress.Progress.ToString();
                row.Waiting = progress.Waiting.ToString();
                break;
            case HostContainerLocationReport location:
                row.Kind = ContainerLocation;
                row.WorkId = location.Container.Value;
                (row.BeforeKind, row.BeforeSerial) = (location.Before.Kind.ToString(), location.Before.SerialNumber);
                (row.AfterKind, row.AfterSerial) = (location.After.Kind.ToString(), location.After.SerialNumber);
                break;
            case HostContainerIdMismatchReport mismatch:
                row.Kind = ContainerIdMismatch;
                row.CommandId = mismatch.Command.Value;
                row.WorkId = mismatch.Expected.Value;
                row.ReportedWorkId = mismatch.Reported.Value;
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(report), report.Content, "知らない報告の中身です。");
        }

        return row;
    }

    private static HostReport ToReport(HostReportRow row) => new(row.Sequence, row.At, row.Kind switch
    {
        Progress => new HostTransportProgressReport(new HostCommandId(Required(row.CommandId)), Parse<HostTransportProgress>(row.Code), Parse<HostWaitingReason>(row.Waiting)),
        Location => new HostWorkLocationReport(
            new WorkId(Required(row.WorkId)),
            HostWorkPlace.Of(Parse<HostWorkPlaceKind>(row.BeforeKind), row.BeforeSerial ?? string.Empty),
            HostWorkPlace.Of(Parse<HostWorkPlaceKind>(row.AfterKind), row.AfterSerial ?? string.Empty)),
        IdMismatch => new HostIdMismatchReport(new HostCommandId(Required(row.CommandId)), new WorkId(Required(row.WorkId)), new WorkId(Required(row.ReportedWorkId))),
        Alarm => new HostAlarmReport(Parse<HostAlarm>(row.Code), row.Detail ?? string.Empty),
        Operation => new HostOperationReport(Parse<HostOperationState>(row.Code)),
        Entered => new HostWorkEnteredReport(new WorkId(Required(row.WorkId)), new LoaderSerialNumber(Required(row.AfterSerial)), Parse<HostEntryDesignation>(row.Code)),
        Designated => new HostWorkDesignatedReport(new WorkId(Required(row.WorkId)), new RecipeId(Required(row.Recipe)), Parse<HostDesignator>(row.Code)),
        DesignationRefused => new HostDesignationRefusedReport(new HostCommandId(Required(row.CommandId)), new WorkId(Required(row.WorkId)), Parse<HostDesignationRefusal>(row.Code)),
        Step => new HostProcessStepReport(
            new WorkId(Required(row.WorkId)),
            row.Step ?? throw new InvalidOperationException("DB の報告に、工程の番号がありません。"),
            new DeviceSerialNumber(Required(row.AfterSerial)),
            Parse<HostStepState>(row.Code)),
        ReadyToExit => new HostWorkReadyToExitReport(new WorkId(Required(row.WorkId)), new LoaderSerialNumber(Required(row.AfterSerial))),
        TakenOut => new HostWorkTakenOutReport(new WorkId(Required(row.WorkId))),
        Renamed => new HostWorkRenamedReport(new WorkId(Required(row.ReportedWorkId)), new WorkId(Required(row.WorkId))),
        CellTransport => new HostCellTransportReport(
            row.TransportId ?? throw new InvalidOperationException("DB の報告に、搬送の番号がありません。"),
            new WorkId(Required(row.WorkId)),
            Parse<HostTransportProgress>(row.Code)),
        ContainerProgress => new HostContainerProgressReport(
            new HostCommandId(Required(row.CommandId)), new ContainerId(Required(row.WorkId)), Parse<HostTransportProgress>(row.Code), Parse<HostWaitingReason>(row.Waiting)),
        ContainerLocation => new HostContainerLocationReport(
            new ContainerId(Required(row.WorkId)),
            HostWorkPlace.Of(Parse<HostWorkPlaceKind>(row.BeforeKind), row.BeforeSerial ?? string.Empty),
            HostWorkPlace.Of(Parse<HostWorkPlaceKind>(row.AfterKind), row.AfterSerial ?? string.Empty)),
        ContainerIdMismatch => new HostContainerIdMismatchReport(new HostCommandId(Required(row.CommandId)), new ContainerId(Required(row.WorkId)), new ContainerId(Required(row.ReportedWorkId))),
        var other => throw new InvalidOperationException($"DB に、知らない種類の報告があります（{other}）。"),
    });

    private static string Required(string? value) => value ?? throw new InvalidOperationException("DB の報告に、要る項目がありません。");
}
