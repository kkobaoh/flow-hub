using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.HostLink.Application;
using FlowHub.HostLink.Domain;
using FlowHub.Map.Contracts;
using FlowHub.Traffic.Contracts;

namespace FlowHub.HostLink.Tests;

/// <summary>残したものを覚えておく、時間の実績の保存先。</summary>
internal sealed class MemoryProcessRepository : IHostProcessRepository
{
    public Dictionary<DeviceSerialNumber, IReadOnlyList<HostProcessRun>> Runs { get; } = [];

    public List<HostPickupWait> Waits { get; } = [];

    /// <summary>待った時間を足すときに渡された、消す境目（渡された順）。</summary>
    public List<DateTimeOffset> PurgedBefore { get; } = [];

    public Task<HostProcessRecords> LoadAsync(DateTimeOffset waitsSince, CancellationToken cancellationToken) =>
        Task.FromResult(new HostProcessRecords([.. Runs.Values.SelectMany(r => r)], [.. Waits]));

    public Task SaveRunsAsync(DeviceSerialNumber device, IReadOnlyList<HostProcessRun> runs, CancellationToken cancellationToken)
    {
        Runs[device] = runs;
        return Task.CompletedTask;
    }

    public Task AddWaitAsync(HostPickupWait wait, DateTimeOffset purgeBefore, CancellationToken cancellationToken)
    {
        Waits.Add(wait);
        PurgedBefore.Add(purgeBefore);
        return Task.CompletedTask;
    }
}

/// <summary>
/// 配車の、寄せておく頼みの口の代わり。見積もりと、寄せるか寄せないかを決めておける。頼まれたことを記録する。
/// </summary>
internal sealed class FakeApproaches : IAgvApproaches
{
    private long _nextId = 1;

    /// <summary>見積もりの答え（既定は、動く時間 60 秒）。</summary>
    public ApproachEstimate Estimate { get; set; } = new ApproachTravelTime(TimeSpan.FromSeconds(60));

    /// <summary>頼まれたときに断るか（断るなら、そのわけ）。</summary>
    public List<ApproachRefusal> Refusals { get; } = [];

    /// <summary>頼まれたら失敗するか。</summary>
    public bool FailRequests { get; set; }

    public AgvSerialNumber Agv { get; set; } = new("AG0001");

    public int Estimates { get; private set; }

    public List<(ApproachId Id, ApproachOrder Order)> Requests { get; } = [];

    public List<ApproachId> Canceled { get; } = [];

    /// <summary>頼まれたことの記録を消す（下ごしらえのあいだの寄せを、数えないため）。</summary>
    public void Forget()
    {
        Estimates = 0;
        Requests.Clear();
        Canceled.Clear();
    }

    public Task<ApproachEstimate> EstimateApproachAsync(ApproachOrder order, CancellationToken cancellationToken)
    {
        Estimates++;
        return Task.FromResult(Estimate);
    }

    public Task<ApproachRequestResult> RequestApproachAsync(ApproachOrder order, CancellationToken cancellationToken)
    {
        if (FailRequests)
        {
            throw new InvalidOperationException("配車が、寄せておく頼みを受けられません。");
        }

        if (Refusals is [var refusal, ..])
        {
            return Task.FromResult<ApproachRequestResult>(new ApproachNotStarted(refusal, "テストで断りました。"));
        }

        var id = new ApproachId(_nextId++);
        Requests.Add((id, order));
        return Task.FromResult<ApproachRequestResult>(new ApproachStarted(id, Agv, new PanelId("FRONT"), "テストで選びました。"));
    }

    public Task<ApproachCancelResult> CancelApproachAsync(ApproachId approach, CancellationToken cancellationToken)
    {
        Canceled.Add(approach);
        return Task.FromResult(ApproachCancelResult.Canceled);
    }
}
