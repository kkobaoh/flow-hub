using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.Traffic.Contracts;
using FlowHub.WorkPlanning.Contracts;
using FlowHub.Works.Contracts;

namespace FlowHub.WorkPlanning.Tests;

/// <summary>
/// 仮の ID を、搬送の途中で本当の ID に直したときのテスト（docs/domain/works.md「ローダーと入出庫」）。
/// 配車・ワークの搬送計画・受け渡しは、ワークを変わらない内部の番号で覚えるので、頼んだ搬送や出した許可は止まらない。
/// 出した許可は変えず（相手は、許可で伝えた ID で完了を知らせる）、これからの受け渡しから新しい ID を伝える。
/// </summary>
public class WorkRenameDuringTransportTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 11, 9, 0, 0, TimeSpan.Zero);
    private static readonly DeviceSerialNumber Fr1 = WorkPlanningSite.Fr1;
    private static readonly WorkId Temporary = new("TMP-000001");
    private static readonly WorkId Actual = new("W-9");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>
    /// いつもの現場（W-1 は入庫済み）に、ID を読めなかったワーク（仮の ID TMP-000001）を入庫して R1 を優先度 1 で指定し、FR0001 の「受け入れできる」で搬送を頼んだ。
    /// </summary>
    private static async Task<(WorkPlanningSite Site, TransportId Transport, TransportOrder Order)> SetupAsync()
    {
        var f = await WorkPlanningSite.CreateAsync(Start, carriers: true, Token);
        Assert.Equal(new WorkEnteredTemporarily(Temporary, TemporaryIdReason.Unreadable), await f.Ledger.ReportEnteredAsync(WorkPlanningSite.Ld1, ReadWorkId.Unreadable, Token));
        Assert.Equal(DesignationResult.Designated, await f.Ledger.DesignateAsync(Temporary, new RecipeId("R1"), new WorkSizeId("12インチ"), WorkPriority.Rank(1), Token));
        await f.Ledger.ReportDeviceAcceptingAsync(Fr1, Token);
        await f.Service.ReplanAsync(Token);
        var (transport, order) = Assert.Single(f.Dispatching.Orders);
        Assert.Equal(Temporary, Assert.Single(f.Ledger.Reservations()).Work); // 優先度 1 の仮の ID のワークを選んだ
        return (f, transport, order);
    }

    private static WorkRecord Work(WorkPlanningSite f, WorkId id) => f.Ledger.Works().Single(w => w.Id == id);

    [Fact]
    public async Task 積む許可を出したあとに直しても積んだ完了を受け降ろす許可から新しいIDを伝え加工のリクエストも新しいIDで出す()
    {
        var (f, transport, order) = await SetupAsync();
        await f.RequestPermissionAsync(transport, order, TransferSide.Load, Token);

        Assert.Equal(WorkChangeResult.Saved, await f.Ledger.ReplaceTemporaryIdAsync(Temporary, Actual, Token));
        var loaded = await f.ReportCompletedAsync(transport, TransferSide.Load, Token); // 相手は、許可で伝えた仮の ID で知らせる

        Assert.Equal(WorkTransferReportResult.Recorded, loaded);
        Assert.Equal(new InAgv(transport), Work(f, Actual).Location);
        Assert.Empty(f.Events.Published.OfType<WorkTransferMismatched>());

        await f.RequestPermissionAsync(transport, order, TransferSide.Unload, Token);
        Assert.Equal(WorkTransferReportResult.Recorded, await f.ReportCompletedAsync(transport, TransferSide.Unload, Token));

        Assert.Equal([(TransferSide.Load, Temporary), (TransferSide.Unload, Actual)], f.Partners.Grants.Select(g => (g.Side, g.Work)));
        Assert.Equal(new OnDevice(Fr1, DeviceWorkPhase.Processing), Work(f, Actual).Location);
        Assert.Equal([Actual], f.Partners.ProcessingRequests);
        Assert.Empty(f.Ledger.Reservations()); // 降ろして、予約した知らせを使い切った
        Assert.Empty(f.Events.Published.OfType<WorkTransferNotGranted>());
    }

    [Fact]
    public async Task 頼んだあとに直しても積む許可を出し積んだ完了を受ける()
    {
        var (f, transport, order) = await SetupAsync();
        Assert.Equal(WorkChangeResult.Saved, await f.Ledger.ReplaceTemporaryIdAsync(Temporary, Actual, Token));

        await f.RequestPermissionAsync(transport, order, TransferSide.Load, Token);
        var loaded = await f.ReportCompletedAsync(transport, TransferSide.Load, Token);

        Assert.Equal((transport, TransferSide.Load, Actual), Assert.Single(f.Partners.Grants)); // これからの受け渡しから、新しい ID を伝える
        Assert.Equal(WorkTransferReportResult.Recorded, loaded);
        Assert.Equal(new InAgv(transport), Work(f, Actual).Location);
    }

    [Fact]
    public async Task 直したあとに積む前の搬送を取りやめたら予約を解く()
    {
        var (f, transport, _) = await SetupAsync();
        Assert.Equal(WorkChangeResult.Saved, await f.Ledger.ReplaceTemporaryIdAsync(Temporary, Actual, Token));

        await f.PublishAsync(new TransportCanceled(EventMetadata.CreateRoot($"transport:{transport}", f.Time), transport, WorkTransports.Requester, new AgvSerialNumber("AG0001"), Loaded: false), Token);

        Assert.Empty(f.Ledger.Reservations());
        Assert.Empty(f.Service.ActiveTrips());
    }

    [Fact]
    public async Task 直したあとに受け渡しの途中で取りやめたら直したワークを所在不明にする()
    {
        var (f, transport, order) = await SetupAsync();
        await f.RequestPermissionAsync(transport, order, TransferSide.Load, Token);
        Assert.Equal(WorkChangeResult.Saved, await f.Ledger.ReplaceTemporaryIdAsync(Temporary, Actual, Token));

        await f.PublishAsync(
            new TransportCanceled(EventMetadata.CreateRoot($"transport:{transport}", f.Time), transport, WorkTransports.Requester, new AgvSerialNumber("AG0001"), Loaded: false, CargoLost: true),
            Token);

        Assert.Equal(new WorkLocationUnknown(WorkLostReason.TransferInterrupted), Work(f, Actual).Location);
        Assert.Equal(Actual, Assert.Single(f.Events.Published.OfType<WorkLost>()).Work);
    }

    [Fact]
    public async Task 直したあとにワークを取り出したら積む前の搬送を取りやめる()
    {
        var (f, transport, _) = await SetupAsync();
        Assert.Equal(WorkChangeResult.Saved, await f.Ledger.ReplaceTemporaryIdAsync(Temporary, Actual, Token));

        Assert.Equal(TakenOutResult.Removed, await f.Ledger.ReportTakenOutAsync(WorkPlanningSite.Ld1, Actual, Token));
        await f.Service.OnWorkRemovedAsync(Assert.Single(f.Events.Published.OfType<WorkRemoved>()), Token);

        Assert.Equal([transport], f.Dispatching.Canceled);
        Assert.Empty(f.Service.ActiveTrips());
    }

    [Fact]
    public async Task 直しても待っているわけを知らせ直さない()
    {
        var f = await WorkPlanningSite.CreateAsync(Start, carriers: false, Token);
        await f.Ledger.ReportEnteredAsync(WorkPlanningSite.Ld1, ReadWorkId.Unreadable, Token);
        await f.Ledger.DesignateAsync(Temporary, new RecipeId("R1"), new WorkSizeId("12インチ"), WorkPriority.Rank(1), Token);
        await f.Ledger.ReportDeviceAcceptingAsync(Fr1, Token);
        await f.Service.ReplanAsync(Token);

        await f.Ledger.ReplaceTemporaryIdAsync(Temporary, Actual, Token);
        await f.Service.ReplanAsync(Token);

        Assert.Equal(
            [(Temporary, WorkTransportWaitingReason.CarrierNotSet), (WorkPlanningSite.W1, WorkTransportWaitingReason.CarrierNotSet)],
            f.Events.Published.OfType<WorkTransportWaiting>().Select(w => (w.Work, w.Reason)).OrderBy(w => w.Work.Value, StringComparer.Ordinal));
    }
}
