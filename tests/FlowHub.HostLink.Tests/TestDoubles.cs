using FlowHub.BuildingBlocks;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.HostLink.Application;
using FlowHub.HostLink.Contracts;
using FlowHub.HostLink.Domain;
using FlowHub.Map.Contracts;
using FlowHub.Traffic.Contracts;
using FlowHub.Works.Contracts;

namespace FlowHub.HostLink.Tests;

/// <summary>交通整理の代わり：決めておいた AGV の様子を、そのまま返す。</summary>
internal sealed class FakeAgvDirectory : IAgvDirectory
{
    public List<AgvView> Views { get; } = [];

    public IReadOnlyList<AgvView> ListAgvs() => [.. Views];
}

/// <summary>公開されたイベントを、出た順に覚えてから、本物と同じ購読で届ける口へ渡す。</summary>
internal sealed class RecordingBus(InProcessEventBus bus) : IEventPublisher
{
    public List<IIntegrationEvent> Published { get; } = [];

    public Task PublishAsync<TEvent>(TEvent integrationEvent, CancellationToken cancellationToken)
        where TEvent : IIntegrationEvent
    {
        lock (Published)
        {
            Published.Add(integrationEvent);
        }

        return bus.PublishAsync(integrationEvent, cancellationToken);
    }

    public Task FlushAsync(CancellationToken cancellationToken) => bus.FlushAsync(cancellationToken);
}

/// <summary>公開されたイベントを、出た順に覚える（届けない）。</summary>
internal sealed class RecordingPublisher : IEventPublisher
{
    private readonly List<IIntegrationEvent> _published = [];

    public IReadOnlyList<IIntegrationEvent> Published
    {
        get
        {
            lock (_published)
            {
                return [.. _published];
            }
        }
    }

    public Task PublishAsync<TEvent>(TEvent integrationEvent, CancellationToken cancellationToken)
        where TEvent : IIntegrationEvent
    {
        lock (_published)
        {
            _published.Add(integrationEvent);
        }

        return Task.CompletedTask;
    }
}

/// <summary>頼まれた搬送と取りやめを覚える配車。</summary>
internal sealed class FakeDispatching : IDispatchingService
{
    private long _nextId = 1;

    public bool IsRunning { get; set; } = true;

    public bool FailRequests { get; set; }

    public List<(TransportId Id, TransportOrder Order)> Orders { get; } = [];

    public List<TransportId> Canceled { get; } = [];

    /// <summary>取りやめを頼まれたときに返す結果。</summary>
    public TransportCancelResult CancelResult { get; set; } = TransportCancelResult.Canceled;

    /// <summary>受け渡しを終えた搬送（ワークの受け渡しが伝えてくる）。</summary>
    public List<TransportId> TransfersCompleted { get; } = [];

    public Task<TransportId> RequestTransportAsync(TransportOrder order, CancellationToken cancellationToken)
    {
        if (FailRequests)
        {
            throw new IOException("配車に頼めません。");
        }

        var id = new TransportId(_nextId++);
        Orders.Add((id, order));
        return Task.FromResult(id);
    }

    public Task<TransportCancelResult> CancelAsync(TransportId id, CancellationToken cancellationToken)
    {
        Canceled.Add(id);
        return Task.FromResult(CancelResult);
    }

    public Task<TransferCompletionResult> ReportTransferCompletedAsync(TransportId id, CancellationToken cancellationToken)
    {
        TransfersCompleted.Add(id);
        return Task.FromResult(TransferCompletionResult.Accepted);
    }

    public Task<AgvTransportRequestResult> RequestTransportFromAgvAsync(AgvTransportOrder order, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<bool> CancelTransportAsync(TransportId id, CancellationToken cancellationToken) => throw new NotSupportedException();

    public TransferReadiness TransferReadinessOf(TransportId id) => throw new NotSupportedException();

    public Task<TravelDistance> EstimateDistanceAsync(DistanceStart from, PanelId destination, CancellationToken cancellationToken) => throw new NotSupportedException();
}

/// <summary>受け渡しの許可をいつも受け取る、装置とローダーの代わり。加工のリクエストを受けたら覚える（上位の頼みの搬送では、来ないはず）。</summary>
internal sealed class AcceptingPartners : ITransferDesk, IWorkProcessingGateway
{
    public List<(TransportId Transport, TransferSide Side, WorkId Work)> Grants { get; } = [];

    public List<WorkId> ProcessingRequests { get; } = [];

    /// <summary>加工のリクエストを、断るか（セルとしての窓口のテストで、ワークを要確認にする）。</summary>
    public bool RefuseProcessing { get; set; }

    public Task GrantAsync(string requester, TransferPartner partner, TransportId transport, TransferSide side, TransferContents contents, CancellationToken cancellationToken)
    {
        Grants.Add((transport, side, ((WorkTransferContents)contents).Work));
        return Task.CompletedTask;
    }

