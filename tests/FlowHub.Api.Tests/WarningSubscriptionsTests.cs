using FlowHub.Identity.Contracts;
using FlowHub.BuildingBlocks;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Consumables;
using FlowHub.Consumables.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Map;
using FlowHub.Map.Contracts;
using FlowHub.Notifications;
using FlowHub.Notifications.Contracts;
using FlowHub.Traffic;
using FlowHub.ToolPlanning.Contracts;
using FlowHub.Traffic.Contracts;
using Microsoft.Extensions.Logging;
using FlowHub.Equipment.Contracts;
using FlowHub.WorkPlanning.Contracts;
using FlowHub.Works.Contracts;

namespace FlowHub.Api.Tests;

/// <summary>
/// 「ログに残して画面で知らせる」イベントを、ログに残し、画面のメッセージに残す購読者のテスト。
/// </summary>
public class WarningSubscriptionsTests
{
    private static readonly TimeProvider Time = TimeProvider.System;

    private static async Task<(LogEntry Log, Notice Notice)> PublishAsync(IIntegrationEvent integrationEvent)
    {
        using var provider = new RecordingLoggerProvider();
        using var factory = LoggerFactory.Create(builder => builder.AddProvider(provider));
        var board = InMemoryNotices.Create(Time);
        var bus = new InProcessEvents();
        var subscriptions = bus.Subscriptions;
        ApiSubscriptions.Register(subscriptions, factory, board, _ => Task.CompletedTask);

        await bus.PublishAsync(integrationEvent, TestContext.Current.CancellationToken);
        await bus.FlushAsync(TestContext.Current.CancellationToken);

        AssertEnglish(board.Recent);
        return (Assert.Single(provider.Entries), Assert.Single(board.Recent));
    }

    private static readonly AgvSerialNumber SomeAgv = new("AG0001");
    private static readonly DeviceSerialNumber SomeDevice = new("DD0001");
    private static readonly StationSerialNumber SomeStation = new("ST0002");

    /// <summary>待ちはじめや期限に1回だけ出す知らせ（ほかの知らせに押し出されない枠に残す）。</summary>
    private static readonly IIntegrationEvent[] WaitingEvents =
    [
        new TransportUnassignable(EventMetadata.CreateRoot("w", Time), new TransportId(7), "consumables", UnassignableReason.NoRoute, new CarrierTypeId("X"), new PanelId("ST")),
        new TransferOverdue(EventMetadata.CreateRoot("w", Time), new TransportId(7), "consumables", SomeAgv, "device:AA0001", TransferSide.Unload, TimeSpan.FromMinutes(5)),
        new LoadedAgvWaitingForCharge(EventMetadata.CreateRoot("w", Time), SomeAgv),
        new WorkTransportWaiting(EventMetadata.CreateRoot("w", Time), new WorkId("W-1"), WorkTransportWaitingReason.CarrierNotSet),
        new ConsumableTransportWaiting(EventMetadata.CreateRoot("w", Time), [new ConsumableId("C-1")], TransportWaitReason.NoStationForKind),
        new PlateTransportWaiting(EventMetadata.CreateRoot("w", Time), SomeDevice, 2, PlateWaitReason.CarrierNotSet),
        new StockerJammed(EventMetadata.CreateRoot("w", Time), SomeDevice, [new LackingVariety(new VarietyId("DA"), 2)]),
        new PlateShortageNoticed(EventMetadata.CreateRoot("w", Time), SomeDevice, 2, new PlateTypeId("PL"), new PlateLack([new PlaceCount(new VarietyId("DA"), 2)], [SomeStation])),
        new PlateRequestUnanswered(EventMetadata.CreateRoot("w", Time), new PlateRequestId(3), SomeStation, SomeDevice, 2),
        new ReplenishmentOverdue(EventMetadata.CreateRoot("w", Time), new VarietyId("DR-5"), 3, new DateTimeOffset(2026, 12, 11, 9, 0, 0, TimeSpan.Zero)),
        new ShipmentOverdue(EventMetadata.CreateRoot("w", Time), new ConsumableId("T-1"), SomeStation, new DateTimeOffset(2026, 12, 23, 9, 0, 0, TimeSpan.Zero)),
    ];

    [Fact]
    public async Task 待ちはじめや期限に1回だけ出す知らせは待ちの枠に残す()
    {
        foreach (var integrationEvent in WaitingEvents)
        {
            var (_, notice) = await PublishAsync(integrationEvent);

            Assert.True(notice.Kind == NoticeKind.Waiting, integrationEvent.GetType().Name);
        }
    }

    [Fact]
    public async Task 届くたびや起きるたびに出す知らせは待ちの枠に入れない()
    {
        foreach (var integrationEvent in (IIntegrationEvent[])
        [
            new MoveBlocked(EventMetadata.CreateRoot("o", Time), SomeAgv, new PanelId("T")),
            new NoChargingPortAvailable(EventMetadata.CreateRoot("o", Time), SomeAgv),
            new AgvContactLost(EventMetadata.CreateRoot("o", Time), SomeAgv, new DateTimeOffset(2026, 12, 11, 0, 30, 15, TimeSpan.Zero)),
            new AgvChargingFailed(EventMetadata.CreateRoot("o", Time), SomeAgv, new PanelId("SB2")),
        ])
        {
            var (_, notice) = await PublishAsync(integrationEvent);

            Assert.True(notice.Kind == NoticeKind.Occurrence, integrationEvent.GetType().Name);
        }
    }

