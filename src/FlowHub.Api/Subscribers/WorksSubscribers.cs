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
        var text = integrationEvent.Divergence switch
        {
            LoaderDivergence.AddedWithoutSettings =>
                $"ローダー {loader} を加えるときに、ワークの設定を保存できず、ローダーの登録も取り消せませんでした。ローダー {loader} は、設定のないローダーとして残っています。設定し直すか、消してください。",
            LoaderDivergence.ChangedWithoutSettings =>
                $"ローダー {loader} を変えるときに、ワークの設定を保存できず、ローダーの登録（受け渡しパネル）も戻せませんでした。登録だけが変わり、設定は前のままです。設定し直してください。",
            LoaderDivergence.RemovedSettingsOnly =>
                $"ローダー {loader} を消すときに、ワークの設定は消しましたが、ローダーの登録から消せませんでした。ローダー {loader} は、設定のないローダーとして残っています。もう一度消してください。",
            _ => throw new InvalidOperationException($"知らない、登録と設定のずれ方です（{integrationEvent.Divergence}）。"),
        };
        Log(logger, loader, integrationEvent.Divergence.ToString(), m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostAsync("ローダーの登録とワークの設定がずれています", text, NoticeAudience.WithPermission(PermissionName.ViewWorks), cancellationToken);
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
        var reason = integrationEvent.Reason switch
        {
            IdUnreadable => "ID を読めなかった",
            IdDuplicated { Read: var read } => $"読んだ ID {read} のワークが、すでにある",
            _ => throw new InvalidOperationException($"知らない、仮の ID を付けたわけです（{integrationEvent.Reason}）。"),
        };
        Log(logger, integrationEvent.Work.Value, integrationEvent.Loader.Value, reason, m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostAsync(
            "ワークに仮の ID を付けました",
            $"ローダー {integrationEvent.Loader} に入庫したワークは、{reason}ので、仮の ID {integrationEvent.Work} を付けました。ワークを確かめて、本当の ID に直してください。",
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
            "ローダーの置ける数を超えました",
            $"ローダー {integrationEvent.Loader} に、置ける数（{integrationEvent.Capacity}）より多い {integrationEvent.Count} 個のワークがあります。ローダーの知らせを正として受け付けました。ローダーと設定を確かめてください。",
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
        var what = integrationEvent.Failure switch
        {
            ProcessingFailure.Refused => "断られました",
            ProcessingFailure.NoReply => "返事がありませんでした（届いたかわかりません）",
            ProcessingFailure.WorkMissing => "出せませんでした",
            _ => throw new ArgumentOutOfRangeException(nameof(integrationEvent), integrationEvent.Failure, "知らない、加工のリクエストの失敗です。"),
        };
        Log(logger, integrationEvent.Device.Value, integrationEvent.Work.Value, what, integrationEvent.Detail, m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostAsync(
            "加工のリクエストがうまくいきませんでした",
            integrationEvent.Failure == ProcessingFailure.WorkMissing
                ? $"装置 {integrationEvent.Device} で降ろしたワーク {integrationEvent.Work} の加工のリクエストを{what}（{integrationEvent.Detail}）。記録があれば要確認にしました。ワークの記録と装置を確かめてください。"
                : $"装置 {integrationEvent.Device} へのワーク {integrationEvent.Work} の加工のリクエストが{what}（{integrationEvent.Detail}）。ワークを要確認にしました。出し直しません。装置を確かめてください。",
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
            "装置の持てる数と知らせが食い違っています",
            $"装置 {integrationEvent.Device} は、ワークを {integrationEvent.Held} 個持っている（届ける途中を含む）はずで、持てる数（{integrationEvent.Capacity}）に空きがありませんが、「受け入れできる」が届きました。装置の知らせを正として運びます。装置と設定を確かめてください。",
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
            "ローダーにないワークが取り出されました",
            $"ローダー {integrationEvent.Loader} から、ワーク {integrationEvent.Work} が取り出されたと知らされましたが、記録ではそのローダーの上にありません。記録は変えていません。現物を確かめてください。",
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
        var why = integrationEvent.Result switch
        {
            ProcessingFinishedResult.WorkNotFound => "記録にありません",
            ProcessingFinishedResult.WorkNotOnDevice => "記録ではその装置の上にありません",
            _ => throw new ArgumentOutOfRangeException(nameof(integrationEvent), integrationEvent.Result, "記録と合わないわけではありません。"),
        };
        Log(logger, integrationEvent.Device.Value, integrationEvent.Work.Value, why, m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostAsync(
            "記録と合わないワークの加工が終わったと知らされました",
            $"装置 {integrationEvent.Device} から、ワーク {integrationEvent.Work} の加工が終わったと知らされましたが、そのワークは{why}。記録は変えていません。現物と装置を確かめてください。",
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
        var work = integrationEvent.Read switch
        {
            WorkIdRead { Id: var id } => $"ワーク {id}",
            WorkIdUnreadable => "ID の読めなかったワーク",
            _ => throw new ArgumentOutOfRangeException(nameof(integrationEvent), integrationEvent.Read, "知らない、読んだ ID の形です。"),
        };
        Log(logger, integrationEvent.Loader.Value, work, m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostAsync(
            "登録のないローダーから入庫が届きました",
            $"ローダー {integrationEvent.Loader} から、{work}を入庫したと知らされましたが、そのローダーは登録がないか、ワークの設定がありません。記録は作っていません。ローダーの登録と現物を確かめてください。",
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
            "同じ受け渡しの許可がもう一度頼まれました",
            $"搬送 {integrationEvent.Transport} のワーク {integrationEvent.Work} の受け渡し（{integrationEvent.Endpoint}）の許可が、もう一度頼まれました。許可はもう出してあるので、もう一度は出していません。相手が許可を受け取ったか、確かめてください。",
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
        var reason = ReasonText(integrationEvent.Reason);
        Log(logger, integrationEvent.Work.Value, reason, m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostAsync(
            "ワークの所在がわからなくなりました",
            $"ワーク {integrationEvent.Work} の所在がわからなくなったので、運びません（{reason}）。現物を確かめ、ワークの画面で取り除いてください。",
            NoticeAudience.WithPermission(PermissionName.ViewWorks),
            cancellationToken);
    }

    internal static string ReasonText(WorkLostReason reason) => reason switch
    {
        WorkLostReason.IdMismatch => "受け渡しで、約束と違うワークの ID が届きました",
        WorkLostReason.TransferInterrupted => "受け渡しの途中で、搬送を取りやめました",
        WorkLostReason.RestartedOnAgv => "AGV の中にあったまま、システムを再起動しました",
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
            "受け渡したワークの ID が約束と違います",
            $"搬送 #{integrationEvent.Transport} で、ワーク {integrationEvent.Expected} を受け渡すはずが、{integrationEvent.Reported} と知らされました。{integrationEvent.Expected} を所在不明にしました。現物を確かめてください。",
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
        var reason = integrationEvent.Reason switch
        {
            WorkTransferRefusal.RequestUnreadable => "運ぶものか受け渡しの相手が読めません",
            WorkTransferRefusal.WorkNotFound => "そのワークの記録がありません",
            WorkTransferRefusal.WorkNotThere => "そのワークが、記録では受け渡しの相手のところにありません",
            _ => throw new ArgumentOutOfRangeException(nameof(integrationEvent), integrationEvent.Reason, "知らない、許可を出さなかったわけです。"),
        };
        var partner = TransferPartnerReference.DisplayName(integrationEvent.Partner);
        Log(logger, integrationEvent.Transport.ToString(), integrationEvent.Cargo, partner, reason, m.EventId, m.CorrelationId, m.CausationId);
        return notices.PostAsync(
            "ワークの受け渡しの許可を出しませんでした",
            $"搬送 #{integrationEvent.Transport}（ワーク {integrationEvent.Cargo}、{partner}）の受け渡しの許可を出しませんでした。{reason}。搬送は受け渡しを待ったまま止まっています。現物を確かめ、搬送を取りやめてください。",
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
            "ワークの受け渡しの許可を送れませんでした",
            $"搬送 #{integrationEvent.Transport}（ワーク {integrationEvent.Work}）の受け渡しの許可を、{integrationEvent.Partner} へ送れませんでした（{integrationEvent.Error}）。届いたかわからないので、送り直しません。{integrationEvent.Partner} を確かめてください。",
            NoticeAudience.WithPermission(PermissionName.ViewWorks),
            cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "搬送 {Transport}（ワーク {Work}）の受け渡しの許可を {Partner} へ送れませんでした：{Error}。EventId={EventId} CorrelationId={CorrelationId} CausationId={CausationId}")]
    private static partial void Log(ILogger logger, string transport, string work, string partner, string error, Guid eventId, string correlationId, Guid? causationId);
}
