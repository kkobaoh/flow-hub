using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.HostLink.Contracts;
using FlowHub.HostLink.Domain;
using FlowHub.Works.Contracts;

namespace FlowHub.HostLink.Tests;

/// <summary>
/// 上位への報告の並べ方（連番、上限）と、出来事を報告にする決まり（docs/domain/host-link.md「上位への報告」）。副作用のない計算。
/// </summary>
public class HostReportRulesTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 14, 9, 0, 0, TimeSpan.Zero);
    private static readonly LoaderSerialNumber Ld1 = new("LD0001");
    private static readonly DeviceSerialNumber Fr1 = new("FR0001");
    private static readonly TransportId T1 = new(1);

    private static HostOperationReport Operation(HostOperationState state) => new(state);

    [Fact]
    public void 報告には作った順に続きの連番と時刻を付ける()
    {
        var queue = HostReportQueue.Empty with { LastSequence = 41 };

        var first = queue.Append([Operation(HostOperationState.Started), Operation(HostOperationState.Stopped)], Now, capacity: 10);
        var second = first.Next.Append([Operation(HostOperationState.Started)], Now.AddSeconds(1), capacity: 10);

        Assert.Equal([42L, 43L], first.Added.Select(r => r.Sequence));
        Assert.All(first.Added, r => Assert.Equal(Now, r.At));
        Assert.Equal(new HostReport(44, Now.AddSeconds(1), Operation(HostOperationState.Started)), Assert.Single(second.Added));
        Assert.Equal([42L, 43L, 44L], second.Next.Pending.Select(r => r.Sequence));
        Assert.Equal(44, second.Next.LastSequence);
        Assert.Empty(second.Dropped);
        Assert.Equal(42, second.Next.Oldest?.Sequence); // 送るのは、古いものから
    }

    [Theory]
    [InlineData(3, 1, new long[0], new long[] { 1, 2, 3 })] // ちょうど上限：捨てない
    [InlineData(3, 2, new long[] { 1 }, new long[] { 2, 3, 4 })] // 上限を1件超えた：一番古いものを捨てる
    [InlineData(1, 3, new long[] { 1, 2, 3, 4 }, new long[] { 5 })] // 足したものまで超えたら、足したものも古いほうから捨てる
    public void 上限を超えたら古いものから捨てる(int capacity, int appended, long[] dropped, long[] kept)
    {
        var queue = HostReportQueue.Empty.Append([Operation(HostOperationState.Started), Operation(HostOperationState.Stopped)], Now, capacity: 10).Next;

        var result = queue.Append([.. Enumerable.Repeat(Operation(HostOperationState.Started), appended)], Now, capacity);

        Assert.Equal(dropped, result.Dropped.Select(r => r.Sequence));
        Assert.Equal(kept, result.Next.Pending.Select(r => r.Sequence));
        Assert.Equal(kept.Where(s => s > 2), result.Added.Select(r => r.Sequence)); // 残すのは、捨てなかったものだけ
        Assert.Equal(2 + appended, result.Next.LastSequence); // 捨てても、連番は戻さない
    }

    [Fact]
    public void 届いた報告は帳面から消し連番は戻さない()
    {
        var queue = HostReportQueue.Empty.Append([Operation(HostOperationState.Started), Operation(HostOperationState.Stopped)], Now, capacity: 10).Next;

        var delivered = queue.Without(1);

        Assert.Equal([2L], delivered.Pending.Select(r => r.Sequence));
        Assert.Equal(2, delivered.LastSequence);
        Assert.Same(delivered, delivered.Without(1)); // もう消した（捨てた）報告
        Assert.Null(delivered.Without(2).Oldest);
    }

    [Fact]
    public void 上限は1件以上()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => HostReportQueue.Empty.Append([Operation(HostOperationState.Started)], Now, capacity: 0));
    }

    public static TheoryData<string, string, bool> LocationChanges => new()
    {
        { "loader:LD0001", "agv", true },
        { "agv", "device:FR0001", true },
        { "device:FR0001", "unknown", true },
        { "device:FR0001:processing", "device:FR0001:finished", false }, // 同じ装置の上で、段階だけが変わった（上位に答える形では同じ）
        { "unknown", "loader:LD0001", true }, // 人が所在を直した
    };

    private static WorkLocation Location(string text) => text.Split(':') switch
    {
        ["loader", var loader] => new OnLoader(new LoaderSerialNumber(loader)),
        ["device", var device] => new OnDevice(new DeviceSerialNumber(device), DeviceWorkPhase.Processing),
        ["device", var device, "finished"] => new OnDevice(new DeviceSerialNumber(device), DeviceWorkPhase.Finished),
        ["device", var device, _] => new OnDevice(new DeviceSerialNumber(device), DeviceWorkPhase.Processing),
        ["agv"] => new InAgv(T1),
        _ => new WorkLocationUnknown(WorkLostReason.TransferInterrupted),
    };

    [Theory]
    [MemberData(nameof(LocationChanges))]
    public void 所在の変化は上位に答える形で変わったときだけ報告する(string before, string after, bool reported)
    {
        var work = new WorkId("W-1");

        var report = HostEventReports.LocationChange(work, Location(before), Location(after));

        Assert.Equal(reported, report is not null);
        if (report is not null)
        {
            Assert.Equal(new HostWorkLocationReport(work, HostWorkPlace.Of(Location(before)), HostWorkPlace.Of(Location(after))), report);
        }
    }

    [Fact]
    public void 所在の変化から積んだと降ろしたを読む()
    {
        var onLoader = new OnLoader(Ld1);
        var onDevice = new OnDevice(Fr1, DeviceWorkPhase.Processing);
        var inAgv = new InAgv(T1);
        var lost = new WorkLocationUnknown(WorkLostReason.IdMismatch);

        Assert.Equal((T1, HostTransportProgress.Loaded), HostEventReports.ProgressOf(onLoader, inAgv));
        Assert.Equal((T1, HostTransportProgress.Unloaded), HostEventReports.ProgressOf(inAgv, onDevice));
        Assert.Equal((T1, HostTransportProgress.Unloaded), HostEventReports.ProgressOf(inAgv, onLoader));
        Assert.Null(HostEventReports.ProgressOf(inAgv, lost)); // 所在不明にしただけ（降ろしたかは、わからない）
        Assert.Null(HostEventReports.ProgressOf(lost, onLoader)); // 人が直した
        Assert.Null(HostEventReports.ProgressOf(onDevice, new OnDevice(Fr1, DeviceWorkPhase.Finished)));
    }

    [Theory]
    [InlineData(UnassignableReason.NoAgvForCarrier, HostWaitingReason.NoAgvForCarrier)]
    [InlineData(UnassignableReason.NoAgvForSpecialTransfer, HostWaitingReason.NoAgvForSpecialTransfer)]
    [InlineData(UnassignableReason.NoRoute, HostWaitingReason.NoRoute)]
    public void 運べるAGVがいないわけを待っているわけにする(UnassignableReason reason, HostWaitingReason expected)
    {
        Assert.Equal(expected, HostEventReports.WaitingOf(reason));
    }

    [Theory]
    [InlineData(TransportCancelResult.Canceled, HostCancelResult.Canceled)]
    [InlineData(TransportCancelResult.Canceling, HostCancelResult.StoppingAfterTransfer)]
    [InlineData(TransportCancelResult.Completing, HostCancelResult.CompletingTransport)]
    [InlineData(TransportCancelResult.NotCancelable, HostCancelResult.NotCancelable)]
    [InlineData(TransportCancelResult.UnknownTransport, HostCancelResult.NotCancelable)] // 配車がもう覚えていない搬送
    public void 取りやめの結果は画面の取りやめと同じ決まり(TransportCancelResult result, HostCancelResult expected)
    {
        Assert.Equal(expected, HostEventReports.CancelResultOf(result));
    }

    [Fact]
    public void 待っているわけは進み具合が待っているのときだけ添える()
    {
        var command = new HostCommandId("C-1");

        Assert.Throws<ArgumentException>(() => new HostTransportProgressReport(command, HostTransportProgress.Waiting, HostWaitingReason.NotWaiting));
        Assert.Throws<ArgumentException>(() => new HostTransportProgressReport(command, HostTransportProgress.Loaded, HostWaitingReason.NoRoute));
        Assert.Equal(HostWaitingReason.NotWaiting, new HostTransportProgressReport(command, HostTransportProgress.Loaded).Waiting);
    }

    [Fact]
    public void コマンドIDといるところは作るときに確かめる()
    {
        Assert.Throws<ArgumentException>(() => new HostCommandId(" "));
        Assert.Throws<ArgumentException>(() => new HostCommandId(new string('a', HostCommandId.MaxLength + 1)));
        Assert.Equal("C-1", new HostCommandId(" C-1 ").Value);
        Assert.Throws<ArgumentException>(() => HostWorkPlace.Of(HostWorkPlaceKind.Loader, ""));
        Assert.Throws<ArgumentException>(() => HostWorkPlace.Of(HostWorkPlaceKind.Agv, "LD0001"));
        Assert.Throws<ArgumentOutOfRangeException>(() => HostWorkPlace.Of((HostWorkPlaceKind)99, ""));
        Assert.Equal(HostWorkPlace.Of(new OnLoader(Ld1)), HostWorkPlace.Of(HostWorkPlaceKind.Loader, "LD0001"));
        Assert.Equal(HostWorkPlace.Outside, HostWorkPlace.Of(HostWorkPlaceKind.Outside, ""));
    }
}
