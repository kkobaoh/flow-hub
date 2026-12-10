using FlowHub.Identity.Contracts;
using FlowHub.Gateway;
using FlowHub.Notifications.Contracts;
using FlowHub.Traffic.Contracts;
using Microsoft.Extensions.Logging;

namespace FlowHub.Api;

/// <summary>
/// 外との窓口（FlowHub.Gateway）が受け付けなかったことを、ログに残し、画面のメッセージに残す。
/// 画面で知らせる文は、イベントの購読者（Subscriptions.cs）と同じく、組み立てで決める。
/// </summary>
internal sealed partial class GatewayAlerts(ILogger<GatewayAlerts> logger, INoticeBoard notices) : IGatewayAlerts
{
    /// <summary>ログに残す中身の長さの上限（長い中身で、ログがあふれないようにする）。</summary>
    private const int MaxLoggedBody = 500;

    public Task UnreadableAgvNotificationAsync(AgvSerialNumber agv, string body, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(body);
        var logged = body.Length > MaxLoggedBody ? $"{body[..MaxLoggedBody]}…（{body.Length}文字）" : body;
        LogUnreadable(logger, agv.ToString(), logged);
        return notices.PostAsync(
            "AGV から読めない通知が届きました",
            $"{agv} から、知らない種類か、壊れた内容の通知が届いたので、受け付けませんでした。AGV のソフトウェアと通信を確かめてください。",
            NoticeAudience.WithPermission(PermissionName.ViewMap), cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Agv} から読めない通知が届いたので、受け付けませんでした：{Body}")]
    private static partial void LogUnreadable(ILogger logger, string agv, string body);
}