    public Task<TransferReportResult> ReportTransferCompletedAsync(TransportId transport, TransferSide side, TransferredItems transferred, CancellationToken cancellationToken) =>
        throw new NotSupportedException("テストは、完了をワークの受け渡しに直接渡します。");

    public Task<ProcessingAnswer> RequestProcessingAsync(DeviceSerialNumber device, WorkId work, DeviceDataName deviceData, CancellationToken cancellationToken)
    {
        ProcessingRequests.Add(work);
        return Task.FromResult(RefuseProcessing ? ProcessingAnswer.Refused("デバイスデータがありません。") : ProcessingAnswer.Accepted);
    }
}

/// <summary>
/// 上位の代わり：届いた報告を覚える。<see cref="Fail"/> なら届かない（例外）。<see cref="Silent"/> なら返事をしない（呼んだ側が時間切れで取りやめるまで、終わらない）。
/// </summary>
internal sealed class RecordingSink : IHostReportSink
{
    private readonly List<HostReport> _received = [];
    private readonly List<long> _attempts = [];

    public bool Fail { get; set; }

    public bool Silent { get; set; }

    /// <summary>届いた報告（届いた順）。</summary>
    public IReadOnlyList<HostReport> Received
    {
        get
        {
            lock (_received)
            {
                return [.. _received];
            }
        }
    }

    /// <summary>送ろうとした報告の連番（届かなかったものも。送ろうとした順）。</summary>
    public IReadOnlyList<long> Attempts
    {
        get
        {
            lock (_received)
            {
                return [.. _attempts];
            }
        }
    }

    private int _checks;

    /// <summary>送ろうとした、中身のない確かめの回数（届かなかったものも）。</summary>
    public int Checks => Volatile.Read(ref _checks);

    public async Task CheckAsync(CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _checks);
        if (Silent)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        }

        if (Fail)
        {
            throw new IOException("上位に届きません。");
        }
    }

    public async Task SendAsync(HostReport report, CancellationToken cancellationToken)
    {
        lock (_received)
        {
            _attempts.Add(report.Sequence);
        }

        if (Silent)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        }

        if (Fail)
        {
            throw new IOException("上位に届きません。");
        }

        lock (_received)
        {
            _received.Add(report);
        }
    }
}

/// <summary>残したものを覚えておく、報告の帳面の保存先（再起動で戻るかを確かめる）。</summary>
internal sealed class MemoryReportRepository : IHostReportRepository
{
    private readonly Lock _lock = new();
    private HostReportQueue _saved = HostReportQueue.Empty;

    public bool FailDeletes { get; set; }

    public HostReportQueue Saved
    {
        get
        {
            lock (_lock)
            {
                return _saved;
            }
        }
    }

    public Task<HostReportQueue> LoadAsync(CancellationToken cancellationToken) => Task.FromResult(Saved);

    public Task SaveAsync(long lastSequence, IReadOnlyList<HostReport> added, IReadOnlyList<long> dropped, CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            _saved = new HostReportQueue(lastSequence, [.. _saved.Pending.Where(r => !dropped.Contains(r.Sequence)), .. added]);
        }

        return Task.CompletedTask;
    }

    public Task DeleteAsync(long sequence, CancellationToken cancellationToken)
    {
        if (FailDeletes)
        {
            throw new IOException("消せません。");
        }

        lock (_lock)
        {
            _saved = _saved.Without(sequence);
        }

        return Task.CompletedTask;
    }
}

/// <summary>残したものを覚えておく、受けた頼みの保存先。<see cref="FailSaves"/> なら、保存に失敗する。</summary>
internal sealed class MemoryCommandRepository : IHostCommandRepository
{
    public Dictionary<HostCommandId, HostCommand> Saved { get; } = [];

    public bool FailSaves { get; set; }

    public Task<IReadOnlyList<HostCommand>> LoadAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<HostCommand>>([.. Saved.Values]);

    public Task SaveAsync(HostCommand command, CancellationToken cancellationToken)
    {
        if (FailSaves)
        {
            throw new IOException("保存できません。");
        }

        Saved[command.Request.Command] = command;
        return Task.CompletedTask;
    }

    public Task DeleteAsync(IReadOnlyCollection<HostCommandId> commands, CancellationToken cancellationToken)
    {
        foreach (var command in commands)
        {
            Saved.Remove(command);
        }

        return Task.CompletedTask;
    }
}

/// <summary>残したものを覚えておく、装置とローダーの知らせの覚えの保存先。</summary>
internal sealed class MemoryEquipmentRepository : IHostEquipmentRepository
{
    public Dictionary<WorkAcceptor, HostHeardEquipment> Saved { get; } = [];

    public Task<IReadOnlyList<HostHeardEquipment>> LoadAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<HostHeardEquipment>>([.. Saved.Values]);

    public Task SaveAsync(HostHeardEquipment heard, CancellationToken cancellationToken)
    {
        Saved[heard.Place] = heard;
        return Task.CompletedTask;
    }
}