    [Fact]
    public async Task 搬送の中断を警告としてログに残し画面で知らせる()
    {
        var metadata = EventMetadata.CreateRoot("transport:7", Time);

        var (log, notice) = await PublishAsync(new TransportInterrupted(metadata, new TransportId(7), "consumables"));

        Assert.Equal(LogLevel.Warning, log.Level);
        Assert.Contains("7", log.Message, StringComparison.Ordinal);
        Assert.Contains("consumables", log.Message, StringComparison.Ordinal);
        Assert.Contains("transport:7", log.Message, StringComparison.Ordinal);
        Assert.Contains(metadata.EventId.ToString(), log.Message, StringComparison.Ordinal);
        Assert.Equal("搬送を中断しました", notice.Title.Japanese);
        Assert.Contains("#7", notice.Detail.Japanese, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 予約が取れず止まっていることを警告としてログに残し画面で知らせる()
    {
        var (log, notice) = await PublishAsync(new MoveBlocked(EventMetadata.CreateRoot("transport:7", Time), new AgvSerialNumber("AG0001"), new PanelId("T")));

        Assert.Equal(LogLevel.Warning, log.Level);
        Assert.Contains("AG0001", log.Message, StringComparison.Ordinal);
        Assert.Equal("予約が取れずに止まっています", notice.Title.Japanese);
        Assert.Contains("AG0001", notice.Detail.Japanese, StringComparison.Ordinal);
        Assert.Contains("パネル T", notice.Detail.Japanese, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 行ける充電ポートがないことを警告としてログに残し画面で知らせる()
    {
        var (log, notice) = await PublishAsync(new NoChargingPortAvailable(EventMetadata.CreateRoot("charge:AG0001", Time), new AgvSerialNumber("AG0001")));

        Assert.Equal(LogLevel.Warning, log.Level);
        Assert.Equal("行ける充電ポートがありません", notice.Title.Japanese);
        Assert.Contains("AG0001", notice.Detail.Japanese, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 積んだまま充電を待っていることを警告としてログに残し画面で知らせる()
    {
        var (log, notice) = await PublishAsync(new LoadedAgvWaitingForCharge(EventMetadata.CreateRoot("charge:AG0001", Time), new AgvSerialNumber("AG0001")));

        Assert.Equal(LogLevel.Warning, log.Level);
        Assert.Contains("AG0001", log.Message, StringComparison.Ordinal);
        Assert.Equal("積んだまま充電を待っています", notice.Title.Japanese);
        Assert.Contains("AG0001", notice.Detail.Japanese, StringComparison.Ordinal);
    }

    [Fact]
    public async Task マニュアルで並べた動作を捨てたことを警告としてログに残し画面で知らせる()
    {
        var (log, notice) = await PublishAsync(new ManualStepsDropped(EventMetadata.CreateRoot("manual:AG0001", Time), new AgvSerialNumber("AG0001")));

        Assert.Equal(LogLevel.Warning, log.Level);
        Assert.Equal("マニュアルの動作を途中で止めました", notice.Title.Japanese);
        Assert.Contains("AG0001", notice.Detail.Japanese, StringComparison.Ordinal);
    }

    [Fact]
    public async Task コマンドの番号を数え直したことを警告としてログに残し画面で知らせる()
    {
        var (log, notice) = await PublishAsync(new AgvCommandNumbersRecounted(EventMetadata.CreateRoot("agv:AG0001", Time), new AgvSerialNumber("AG0001"), LastIssued: 1, LastReceived: 57));

        Assert.Equal(LogLevel.Warning, log.Level);
        Assert.Contains("AG0001", log.Message, StringComparison.Ordinal);
        Assert.Contains("57", log.Message, StringComparison.Ordinal);
        Assert.Equal("コマンドの番号を数え直しました", notice.Title.Japanese);
        Assert.Equal("AG0001 から、まだ渡していない番号 57 まで受け取ったと届きました（今の番号は 1）。番号を 58 から数え直します。DB を戻したときなどに起きます。AGV の動きを確かめてください。", notice.Detail.Japanese);
    }

    [Fact]
    public async Task 急ぎの搬送へ付け替えたことをログに残し画面で知らせる()
    {
        var (log, notice) = await PublishAsync(new TransportReassigned(EventMetadata.CreateRoot("15", Time), new AgvSerialNumber("AG0001"), new TransportId(12), new TransportId(15)));

        Assert.Equal(LogLevel.Information, log.Level);
        Assert.Equal("AGV を急ぎの搬送へ付け替えました", notice.Title.Japanese);
        Assert.Equal("AG0001 を、搬送 #12 から優先度の高い搬送 #15 へ付け替えました。#12 は割り当て待ちに戻しました。", notice.Detail.Japanese);
    }

    [Fact]
    public async Task 充電できていないことを警告としてログに残し画面で知らせる()
    {
        var (log, notice) = await PublishAsync(new AgvChargingFailed(EventMetadata.CreateRoot("agv:AG0001", Time), new AgvSerialNumber("AG0001"), new PanelId("SB2")));

        Assert.Equal(LogLevel.Warning, log.Level);
        Assert.Equal("充電できていません", notice.Title.Japanese);
        Assert.Equal("AG0001 は、充電ピンのあるパネル SB2 に止まっていますが、充電できていません。充電ピンと AGV を確かめてください。", notice.Detail.Japanese);
    }

    [Fact]
    public async Task 通信が切れているおそれを警告としてログに残し画面で知らせる()
    {
        var (log, notice) = await PublishAsync(new AgvContactLost(EventMetadata.CreateRoot("agv:AG0001", Time), new AgvSerialNumber("AG0001"), new DateTimeOffset(2026, 12, 11, 0, 30, 15, TimeSpan.Zero)));

        Assert.Equal(LogLevel.Warning, log.Level);
        Assert.Contains("AG0001", log.Message, StringComparison.Ordinal);
        Assert.Equal("AGV との通信が切れているおそれがあります", notice.Title.Japanese);
        Assert.Contains("2026-12-11T00:30:15", log.Message, StringComparison.Ordinal);
        Assert.Equal("AG0001 から GET も通知も来なくなりました。通信が切れているおそれがあるので、新しい搬送は割り当てません（予約と今の搬送はそのままです）。AGV の電源と通信を確かめてください。", notice.Detail.Japanese);
    }

    [Fact]
    public async Task 停止したときに止める場所がなかったことを警告としてログに残し画面で知らせる()
    {
        var (log, notice) = await PublishAsync(new NoParkingSpace(EventMetadata.CreateRoot("park:AG0001", Time), new AgvSerialNumber("AG0001")));

        Assert.Equal(LogLevel.Warning, log.Level);
        Assert.Equal("止める場所がなく、その場で止めました", notice.Title.Japanese);
        Assert.Contains("AG0001", notice.Detail.Japanese, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 外部との通信の失敗を相手と中身と一緒に画面で知らせる()
    {
        var (log, device) = await PublishAsync(new ExternalCallFailed(EventMetadata.CreateRoot("transport:3", Time), new DevicePartner(new DeviceSerialNumber("DD0001")), ExternalCall.TransferPermission));
        var (_, station) = await PublishAsync(new ExternalCallFailed(EventMetadata.CreateRoot("station:ST0002", Time), new StationPartner(new StationSerialNumber("ST0002")), ExternalCall.PlateRequest));
        var (_, upstream) = await PublishAsync(new ExternalCallFailed(EventMetadata.CreateRoot("replenishment:DA", Time), ExternalPartner.Upstream, ExternalCall.Replenishment));

        Assert.Equal(LogLevel.Warning, log.Level);
        Assert.Equal("外部との通信に失敗しました", device.Title.Japanese);
        Assert.Contains("装置 DD0001 への「受け渡しの許可」", device.Detail.Japanese, StringComparison.Ordinal);
        Assert.Contains("ステーション ST0002 への「プレートの頼み」", station.Detail.Japanese, StringComparison.Ordinal);
        Assert.Contains("上位システム への「補充の頼み」", upstream.Detail.Japanese, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 装置の登録と消耗品の設定がずれたまま残ったことをずれ方と一緒に画面で知らせる()
    {
        var device = new DeviceSerialNumber("DR0001");
        var (log, added) = await PublishAsync(new DeviceRegistrationDiverged(EventMetadata.CreateRoot("device:DR0001", Time), device, RegistrationDivergence.AddedWithoutSettings));
        var (_, changed) = await PublishAsync(new DeviceRegistrationDiverged(EventMetadata.CreateRoot("device:DR0001", Time), device, RegistrationDivergence.ChangedWithoutSettings));
        var (_, removed) = await PublishAsync(new DeviceRegistrationDiverged(EventMetadata.CreateRoot("device:DR0001", Time), device, RegistrationDivergence.RemovedSettingsOnly));

        Assert.Equal(LogLevel.Error, log.Level);
        Assert.Equal("装置の登録と消耗品の設定がずれています", added.Title.Japanese);
        Assert.Contains("消耗品の設定（ストッカー、置き場所）のない装置として残っています", added.Detail.Japanese, StringComparison.Ordinal);
        Assert.Contains("登録だけが変わり、消耗品の設定は前のまま", changed.Detail.Japanese, StringComparison.Ordinal);
        Assert.Contains("もう一度消してください", removed.Detail.Japanese, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ステーションの登録と消耗品の設定がずれたまま残ったことを画面で知らせる()
    {
        var (log, notice) = await PublishAsync(new StationRegistrationDiverged(EventMetadata.CreateRoot("station:ST0001", Time), new StationSerialNumber("ST0001"), RegistrationDivergence.RemovedSettingsOnly));

        Assert.Equal(LogLevel.Error, log.Level);
        Assert.Equal("ステーションの登録と消耗品の設定がずれています", notice.Title.Japanese);
        Assert.Contains("ステーション ST0001 を消すとき", notice.Detail.Japanese, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ローダーの登録とワークの設定がずれたまま残ったことを画面で知らせる()
    {
        var (log, notice) = await PublishAsync(new LoaderRegistrationDiverged(EventMetadata.CreateRoot("loader:LD0001", Time), new LoaderSerialNumber("LD0001"), LoaderDivergence.AddedWithoutSettings));

        Assert.Equal(LogLevel.Error, log.Level);
        Assert.Equal("ローダーの登録とワークの設定がずれています", notice.Title.Japanese);
        Assert.Contains("ローダー LD0001 は、設定のないローダーとして残っています", notice.Detail.Japanese, StringComparison.Ordinal);
        Assert.Equal(NoticeAudience.WithPermission(PermissionName.ViewWorks), notice.Audience); // 起きた物（ワークの設定）の閲覧の人へ（2026-12-16）
    }

    [Fact]
    public async Task 入庫したワークに仮のIDを付けたことと置ける数を超えたことを画面で知らせる()
    {
        var loader = new LoaderSerialNumber("LD0001");
        var (log, unreadable) = await PublishAsync(new WorkGivenTemporaryId(EventMetadata.CreateRoot("work-entry:LD0001", Time), new WorkId("TMP-000001"), loader, TemporaryIdReason.Unreadable));
        var (_, duplicated) = await PublishAsync(new WorkGivenTemporaryId(EventMetadata.CreateRoot("work-entry:LD0001", Time), new WorkId("TMP-000002"), loader, new IdDuplicated(new WorkId("W-1"))));
        var (_, over) = await PublishAsync(new LoaderOverfilled(EventMetadata.CreateRoot("work-entry:LD0001", Time), loader, 3, 2));

        Assert.Equal(LogLevel.Warning, log.Level);
        Assert.Contains("ID を読めなかったので、仮の ID TMP-000001", unreadable.Detail.Japanese, StringComparison.Ordinal);
        Assert.Contains("読んだ ID W-1 のワークが、すでにある", duplicated.Detail.Japanese, StringComparison.Ordinal);
        Assert.Contains("置ける数（2）より多い 3 個", over.Detail.Japanese, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 消耗品の搬送を頼めずに待っていることをわけと一緒に画面で知らせる()
    {
        ConsumableId[] ids = [new("C-1"), new("C-2")];
        var (log, unreachable) = await PublishAsync(new ConsumableTransportWaiting(EventMetadata.CreateRoot("waiting:C-1", Time), ids, TransportWaitReason.ReturnStationUnreachable));
        var (_, designated) = await PublishAsync(new ConsumableTransportWaiting(EventMetadata.CreateRoot("waiting:C-1", Time), ids, TransportWaitReason.DesignatedStationUnreachable));

        Assert.Equal(LogLevel.Warning, log.Level);
        Assert.Equal("消耗品の搬送を頼めずに待っています", unreachable.Title.Japanese);
        Assert.Contains("C-1、C-2", unreachable.Detail.Japanese, StringComparison.Ordinal);
        Assert.Contains("どこも行けません", unreachable.Detail.Japanese, StringComparison.Ordinal);
        Assert.Contains("指名した消耗品", designated.Detail.Japanese, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 回収するものの種類を扱うステーションがなくて待っていることを画面で知らせる()
    {
        ConsumableId[] ids = [new("C-1")];

        var (_, notice) = await PublishAsync(new ConsumableTransportWaiting(EventMetadata.CreateRoot("waiting:C-1", Time), ids, TransportWaitReason.NoStationForKind));

        Assert.Contains("回収する消耗品の種類を扱うステーションがなく", notice.Detail.Japanese, StringComparison.Ordinal);
        Assert.DoesNotContain("積んだまま", notice.Detail.Japanese, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 積んでいる種類をすべて扱うステーションがなくて待っていることを画面で知らせる()
    {
        ConsumableId[] ids = [new("DB-1"), new("PB-1")];
        var (_, mixed) = await PublishAsync(new ConsumableTransportWaiting(EventMetadata.CreateRoot("waiting:DB-1", Time), ids, TransportWaitReason.NoStationForAllKinds));

        Assert.Equal("消耗品の搬送を頼めずに待っています", mixed.Title.Japanese);
        Assert.Contains("DB-1、PB-1", mixed.Detail.Japanese, StringComparison.Ordinal);
        Assert.Contains("種類をすべて扱うステーションがなく", mixed.Detail.Japanese, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 積んでいるものが1種類でも種類をすべて扱うステーションがない文が読める()
    {
        // 1種類だけでも同じわけで知らせるので（FX-8）、「種類の違うものが混ざっていて」とは書かない
        var (_, single) = await PublishAsync(new ConsumableTransportWaiting(EventMetadata.CreateRoot("waiting:DB-1", Time), [new ConsumableId("DB-1")], TransportWaitReason.NoStationForAllKinds));

        Assert.Contains("DB-1", single.Detail.Japanese, StringComparison.Ordinal);
        Assert.Contains("種類をすべて扱うステーションがなく", single.Detail.Japanese, StringComparison.Ordinal);
        Assert.DoesNotContain("混ざって", single.Detail.Japanese, StringComparison.Ordinal);
    }

    [Fact]
    public async Task プレートの搬送を頼めずに待っていることをわけと一緒に画面で知らせる()
    {
        var (log, carrier) = await PublishAsync(new PlateTransportWaiting(EventMetadata.CreateRoot("plate:DD0001:2", Time), new DeviceSerialNumber("DD0001"), 2, PlateWaitReason.CarrierNotSet));
        var (_, held) = await PublishAsync(new PlateTransportWaiting(EventMetadata.CreateRoot("plate:DD0001:2", Time), new DeviceSerialNumber("DD0001"), 2, PlateWaitReason.HeldPlateUnreachable));
        var (_, unreachable) = await PublishAsync(new PlateTransportWaiting(EventMetadata.CreateRoot("plate:DD0001:2", Time), new DeviceSerialNumber("DD0001"), 2, PlateWaitReason.ReturnStationUnreachable));
        var (_, unknown) = await PublishAsync(new PlateTransportWaiting(EventMetadata.CreateRoot("plate:DD0001:2", Time), new DeviceSerialNumber("DD0001"), 2, PlateWaitReason.NoStationForKind));

        Assert.Equal(LogLevel.Warning, log.Level);
        Assert.Equal("プレートの搬送を頼めずに待っています", carrier.Title.Japanese);
        Assert.Contains("キャリアの種類", carrier.Detail.Japanese, StringComparison.Ordinal);
        Assert.Contains("積んだまま待ちます", held.Detail.Japanese, StringComparison.Ordinal);
        Assert.Contains("どこも行けません", unreachable.Detail.Japanese, StringComparison.Ordinal);
        Assert.Contains("種類を扱うステーションがなく", unknown.Detail.Japanese, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 置き場所の確かめてくださいでプレートを頼めずに待っていることを画面で知らせる()
    {
        var (log, notice) = await PublishAsync(new PlateTransportWaiting(EventMetadata.CreateRoot("plate:DD0001:2", Time), new DeviceSerialNumber("DD0001"), 2, PlateWaitReason.PlaceNeedsCheck));

        Assert.Equal(LogLevel.Warning, log.Level);
        Assert.Equal("プレートの搬送を頼めずに待っています", notice.Title.Japanese);
        Assert.Contains("所在不明", notice.Detail.Japanese, StringComparison.Ordinal);
        Assert.Contains("装置とストッカーの画面", notice.Detail.Japanese, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 記録にないプレートの回収の指示を警告としてログに残し画面で知らせる()
    {
        var (log, notice) = await PublishAsync(new UnrecordedPlateReported(EventMetadata.CreateRoot("plate:DD0001:2", Time), new DeviceSerialNumber("DD0001"), 2, Recorded: true, UnrecordedPlateReport.RecoveryInstruction));
        var (_, unknown) = await PublishAsync(new UnrecordedPlateReported(EventMetadata.CreateRoot("plate:DD0001:3", Time), new DeviceSerialNumber("DD0001"), 3, Recorded: false, UnrecordedPlateReport.RecoveryInstruction));

        Assert.Equal(LogLevel.Warning, log.Level);
        Assert.Equal("記録にないプレートの回収の指示がありました", notice.Title.Japanese);
        Assert.Contains("記録を直し、回収します", notice.Detail.Japanese, StringComparison.Ordinal);
        Assert.Contains("記録は変えていません", unknown.Detail.Japanese, StringComparison.Ordinal);
        Assert.Contains("DD0001", notice.Detail.Japanese, StringComparison.Ordinal);
        Assert.Contains("置き場所2", notice.Detail.Japanese, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 記録にないプレートの置き場所に戻したことを警告としてログに残し画面で知らせる()
    {
        var (log, notice) = await PublishAsync(new UnrecordedPlateReported(EventMetadata.CreateRoot("plate:DD0001:2", Time), new DeviceSerialNumber("DD0001"), 2, Recorded: true, UnrecordedPlateReport.ReturnedToPlate));
        var (_, unknown) = await PublishAsync(new UnrecordedPlateReported(EventMetadata.CreateRoot("plate:DD0001:3", Time), new DeviceSerialNumber("DD0001"), 3, Recorded: false, UnrecordedPlateReport.ReturnedToPlate));

        Assert.Equal(LogLevel.Warning, log.Level);
        Assert.Contains("戻しました", log.Message, StringComparison.Ordinal);
        Assert.Equal("記録にないプレートの置き場所に戻しました", notice.Title.Japanese);
        Assert.Contains("記録を直し、戻した消耗品をそのプレートに載せました", notice.Detail.Japanese, StringComparison.Ordinal);
        Assert.Contains("所在不明にしました", unknown.Detail.Japanese, StringComparison.Ordinal);
        Assert.Contains("置き場所2", notice.Detail.Japanese, StringComparison.Ordinal);
    }

    [Fact]
    public async Task プレートの応答がないことと作れないことと中身の違いを警告としてログに残し画面で知らせる()
    {
        var (log1, unanswered) = await PublishAsync(new PlateRequestUnanswered(EventMetadata.CreateRoot("plate:3", Time), new PlateRequestId(3), new StationSerialNumber("ST0002"), new DeviceSerialNumber("DD0001"), 2));
        var (_, shortage) = await PublishAsync(new PlateShortageNoticed(
            EventMetadata.CreateRoot("plate:DD0001:2", Time), new DeviceSerialNumber("DD0001"), 2, new PlateTypeId("PL"), new PlateLack([new PlaceCount(new VarietyId("DA"), 2)], [new StationSerialNumber("ST0002")])));
        var (_, mismatch) = await PublishAsync(new PlateContentsMismatched(EventMetadata.CreateRoot("plate:3", Time), new PlateRequestId(3), new StationSerialNumber("ST0002"), [new ConsumableId("C-1")]));

        Assert.Equal(LogLevel.Warning, log1.Level);
        Assert.Equal("ステーションからプレートの応答がありません", unanswered.Title.Japanese);
        Assert.Contains("DD0001 の置き場所2", unanswered.Detail.Japanese, StringComparison.Ordinal);
        Assert.Equal("プレートを作れません", shortage.Title.Japanese);
        Assert.Contains("DA が2個と、空のプレート（ST0002）", shortage.Detail.Japanese, StringComparison.Ordinal);
        Assert.Equal("プレートの中身が頼んだものと違います", mismatch.Title.Japanese);
        Assert.Contains("C-1", mismatch.Detail.Japanese, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 補充が入庫されないことを警告としてログに残し画面で知らせる()
    {
        var (log, notice) = await PublishAsync(new ReplenishmentOverdue(EventMetadata.CreateRoot("replenishment:DR-5", Time), new VarietyId("DR-5"), 3, new DateTimeOffset(2026, 12, 11, 9, 0, 0, TimeSpan.FromHours(9))));

        Assert.Equal(LogLevel.Warning, log.Level);
        Assert.Contains("DR-5", log.Message, StringComparison.Ordinal);
        Assert.Equal("補充が入庫されません", notice.Title.Japanese);
        Assert.Contains("DR-5", notice.Detail.Japanese, StringComparison.Ordinal);
        Assert.Contains("3個", notice.Detail.Japanese, StringComparison.Ordinal);
        Assert.Contains("0 に戻す", notice.Detail.Japanese, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 頼んだ出庫が終わらないことを警告としてログに残しステーションを見られる人に知らせる()
    {
        var (log, notice) = await PublishAsync(new ShipmentOverdue(EventMetadata.CreateRoot("station:ST0001", Time), new ConsumableId("T-1"), new StationSerialNumber("ST0001"), new DateTimeOffset(2026, 12, 23, 9, 0, 0, TimeSpan.FromHours(9))));

        Assert.Equal(LogLevel.Warning, log.Level);
        Assert.Contains("T-1", log.Message, StringComparison.Ordinal);
        Assert.Equal("頼んだ出庫が終わりません", notice.Title.Japanese);
        Assert.Contains("ST0001", notice.Detail.Japanese, StringComparison.Ordinal);
        Assert.Contains("取り消す", notice.Detail.Japanese, StringComparison.Ordinal);
        Assert.Equal(NoticeAudience.WithPermission("viewStation"), notice.Audience);
    }

    [Fact]
    public async Task 計画に入らないAGVへの動かす頼みを断られたことはログに残し画面では知らせない()
    {
        var (logs, notices) = await PublishAllAsync(new AgvMoveRefused(EventMetadata.CreateRoot("charge:AG0001", Time), new AgvSerialNumber("AG0001"), new PanelId("CP1"), ControlStatus.Manual));

        var log = Assert.Single(logs);
        Assert.Equal(LogLevel.Warning, log.Level);
        Assert.Contains("AG0001", log.Message, StringComparison.Ordinal);
        Assert.Contains("CP1", log.Message, StringComparison.Ordinal);
        Assert.Contains("Manual", log.Message, StringComparison.Ordinal);
        Assert.Empty(notices);
    }

    [Fact]
    public async Task 知らない搬送への遅れた知らせを捨てたことはログに残し画面では知らせない()
    {
        var (logs, notices) = await PublishAllAsync(new UnknownTransportReported(EventMetadata.CreateRoot("transport:7", Time), new TransportId(7), UnknownTransportReport.TransferCompleted));

        var log = Assert.Single(logs);
        Assert.Equal(LogLevel.Warning, log.Level);
        Assert.Contains("#7", log.Message, StringComparison.Ordinal);
        Assert.Contains("受け渡しの完了", log.Message, StringComparison.Ordinal);
        Assert.Contains("transport:7", log.Message, StringComparison.Ordinal);
        Assert.Empty(notices);
    }

    [Fact]
    public async Task 寄り道させたことは選んだわけと一緒に情報としてログに残し画面では知らせない()
    {
        var (logs, notices) = await PublishAllAsync(new AgvDetoured(EventMetadata.CreateRoot("transport:7", Time), new AgvSerialNumber("AG0002"), new PanelId("SB"), "必要時刻の遅い順に選びました。"));

        var log = Assert.Single(logs);
        Assert.Equal(LogLevel.Information, log.Level);
        Assert.Contains("AG0002", log.Message, StringComparison.Ordinal);
        Assert.Contains("SB", log.Message, StringComparison.Ordinal);
        Assert.Contains("必要時刻の遅い順に選びました。", log.Message, StringComparison.Ordinal);
        Assert.Contains("transport:7", log.Message, StringComparison.Ordinal);
        Assert.Empty(notices);
    }

    [Fact]
    public async Task ワークを運べずに待っているわけを警告としてログに残しワークを見られる人に知らせる()
    {
        var (logs, notices) = await PublishAllAsync(new WorkTransportWaiting(EventMetadata.CreateRoot("work:W-1", Time), new WorkId("W-1"), WorkTransportWaitingReason.CarrierNotSet));

        Assert.Equal(LogLevel.Warning, Assert.Single(logs).Level);
        var notice = Assert.Single(notices);
        Assert.Equal("ワークを運べません", notice.Title.Japanese);
        Assert.Contains("ワーク W-1", notice.Detail.Japanese, StringComparison.Ordinal);
        Assert.Contains("キャリアの種類を、まだ決めていません", notice.Detail.Japanese, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ワークの搬送を頼んだことは選んだわけと一緒に情報としてログに残し画面では知らせない()
    {
        var pulledAt = new DateTimeOffset(2026, 12, 21, 9, 30, 0, TimeSpan.Zero);
        var (logs, notices) = await PublishAllAsync(new WorkTransportRequested(EventMetadata.CreateRoot("transport:3", Time), new WorkId("W-1"), new TransportId(3), "loader:LD0001", "device:FR0001", 1200, pulledAt));

        var log = Assert.Single(logs);
        Assert.Equal(LogLevel.Information, log.Level);
        Assert.Contains("搬送 #3：ワーク W-1 を LD0001 から FR0001 へ", log.Message, StringComparison.Ordinal); // 文にするのは購読者
        Assert.Contains("1200 mm", log.Message, StringComparison.Ordinal);
        Assert.Contains("2026-12-21 09:30:00", log.Message, StringComparison.Ordinal);
        Assert.Empty(notices);
    }

    [Fact]
    public async Task ワークの所在不明と受け渡しの食い違いと許可を出さなかったことと送れなかったことを警告として知らせる()
    {
        var (_, lost) = await PublishAsync(new WorkLost(EventMetadata.CreateRoot("work:W-1", Time), new WorkId("W-1"), WorkLostReason.RestartedOnAgv));
        var (_, mismatch) = await PublishAsync(new WorkTransferMismatched(EventMetadata.CreateRoot("transport:3", Time), new TransportId(3), new WorkId("W-1"), new WorkId("W-X")));
        var (_, notGranted) = await PublishAsync(new WorkTransferNotGranted(EventMetadata.CreateRoot("transport:3", Time), new TransportId(3), "W-1", "device:FR0001", WorkTransferRefusal.WorkNotThere));
        var (log, failed) = await PublishAsync(new WorkTransferGrantFailed(EventMetadata.CreateRoot("transport:3", Time), new TransportId(3), new WorkId("W-1"), "FR0001", "timeout"));

        Assert.Equal(LogLevel.Warning, log.Level);
        Assert.Contains("再起動", lost.Detail.Japanese, StringComparison.Ordinal);
        Assert.Contains("W-X", mismatch.Detail.Japanese, StringComparison.Ordinal);
        Assert.Contains("FR0001", notGranted.Detail.Japanese, StringComparison.Ordinal);
        Assert.Contains("送り直しません", failed.Detail.Japanese, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 加工のリクエストの失敗と持てる数の食い違いと取り出しの食い違いを警告として知らせる()
    {
        var (log, processing) = await PublishAsync(new ProcessingRequestFailed(EventMetadata.CreateRoot("work:W-1", Time), new DeviceSerialNumber("FR0001"), new WorkId("W-1"), ProcessingFailure.Refused, "デバイスデータがない"));
        var (_, over) = await PublishAsync(new DeviceAcceptanceOverCapacity(EventMetadata.CreateRoot("device:FR0001", Time), new DeviceSerialNumber("FR0001"), 2, 2));
        var (_, taken) = await PublishAsync(new TakenOutMismatched(EventMetadata.CreateRoot("loader:LD0001", Time), new LoaderSerialNumber("LD0001"), new WorkId("W-1")));

        Assert.Equal(LogLevel.Warning, log.Level);
        Assert.Contains("要確認", processing.Detail.Japanese, StringComparison.Ordinal);
        Assert.Contains("装置の知らせを正", over.Detail.Japanese, StringComparison.Ordinal);
        Assert.Contains("記録は変えていません", taken.Detail.Japanese, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 降ろしたワークの記録がなく加工のリクエストを出せなかったことを警告として知らせる()
    {
        var (log, notice) = await PublishAsync(new ProcessingRequestFailed(EventMetadata.CreateRoot("work:W-1", Time), new DeviceSerialNumber("FR0001"), new WorkId("W-1"), ProcessingFailure.WorkMissing, "ワークの記録がありません"));

        Assert.Equal(LogLevel.Warning, log.Level);
        Assert.Contains("出せませんでした", notice.Detail.Japanese, StringComparison.Ordinal);
        Assert.Contains("ワークの記録と装置を確かめてください", notice.Detail.Japanese, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 記録と合わない加工の終わりと登録のないローダーの入庫と同じ許可の再依頼を警告として知らせる()
    {
        var (finishedLog, finished) = await PublishAsync(new ProcessingFinishedMismatched(EventMetadata.CreateRoot("device:FR0001", Time), new DeviceSerialNumber("FR0001"), new WorkId("W-9"), ProcessingFinishedResult.WorkNotFound));
        var (enteredLog, entered) = await PublishAsync(new WorkEntryFromUnknownLoader(EventMetadata.CreateRoot("work-entry:LD0009", Time), new LoaderSerialNumber("LD0009"), ReadWorkId.Unreadable));
        var (repeatedLog, repeated) = await PublishAsync(new WorkTransferPermissionRepeated(EventMetadata.CreateRoot("transport:1", Time), new TransportId(1), new WorkId("W-2"), "loader:LD0001"));

        Assert.All([finishedLog, enteredLog, repeatedLog], l => Assert.Equal(LogLevel.Warning, l.Level));
        Assert.Contains("記録にありません", finished.Detail.Japanese, StringComparison.Ordinal);
        Assert.Contains("ID の読めなかったワーク", entered.Detail.Japanese, StringComparison.Ordinal);
        Assert.Contains("もう一度は出していません", repeated.Detail.Japanese, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 受け渡しの完了を配車へ伝えられなかったことをログと画面で知らせる()
    {
        var (log, notice) = await PublishAsync(new TransferCompletionNotRelayed(EventMetadata.CreateRoot("transport:7", Time), new TransportId(7), "つながらない"));

        Assert.Equal(LogLevel.Error, log.Level);
        Assert.Contains("届け直したら、伝え直します", notice.Detail.Japanese, StringComparison.Ordinal);
    }

    [Fact]
    public void 警告のイベントを購読する()
    {
        var events = new InProcessEvents();
        var subscriptions = events.Subscriptions;
        using var factory = LoggerFactory.Create(_ => { });

        ApiSubscriptions.Register(subscriptions, factory, InMemoryNotices.Create(Time), _ => Task.CompletedTask);

        Assert.Equal([typeof(TransportInterrupted), typeof(MoveBlocked), typeof(AgvMoveRefused), typeof(TransportUnassignable), typeof(TransferOverdue), typeof(NoChargingPortAvailable), typeof(LoadedAgvWaitingForCharge), typeof(NoParkingSpace), typeof(TransportReportMismatched), typeof(TransportReassigned), typeof(UnknownTransportReported), typeof(ManualStepsDropped), typeof(AgvChargingFailed), typeof(AgvContactLost), typeof(AgvAutoRegistered), typeof(AgvReportIgnored), typeof(AgvFaulted), typeof(AgvCommandNumbersRecounted), typeof(WaitCycleDetected), typeof(AgvEscaped), typeof(AgvDetoured), typeof(EscapeImpossible), typeof(TransferMismatched), typeof(DeviceReportMismatched), typeof(StationReportMismatched), typeof(TransferPermissionRefused), typeof(PlateRequestUnanswered), typeof(ReplenishmentOverdue), typeof(ShipmentOverdue), typeof(UnrecordedPlateReported), typeof(PlateTransportWaiting), typeof(ConsumableTransportWaiting), typeof(StockerJammed), typeof(ExternalCallFailed), typeof(TransferCompletionNotRelayed), typeof(DeviceRegistrationDiverged), typeof(StationRegistrationDiverged), typeof(ContainerTransferMismatched), typeof(ContainerLocationChanged), typeof(ContainerTransferNotGranted), typeof(ContainerTransferGrantFailed), typeof(LoaderRegistrationDiverged), typeof(WorkGivenTemporaryId), typeof(LoaderOverfilled), typeof(PlateShortageNoticed), typeof(PlateContentsMismatched), typeof(StationPickFailed), typeof(PlanningDecided), typeof(WorkTransportRequested), typeof(WorkTransportWaiting), typeof(WorkLost), typeof(WorkTransferMismatched), typeof(WorkTransferNotGranted), typeof(WorkTransferGrantFailed), typeof(ProcessingRequestFailed), typeof(DeviceAcceptanceOverCapacity), typeof(TakenOutMismatched), typeof(ProcessingFinishedMismatched), typeof(WorkEntryFromUnknownLoader), typeof(WorkTransferPermissionRepeated)], events.SubscribedEventTypes);
    }

    private static async Task<(IReadOnlyList<LogEntry> Logs, IReadOnlyList<Notice> Notices)> PublishAllAsync(IIntegrationEvent integrationEvent)
    {
        using var provider = new RecordingLoggerProvider();
        using var factory = LoggerFactory.Create(builder => builder.AddProvider(provider));
        var board = InMemoryNotices.Create(Time);
        var bus = new InProcessEvents();
        var subscriptions = bus.Subscriptions;
        ApiSubscriptions.Register(subscriptions, factory, board, _ => Task.CompletedTask);

        await bus.PublishAsync(integrationEvent, TestContext.Current.CancellationToken);
        await bus.FlushAsync(TestContext.Current.CancellationToken);

        AssertEnglish(board.Recent);
        return ([.. provider.Entries], board.Recent);
    }

    /// <summary>英語の文に、日本語が混ざっていないか（訳し忘れた部分の文、日本語だけの失敗のわけなど）。</summary>
    private static void AssertEnglish(IReadOnlyList<Notice> notices) =>
        Assert.All(notices, notice => Assert.DoesNotMatch("[ぁ-んァ-ヶ一-龠、。「」（）]", notice.Title.English + notice.Detail.English));

    [Theory]
    [InlineData(IgnoredReportReason.Meaningless, "意味のわからない通知を受け付けませんでした")]
    [InlineData(IgnoredReportReason.Unexpected, "予期しない通知を無視しました")]
    public async Task 意味のわからない通知と予期しない通知は警告としてログに残し画面で知らせる(IgnoredReportReason reason, string title)
    {
        var (log, notice) = await PublishAsync(new AgvReportIgnored(EventMetadata.CreateRoot("agv:AG0001", Time), new AgvSerialNumber("AG0001"), AgvReportKind.AlarmCleared, 12, reason));

        Assert.Equal(LogLevel.Warning, log.Level);
        Assert.Contains("AG0001", log.Message, StringComparison.Ordinal);
        Assert.Contains("12", log.Message, StringComparison.Ordinal);
        Assert.Equal(title, notice.Title.Japanese);
        Assert.Contains("AG0001", notice.Detail.Japanese, StringComparison.Ordinal);
        Assert.Contains("アラームクリアの完了", notice.Detail.Japanese, StringComparison.Ordinal);
        Assert.Contains("12", notice.Detail.Japanese, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(IgnoredReportReason.Duplicate)]
    [InlineData(IgnoredReportReason.Stale)]
    [InlineData(IgnoredReportReason.InError)]
    [InlineData(IgnoredReportReason.Detached)]
    public async Task 重複と古い通知と異常のときの食い違いと切り離し中のエラーはログに残すだけ(IgnoredReportReason reason)
    {
        var (logs, notices) = await PublishAllAsync(new AgvReportIgnored(EventMetadata.CreateRoot("agv:AG0001", Time), new AgvSerialNumber("AG0001"), AgvReportKind.Moved, 12, reason));

        var log = Assert.Single(logs);
        Assert.Equal(LogLevel.Information, log.Level);
        Assert.Contains("AG0001", log.Message, StringComparison.Ordinal);
        Assert.Empty(notices);
    }

    [Fact]
    public async Task AGVが異常になったことを警告としてログに残し画面で知らせる()
    {
        var (log, notice) = await PublishAsync(new AgvFaulted(EventMetadata.CreateRoot("agv:AG0001", Time), new AgvSerialNumber("AG0001")));

        Assert.Equal(LogLevel.Warning, log.Level);
        Assert.Contains("AG0001", log.Message, StringComparison.Ordinal);
        Assert.Equal("AGV が異常になりました", notice.Title.Japanese);
        Assert.Contains("位置リセット", notice.Detail.Japanese, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 待ちの輪を警告としてログに残し画面で知らせる()
    {
        var (log, notice) = await PublishAsync(new WaitCycleDetected(EventMetadata.CreateRoot("wait-cycle", Time), [new AgvSerialNumber("AG0001"), new AgvSerialNumber("AG0002")]));

        Assert.Equal(LogLevel.Warning, log.Level);
        Assert.Contains("AG0001、AG0002", log.Message, StringComparison.Ordinal);
        Assert.Equal("AGV が互いを待って動けません", notice.Title.Japanese);
        Assert.Contains("AG0001、AG0002", notice.Detail.Japanese, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 逃がしたことを理由と一緒にログに残し画面で知らせる()
    {
        var (log, notice) = await PublishAsync(new AgvEscaped(EventMetadata.CreateRoot("agv:AG0002", Time), new AgvSerialNumber("AG0002"), new PanelId("S1"), "搬送のない AGV を選びました。"));

        Assert.Equal(LogLevel.Warning, log.Level);
        Assert.Contains("搬送のない AGV を選びました。", log.Message, StringComparison.Ordinal);
        Assert.Equal("AGV を待機パネルへ逃がしました", notice.Title.Japanese);
        Assert.Contains("AG0002", notice.Detail.Japanese, StringComparison.Ordinal);
        Assert.Contains("S1", notice.Detail.Japanese, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 逃がせないことをエラーとしてログに残し画面で知らせる()
    {
        var (log, notice) = await PublishAsync(new EscapeImpossible(EventMetadata.CreateRoot("wait-cycle", Time), [new AgvSerialNumber("AG0001"), new AgvSerialNumber("AG0002")]));

        Assert.Equal(LogLevel.Error, log.Level);
        Assert.Equal("待ちの輪を解けません", notice.Title.Japanese);
        Assert.Contains("人の操作", notice.Detail.Japanese, StringComparison.Ordinal);
        Assert.Contains("予約が取れない", notice.Detail.Japanese, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 上限まで逃がしても解けない待ちの輪はもう逃がさないわけを添えて知らせる()
    {
        var (_, notice) = await PublishAsync(new EscapeImpossible(EventMetadata.CreateRoot("wait-cycle", Time), [new AgvSerialNumber("AG0001"), new AgvSerialNumber("AG0002")])
        {
            GaveUp = [new AgvSerialNumber("AG0002")],
        });

        Assert.Contains("AG0002 は、待機パネルへ何度逃がしてもまた塞がるので、もう逃がしません", notice.Detail.Japanese, StringComparison.Ordinal);
        Assert.DoesNotContain("予約が取れない", notice.Detail.Japanese, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 搬送の段階と合わない知らせを警告としてログに残し画面で知らせる()
    {
        var (log, notice) = await PublishAsync(new TransportReportMismatched(
            EventMetadata.CreateRoot("transport:7", Time), new TransportId(7), "consumables", TransportReportKind.CarrierRaised));

        Assert.Equal(LogLevel.Warning, log.Level);
        Assert.Contains("7", log.Message, StringComparison.Ordinal);
        Assert.Contains("consumables", log.Message, StringComparison.Ordinal);
        Assert.Equal("搬送の段階と合わない知らせを無視しました", notice.Title.Japanese);
        Assert.Contains("#7", notice.Detail.Japanese, StringComparison.Ordinal);
        Assert.Contains("キャリアが上がった", notice.Detail.Japanese, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(TransferRefusalReason.NotEnoughFreeSlots, "空いているスロットが足りない")]
    [InlineData(TransferRefusalReason.NotInStocker, "ストッカーにない")]
    public async Task 受け渡しの許可を断ったことをエラーとしてログに残し画面で知らせる(TransferRefusalReason reason, string because)
    {
        var (log, notice) = await PublishAsync(new TransferPermissionRefused(
            EventMetadata.CreateRoot("transport:7", Time), new TransportId(7), new DeviceSerialNumber("D1"), reason, [new ConsumableId("C-1")]));

        Assert.Equal(LogLevel.Error, log.Level);
        Assert.Contains("D1", log.Message, StringComparison.Ordinal);
        Assert.Equal("受け渡しの許可を出せません", notice.Title.Japanese);
        Assert.Equal(NoticeAudience.WithPermission(PermissionName.ViewConsumables), notice.Audience); // 物（消耗品）の閲覧の人へ。ワークと同じ（2026-12-16）
        Assert.Contains("#7", notice.Detail.Japanese, StringComparison.Ordinal);
        Assert.Contains(because, notice.Detail.Japanese, StringComparison.Ordinal);
        Assert.Contains("C-1", notice.Detail.Japanese, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 受け渡しのIDの食い違いを警告としてログに残し画面で知らせる()
    {
        var (log, notice) = await PublishAsync(new TransferMismatched(
            EventMetadata.CreateRoot("transport:7", Time), new TransportId(7), [new ConsumableId("C-2")], [new ConsumableId("C-3")], [new ConsumableId("C-X")]));

        Assert.Equal(LogLevel.Warning, log.Level);
        Assert.Contains("C-2", log.Message, StringComparison.Ordinal);
        Assert.Equal("受け渡しの ID が食い違いました", notice.Title.Japanese);
        Assert.Contains("#7", notice.Detail.Japanese, StringComparison.Ordinal);
        Assert.Contains("C-2", notice.Detail.Japanese, StringComparison.Ordinal);
        Assert.Contains("C-3", notice.Detail.Japanese, StringComparison.Ordinal);
        Assert.Contains("C-X", notice.Detail.Japanese, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 装置の通知と記録の食い違いを警告としてログに残し画面で知らせる()
    {
        var (log, notice) = await PublishAsync(new DeviceReportMismatched(
            EventMetadata.CreateRoot("device:D1", Time), new DeviceSerialNumber("D1"), DeviceReportKind.ReturnedToStocker, [new ConsumableId("C-2")]));

        Assert.Equal(LogLevel.Warning, log.Level);
        Assert.Contains("D1", log.Message, StringComparison.Ordinal);
        Assert.Equal("装置の通知が記録と食い違いました", notice.Title.Japanese);
        Assert.Contains("ストッカーに戻した", notice.Detail.Japanese, StringComparison.Ordinal);
        Assert.Contains("C-2", notice.Detail.Japanese, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ステーションの知らせと記録の食い違いを警告としてログに残し画面で知らせる()
    {
        var (log, notice) = await PublishAsync(new StationReportMismatched(
            EventMetadata.CreateRoot("station:S1", Time), new StationSerialNumber("S1"), StationReportKind.Shipped, [new ConsumableId("C-1")]));

        Assert.Equal(LogLevel.Warning, log.Level);
        Assert.Contains("S1", log.Message, StringComparison.Ordinal);
        Assert.Equal("ステーションの知らせが記録と食い違いました", notice.Title.Japanese);
        Assert.Contains("出庫", notice.Detail.Japanese, StringComparison.Ordinal);
        Assert.Contains("C-1", notice.Detail.Japanese, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 搬送計画が選んだわけはログにだけ残し画面では知らせない()
    {
        using var provider = new RecordingLoggerProvider();
        using var factory = LoggerFactory.Create(builder => builder.AddProvider(provider));
        var board = InMemoryNotices.Create(Time);
        var bus = new InProcessEvents();
        var subscriptions = bus.Subscriptions;
        ApiSubscriptions.Register(subscriptions, factory, board, _ => Task.CompletedTask);

        await bus.PublishAsync(new PlanningDecided(EventMetadata.CreateRoot("transport:12", Time), "搬送 #12：station:ST0001 から device:AA0001 へ 2個を届ける", "DR-5：ST0001 から（選び方は近い順）"), TestContext.Current.CancellationToken);
        await bus.FlushAsync(TestContext.Current.CancellationToken);

        var log = Assert.Single(provider.Entries);
        Assert.Equal(LogLevel.Information, log.Level);
        Assert.Contains("搬送 #12", log.Message, StringComparison.Ordinal);
        Assert.Contains("選んだわけ：DR-5：ST0001 から（選び方は近い順）", log.Message, StringComparison.Ordinal);
        Assert.Empty(board.Recent);
    }

    [Fact]
    public async Task ステーションが出す消耗品の返事がないか届けられないときはログに残し初めてのときだけ画面で知らせる()
    {
        var (log, noAnswer) = await PublishAsync(new StationPickFailed(EventMetadata.CreateRoot("station:ST0001", Time), new StationSerialNumber("ST0001"), [new VarietyId("DR-5")], StationPickProblem.NoAnswer, [], FirstTime: true));
        var (_, undeliverable) = await PublishAsync(new StationPickFailed(EventMetadata.CreateRoot("station:ST0001", Time), new StationSerialNumber("ST0001"), [new VarietyId("DR-5")], StationPickProblem.Undeliverable, [new ConsumableId("T-9")], FirstTime: true));

        Assert.Equal(LogLevel.Warning, log.Level);
        Assert.Equal("ステーションから、出す消耗品の返事がありません", noAnswer.Title.Japanese);
        Assert.Contains("ST0001 に DR-5 を出すよう頼みましたが", noAnswer.Detail.Japanese, StringComparison.Ordinal);
        Assert.Contains("T-9", undeliverable.Detail.Japanese, StringComparison.Ordinal);

        using var provider = new RecordingLoggerProvider();
        using var factory = LoggerFactory.Create(builder => builder.AddProvider(provider));
        var board = InMemoryNotices.Create(Time);
        var bus = new InProcessEvents();
        var subscriptions = bus.Subscriptions;
        ApiSubscriptions.Register(subscriptions, factory, board, _ => Task.CompletedTask);
        await bus.PublishAsync(new StationPickFailed(EventMetadata.CreateRoot("station:ST0001", Time), new StationSerialNumber("ST0001"), [new VarietyId("DR-5")], StationPickProblem.NoAnswer, [], FirstTime: false), TestContext.Current.CancellationToken);
        await bus.FlushAsync(TestContext.Current.CancellationToken);
        Assert.Single(provider.Entries); // 2回目からはログだけ
        Assert.Empty(board.Recent);
    }

    [Fact]
    public async Task 運べるAGVがいない搬送を警告としてログに残し画面で知らせる()
    {
        var (log, notice) = await PublishAsync(new TransportUnassignable(EventMetadata.CreateRoot("transport:7", Time), new TransportId(7), "consumables", UnassignableReason.NoRoute, new CarrierTypeId("X"), new PanelId("ST")));

        Assert.Equal(LogLevel.Warning, log.Level);
        Assert.Equal("搬送 #7 を運べる AGV がいません", notice.Title.Japanese);
        Assert.Contains("搬送元 ST へ行けません", notice.Detail.Japanese, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ストッカーの詰まりを警告としてログに残し画面で知らせる()
    {
        var (log, notice) = await PublishAsync(new StockerJammed(EventMetadata.CreateRoot("stocker:AA0001", Time), new DeviceSerialNumber("AA0001"), [new LackingVariety(new VarietyId("DA"), 2)]));

        Assert.Equal(LogLevel.Warning, log.Level);
        Assert.Equal("AA0001 のストッカーに空きがなく、届けられません", notice.Title.Japanese);
        Assert.Contains("DA が2個足りません", notice.Detail.Japanese, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 受け渡しが終わらないことを警告としてログに残し画面で知らせる()
    {
        var (log, notice) = await PublishAsync(new TransferOverdue(EventMetadata.CreateRoot("transport:7", Time), new TransportId(7), "consumables", new AgvSerialNumber("AG0001"), "device:AA0001", TransferSide.Unload, TimeSpan.FromMinutes(5)));

        Assert.Equal(LogLevel.Warning, log.Level);
        Assert.Equal("搬送 #7 の受け渡しが終わりません", notice.Title.Japanese);
        Assert.Contains("AA0001 での降ろしを始めてから5分たちましたが", notice.Detail.Japanese, StringComparison.Ordinal);
        Assert.Contains("AG0001 はそのまま待ちます", notice.Detail.Japanese, StringComparison.Ordinal);
    }
}
