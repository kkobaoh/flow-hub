using FlowHub.Identity.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.Works.Contracts;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Notifications.Contracts;

namespace FlowHub.Api;

// ワークの管理（FlowHub.Works）のイベントの購読者。登録は Subscriptions.cs の ApiSubscriptions.Register に書く。

/// <summary>ローダーの登録（Equipment）とワークの設定が、ずれたまま残った（ユーザーがローダーを設定し直すか消す）。</summary>
internal sealed partial class LoaderRegistrationDivergedNotifier(ILogger<LoaderRegistrationDivergedNotifier> logger, INoticeBoard notices) : IEventSubscriber<LoaderRegistrationDiverged>
{
    public Task HandleAsync(LoaderRegistrationDiverged integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        var loader = integrationEvent.Loader.ToString();
        LocalizedText text = integrationEvent.Divergence switch
        {
            LoaderDivergence.AddedWithoutSettings =>
                new($"ローダー {loader} を加えるときに、ワークの設定を保存できず、ローダーの登録も取り消せませんでした。ローダー {loader} は、設定のないローダーとして残っています。設定し直すか、消してください。", $"While adding loader {loader}, its workpiece settings could not be saved and its registration could not be undone. Loader {loader} remains without settings. Configure it again or delete it."),
            LoaderDivergence.ChangedWithoutSettings =>
                new($"ローダー {loader} を変えるときに、ワークの設定を保存できず、ローダーの登録（受け渡しパネル）も戻せませんでした。登録だけが変わり、設定は前のままです。設定し直してください。", $"While changing loader {loader}, its workpiece settings could not be saved and its registration (transfer panel) could not be restored. Only the registration changed; the settings are as before. Configure it again."),
            LoaderDivergence.RemovedSettingsOnly =>
                new($"ローダー {loader} を消すときに、ワークの設定は消しましたが、ローダーの登録から消せませんでした。ローダー {loader} は、設定のないローダーとして残っています。もう一度消してください。", $"While deleting loader {loader}, its workpiece settings were deleted but its registration could not be. Loader {loader} remains without settings. Delete it again."),
            _ => throw new InvalidOperationException($"知らない、登録と設定のずれ方です（{integrationEvent.Divergence}）。"),
        };
        Log(logger, loader, integrationEvent.Divergence.ToString(), m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostAsync(new("ローダーの登録とワークの設定がずれています", "Loader registration and workpiece settings are out of step"), text, NoticeAudience.WithPermission(PermissionName.ViewWorks), cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "ローダー {Loader} の登録とワークの設定が、ずれたまま残りました（{Divergence}）。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string loader, string divergence, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>入庫したワークに、仮の ID を付けた（どちらかの記録が間違っているおそれがある。人が本当の ID に直す）。</summary>
internal sealed partial class WorkGivenTemporaryIdNotifier(ILogger<WorkGivenTemporaryIdNotifier> logger, INoticeBoard notices) : IEventSubscriber<WorkGivenTemporaryId>
{
    public Task HandleAsync(WorkGivenTemporaryId integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        LocalizedText reason = integrationEvent.Reason switch
        {
            IdUnreadable => new("ID を読めなかった", "its ID could not be read"),
            IdDuplicated { Read: var read } => new($"読んだ ID {read} のワークが、すでにある", $"a workpiece with the ID that was read ({read}) already exists"),
            _ => throw new InvalidOperationException($"知らない、仮の ID を付けたわけです（{integrationEvent.Reason}）。"),
        };
        Log(logger, integrationEvent.Work.Value, integrationEvent.Loader.Value, reason.Japanese, m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostAsync(
            new("ワークに仮の ID を付けました", "Workpiece given a temporary ID"),
            new($"ローダー {integrationEvent.Loader} に入庫したワークは、{reason.Japanese}ので、仮の ID {integrationEvent.Work} を付けました。ワークを確かめて、本当の ID に直してください。", $"The workpiece received at loader {integrationEvent.Loader} was given the temporary ID {integrationEvent.Work} because {reason.English}. Check the workpiece and enter its real ID."),
            NoticeAudience.WithPermission(PermissionName.ViewWorks),
            cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "ローダー {Loader} に入庫したワークに、仮の ID {Work} を付けました（{Reason}）。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string work, string loader, string reason, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>ローダーに、置ける数より多いワークが入庫した（知らせを正として受け付けた。食い違いを知らせる）。</summary>
internal sealed partial class LoaderOverfilledNotifier(ILogger<LoaderOverfilledNotifier> logger, INoticeBoard notices) : IEventSubscriber<LoaderOverfilled>
{
    public Task HandleAsync(LoaderOverfilled integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        Log(logger, integrationEvent.Loader.Value, integrationEvent.Count, integrationEvent.Capacity, m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostAsync(
            new("ローダーの置ける数を超えました", "Loader capacity exceeded"),
            new($"ローダー {integrationEvent.Loader} に、置ける数（{integrationEvent.Capacity}）より多い {integrationEvent.Count} 個のワークがあります。ローダーの知らせを正として受け付けました。ローダーと設定を確かめてください。", $"Loader {integrationEvent.Loader} holds {integrationEvent.Count} workpieces, more than its capacity ({integrationEvent.Capacity}). They were accepted, going by the loader's report. Check the loader and its settings."),
            NoticeAudience.WithPermission(PermissionName.ViewWorks),
            cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "ローダー {Loader} に、置ける数 {Capacity} より多い {Count} 個のワークがあります。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string loader, int count, int capacity, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>加工のリクエストを断られたか、返事がなかった（ワークを要確認にした。自動で出し直さない）。</summary>
internal sealed partial class ProcessingRequestFailedNotifier(ILogger<ProcessingRequestFailedNotifier> logger, INoticeBoard notices) : IEventSubscriber<ProcessingRequestFailed>
{
    public Task HandleAsync(ProcessingRequestFailed integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        LocalizedText what = integrationEvent.Failure switch
        {
            ProcessingFailure.Refused => new("断られました", "was refused"),
            ProcessingFailure.NoReply => new("返事がありませんでした（届いたかわかりません）", "got no reply (it may or may not have arrived)"),
            ProcessingFailure.WorkMissing => new("出せませんでした", "could not be sent"),
            _ => throw new ArgumentOutOfRangeException(nameof(integrationEvent), integrationEvent.Failure, "知らない、加工のリクエストの失敗です。"),
        };
        Log(logger, integrationEvent.Device.Value, integrationEvent.Work.Value, what.Japanese, integrationEvent.Detail, m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostAsync(
            new("加工のリクエストがうまくいきませんでした", "Processing request did not succeed"),
            integrationEvent.Failure == ProcessingFailure.WorkMissing
                ? new($"装置 {integrationEvent.Device} で降ろしたワーク {integrationEvent.Work} の加工のリクエストを{what.Japanese}（{integrationEvent.Detail}）。記録があれば要確認にしました。ワークの記録と装置を確かめてください。", $"The processing request for workpiece {integrationEvent.Work}, unloaded at device {integrationEvent.Device}, {what.English} (see the server log). If there is a record, it was marked as needing a check. Check the workpiece record and the device.")
                : new($"装置 {integrationEvent.Device} へのワーク {integrationEvent.Work} の加工のリクエストが{what.Japanese}（{integrationEvent.Detail}）。ワークを要確認にしました。出し直しません。装置を確かめてください。", $"The processing request for workpiece {integrationEvent.Work} to device {integrationEvent.Device} {what.English} (see the server log). The workpiece was marked as needing a check. The request will not be sent again. Check the device."),
            NoticeAudience.WithPermission(PermissionName.ViewWorks),
            cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "装置 {Device} へのワーク {Work} の加工のリクエストが{What}：{Detail}。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string device, string work, string what, string detail, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>持てる数の空きがないはずなのに、装置の「受け入れできる」が届いた（知らせを正とした。食い違いを知らせる）。</summary>
internal sealed partial class DeviceAcceptanceOverCapacityNotifier(ILogger<DeviceAcceptanceOverCapacityNotifier> logger, INoticeBoard notices) : IEventSubscriber<DeviceAcceptanceOverCapacity>
{
    public Task HandleAsync(DeviceAcceptanceOverCapacity integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        Log(logger, integrationEvent.Device.Value, integrationEvent.Held, integrationEvent.Capacity, m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostAsync(
            new("装置の持てる数と知らせが食い違っています", "Device report does not match its capacity"),
            new($"装置 {integrationEvent.Device} は、ワークを {integrationEvent.Held} 個持っている（届ける途中を含む）はずで、持てる数（{integrationEvent.Capacity}）に空きがありませんが、「受け入れできる」が届きました。装置の知らせを正として運びます。装置と設定を確かめてください。", $"Device {integrationEvent.Device} should already hold {integrationEvent.Held} workpieces (including those on the way) and have no room (capacity {integrationEvent.Capacity}), but it reported that it can accept one. The transport will go ahead, going by the device's report. Check the device and its settings."),
            NoticeAudience.WithPermission(PermissionName.ViewWorks),
            cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "装置 {Device} の持てる数 {Capacity} に空きがない（{Held} 個）のに、受け入れできるが届きました。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string device, int held, int capacity, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>ローダーの上にないワークについて、「取り出された」が届いた（記録は変えない）。</summary>
internal sealed partial class TakenOutMismatchedNotifier(ILogger<TakenOutMismatchedNotifier> logger, INoticeBoard notices) : IEventSubscriber<TakenOutMismatched>
{
    public Task HandleAsync(TakenOutMismatched integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        Log(logger, integrationEvent.Loader.Value, integrationEvent.Work.Value, m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostAsync(
            new("ローダーにないワークが取り出されました", "A workpiece that is not on the loader was taken out"),
            new($"ローダー {integrationEvent.Loader} から、ワーク {integrationEvent.Work} が取り出されたと知らされましたが、記録ではそのローダーの上にありません。記録は変えていません。現物を確かめてください。", $"Loader {integrationEvent.Loader} reported that workpiece {integrationEvent.Work} was taken out, but the records do not show it on that loader. The records were not changed. Check the actual workpiece."),
            NoticeAudience.WithPermission(PermissionName.ViewWorks),
            cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "ローダー {Loader} から、記録ではその上にないワーク {Work} が取り出されました。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string loader, string work, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>装置の「加工が終わった」が、記録と合わないワークについて届いた（記録は変えない。2026-12-21）。</summary>
internal sealed partial class ProcessingFinishedMismatchedNotifier(ILogger<ProcessingFinishedMismatchedNotifier> logger, INoticeBoard notices) : IEventSubscriber<ProcessingFinishedMismatched>
{
    public Task HandleAsync(ProcessingFinishedMismatched integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        LocalizedText why = integrationEvent.Result switch
        {
            ProcessingFinishedResult.WorkNotFound => new("記録にありません", "there is no record of that workpiece"),
            ProcessingFinishedResult.WorkNotOnDevice => new("記録ではその装置の上にありません", "the records do not show that workpiece on the device"),
            _ => throw new ArgumentOutOfRangeException(nameof(integrationEvent), integrationEvent.Result, "記録と合わないわけではありません。"),
        };
        Log(logger, integrationEvent.Device.Value, integrationEvent.Work.Value, why.Japanese, m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostAsync(
            new("記録と合わないワークの加工が終わったと知らされました", "Processing reported finished for a workpiece that does not match the records"),
            new($"装置 {integrationEvent.Device} から、ワーク {integrationEvent.Work} の加工が終わったと知らされましたが、そのワークは{why.Japanese}。記録は変えていません。現物と装置を確かめてください。", $"Device {integrationEvent.Device} reported that processing of workpiece {integrationEvent.Work} finished, but {why.English}. The records were not changed. Check the actual workpiece and the device."),
            NoticeAudience.WithPermission(PermissionName.ViewWorks),
            cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "装置 {Device} から、記録と合わないワーク {Work} の加工が終わったと知らされました（{Why}）。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string device, string work, string why, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>登録がないか、ワークの設定がないローダーから「入庫した」が届いた（記録は作らない。2026-12-21）。</summary>
internal sealed partial class WorkEntryFromUnknownLoaderNotifier(ILogger<WorkEntryFromUnknownLoaderNotifier> logger, INoticeBoard notices) : IEventSubscriber<WorkEntryFromUnknownLoader>
{
    public Task HandleAsync(WorkEntryFromUnknownLoader integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        LocalizedText work = integrationEvent.Read switch
        {
            WorkIdRead { Id: var id } => new($"ワーク {id}", $"workpiece {id}"),
            WorkIdUnreadable => new("ID の読めなかったワーク", "a workpiece whose ID could not be read"),
            _ => throw new ArgumentOutOfRangeException(nameof(integrationEvent), integrationEvent.Read, "知らない、読んだ ID の形です。"),
        };
        Log(logger, integrationEvent.Loader.Value, work.Japanese, m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostAsync(
            new("登録のないローダーから入庫が届きました", "Workpiece received at an unregistered loader"),
            new($"ローダー {integrationEvent.Loader} から、{work.Japanese}を入庫したと知らされましたが、そのローダーは登録がないか、ワークの設定がありません。記録は作っていません。ローダーの登録と現物を確かめてください。", $"Loader {integrationEvent.Loader} reported receiving {work.English}, but that loader is not registered or has no workpiece settings. No record was made. Check the loader registration and the actual workpiece."),
            NoticeAudience.WithPermission(PermissionName.ViewWorks),
            cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "登録がないか、ワークの設定がないローダー {Loader} から、{Work}の入庫が届きました（記録は作らない）。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string loader, string work, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>許可を出して完了を待っている搬送に、同じ受け渡しの許可がもう一度頼まれた（2回は出さない。2026-12-21）。</summary>
internal sealed partial class WorkTransferPermissionRepeatedNotifier(ILogger<WorkTransferPermissionRepeatedNotifier> logger, INoticeBoard notices) : IEventSubscriber<WorkTransferPermissionRepeated>
{
    public Task HandleAsync(WorkTransferPermissionRepeated integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        Log(logger, integrationEvent.Transport.ToString(), integrationEvent.Work.Value, integrationEvent.Endpoint, m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostAsync(
            new("同じ受け渡しの許可がもう一度頼まれました", "The same transfer permission was requested again"),
            new($"搬送 {integrationEvent.Transport} のワーク {integrationEvent.Work} の受け渡し（{integrationEvent.Endpoint}）の許可が、もう一度頼まれました。許可はもう出してあるので、もう一度は出していません。相手が許可を受け取ったか、確かめてください。", $"Permission to transfer workpiece {integrationEvent.Work} for transport {integrationEvent.Transport} ({integrationEvent.Endpoint}) was requested again. It has already been given, so it was not given again. Check whether the other side received it."),
            NoticeAudience.WithPermission(PermissionName.ViewWorks),
            cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "搬送 {Transport} のワーク {Work} の受け渡し（{Endpoint}）の許可が、もう一度頼まれました（2回は出さない）。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string transport, string work, string endpoint, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>ワークの所在がわからなくなった（運ばない。人が確かめて、取り除く。基本の原則2・5）。</summary>
internal sealed partial class WorkLostNotifier(ILogger<WorkLostNotifier> logger, INoticeBoard notices) : IEventSubscriber<WorkLost>
{
    public Task HandleAsync(WorkLost integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        LocalizedText reason = ReasonText(integrationEvent.Reason);
        Log(logger, integrationEvent.Work.Value, reason.Japanese, m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostAsync(
            new("ワークの所在がわからなくなりました", "Workpiece location is unknown"),
            new($"ワーク {integrationEvent.Work} の所在がわからなくなったので、運びません（{reason.Japanese}）。現物を確かめ、ワークの画面で取り除いてください。", $"The location of workpiece {integrationEvent.Work} is unknown, so it will not be transported ({reason.English}). Check the actual workpiece, then remove it on the workpiece screen."),
            NoticeAudience.WithPermission(PermissionName.ViewWorks),
            cancellationToken);
    }

    internal static LocalizedText ReasonText(WorkLostReason reason) => reason switch
    {
        WorkLostReason.IdMismatch => new("受け渡しで、約束と違うワークの ID が届きました", "an unexpected workpiece ID was reported at the transfer"),
        WorkLostReason.TransferInterrupted => new("受け渡しの途中で、搬送を取りやめました", "the transport was canceled during the transfer"),
        WorkLostReason.RestartedOnAgv => new("AGV の中にあったまま、システムを再起動しました", "the system was restarted while it was on an AGV"),
        _ => throw new ArgumentOutOfRangeException(nameof(reason), reason, "知らない、所在不明のわけです。"),
    };

    [LoggerMessage(Level = LogLevel.Warning, Message = "ワーク {Work} の所在がわからなくなりました：{Reason}。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string work, string reason, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>受け渡しの完了で、約束と違うワークの ID が届いた（約束したワークは所在不明にした）。</summary>
internal sealed partial class WorkTransferMismatchedNotifier(ILogger<WorkTransferMismatchedNotifier> logger, INoticeBoard notices) : IEventSubscriber<WorkTransferMismatched>
{
    public Task HandleAsync(WorkTransferMismatched integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        Log(logger, integrationEvent.Transport.ToString(), integrationEvent.Expected.Value, integrationEvent.Reported.Value, m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostAsync(
            new("受け渡したワークの ID が約束と違います", "Transferred workpiece ID was not the expected one"),
            new($"搬送 #{integrationEvent.Transport} で、ワーク {integrationEvent.Expected} を受け渡すはずが、{integrationEvent.Reported} と知らされました。{integrationEvent.Expected} を所在不明にしました。現物を確かめてください。", $"Transport #{integrationEvent.Transport} was to transfer workpiece {integrationEvent.Expected}, but {integrationEvent.Reported} was reported. {integrationEvent.Expected} was marked as location unknown. Check the actual workpiece."),
            NoticeAudience.WithPermission(PermissionName.ViewWorks),
            cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "搬送 {Transport} で受け渡したワークの ID が約束と違います（約束 {Expected}、知らせ {Reported}）。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string transport, string expected, string reported, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>記録と合わないので、ワークの受け渡しの許可を出さなかった（搬送は受け渡し待ちのまま止まる）。</summary>
internal sealed partial class WorkTransferNotGrantedNotifier(ILogger<WorkTransferNotGrantedNotifier> logger, INoticeBoard notices) : IEventSubscriber<WorkTransferNotGranted>
{
    public Task HandleAsync(WorkTransferNotGranted integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        LocalizedText reason = integrationEvent.Reason switch
        {
            WorkTransferRefusal.RequestUnreadable => new("運ぶものか受け渡しの相手が読めません", "The items to transport or the transfer partner cannot be read"),
            WorkTransferRefusal.WorkNotFound => new("そのワークの記録がありません", "There is no record of that workpiece"),
            WorkTransferRefusal.WorkNotThere => new("そのワークが、記録では受け渡しの相手のところにありません", "According to the records, that workpiece is not at the transfer partner"),
            _ => throw new ArgumentOutOfRangeException(nameof(integrationEvent), integrationEvent.Reason, "知らない、許可を出さなかったわけです。"),
        };
        var partner = TransferPartnerReference.DisplayName(integrationEvent.Partner);
        Log(logger, integrationEvent.Transport.ToString(), integrationEvent.Cargo, partner, reason.Japanese, m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostAsync(
            new("ワークの受け渡しの許可を出しませんでした", "Workpiece transfer was not permitted"),
            new($"搬送 #{integrationEvent.Transport}（ワーク {integrationEvent.Cargo}、{partner}）の受け渡しの許可を出しませんでした。{reason.Japanese}。搬送は受け渡しを待ったまま止まっています。現物を確かめ、搬送を取りやめてください。", $"The transfer for transport #{integrationEvent.Transport} (workpiece {integrationEvent.Cargo}, {partner}) was not permitted. {reason.English}. The transport is stopped, waiting for the transfer. Check the actual workpiece and cancel the transport."),
            NoticeAudience.WithPermission(PermissionName.ViewWorks),
            cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "搬送 {Transport}（ワーク {Cargo}、{Partner}）の受け渡しの許可を出しませんでした：{Reason}。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string transport, string cargo, string partner, string reason, Guid eventId, string correlationId, Guid? causationId);
}

/// <summary>装置かローダーへ、ワークの受け渡しの許可を送れなかった（送り直さない）。</summary>
internal sealed partial class WorkTransferGrantFailedNotifier(ILogger<WorkTransferGrantFailedNotifier> logger, INoticeBoard notices) : IEventSubscriber<WorkTransferGrantFailed>
{
    public Task HandleAsync(WorkTransferGrantFailed integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var m = integrationEvent.Metadata;
        Log(logger, integrationEvent.Transport.ToString(), integrationEvent.Work.Value, integrationEvent.Partner, integrationEvent.Error, m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostAsync(
            new("ワークの受け渡しの許可を送れませんでした", "Workpiece transfer permission could not be sent"),
            new($"搬送 #{integrationEvent.Transport}（ワーク {integrationEvent.Work}）の受け渡しの許可を、{integrationEvent.Partner} へ送れませんでした（{integrationEvent.Error}）。届いたかわからないので、送り直しません。{integrationEvent.Partner} を確かめてください。", $"The transfer permission for transport #{integrationEvent.Transport} (workpiece {integrationEvent.Work}) could not be sent to {integrationEvent.Partner} (see the server log). It may or may not have arrived, so it will not be sent again. Check {integrationEvent.Partner}."),
            NoticeAudience.WithPermission(PermissionName.ViewWorks),
            cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "搬送 {Transport}（ワーク {Work}）の受け渡しの許可を {Partner} へ送れませんでした：{Error}。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string transport, string work, string partner, string error, Guid eventId, string correlationId, Guid? causationId);
}
