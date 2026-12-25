using FlowHub.Api.Composition;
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
internal sealed partial class GatewayAlerts(ILogger<GatewayAlerts> logger, INoticeBoard notices, TimeProvider timeProvider) : IGatewayAlerts
{
    /// <summary>ログに残す中身の長さの上限（長い中身で、ログがあふれないようにする）。</summary>
    private const int MaxLoggedBody = 500;

    /// <summary>
    /// キーが合わない頼みを、画面で知らせる間隔（ログには毎回残す。だれでも送れる頼みなので、続けて届いても、画面のほかのメッセージを押し流さないようにする）。
    /// </summary>
    private static readonly TimeSpan KeyRejectedNoticeInterval = TimeSpan.FromMinutes(1);

    /// <summary>上位がまだ前のキーを使っていることを知らせる間隔（頼みのたびには知らせない）。</summary>
    private static readonly TimeSpan PreviousKeyNoticeInterval = TimeSpan.FromDays(1);

    private readonly Lock _keyRejected = new();
    private DateTimeOffset? _previousKeyNoticedAt;
    private DateTimeOffset? _keyRejectedNoticedAt;
    private int _keyRejectedSinceNotice;

    public Task UnreadableAgvNotificationAsync(AgvSerialNumber agv, string body, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(body);
        LogUnreadable(logger, agv.ToString(), Shorten(body));
        return notices.PostAsync(
            new("AGV から読めない通知が届きました", "Unreadable report from an AGV"),
            new($"{agv} から、知らない種類か、壊れた内容の通知が届いたので、受け付けませんでした。AGV のソフトウェアと通信を確かめてください。", $"{agv} sent a report of an unknown kind or with broken contents, so it was rejected. Check the AGV software and the network."),
            NoticeAudience.WithPermission(PermissionName.ViewMap), cancellationToken);
    }

    public Task UnreadableHostRequestAsync(string request, string body, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(body);
        LogUnreadableHost(logger, request, Shorten(body));
        return notices.PostAsync(
            new("上位システムから読めない頼みが届きました", "Unreadable request from the host system"),
            new($"上位システムから、項目が足りないか、壊れた内容の頼み（{request}）が届いたので、「読めない頼み」として断りました。上位システムの設定と通信を確かめてください。", $"The host system sent a request ({request}) with missing fields or broken contents, so it was refused as unreadable. Check the host system settings and the network."),
            NoticeAudience.WithPermission(PermissionName.ViewTransports), cancellationToken);
    }

    public Task HostKeyRejectedAsync(string request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        LogKeyRejected(logger, request);

        int others;
        lock (_keyRejected)
        {
            var now = timeProvider.GetUtcNow();
            if (_keyRejectedNoticedAt is { } last && now - last < KeyRejectedNoticeInterval)
            {
                _keyRejectedSinceNotice++;
                return Task.CompletedTask; // ログには残した。画面は、間隔が来てから、件数を添えて知らせる
            }

            others = _keyRejectedSinceNotice;
            _keyRejectedNoticedAt = now;
            _keyRejectedSinceNotice = 0;
        }

        LocalizedText suppressed = others > 0 ? new($"この1分に、ほかに {others} 件、同じわけで断りました。", $"{others} more were refused for the same reason in the last minute. ") : LocalizedText.Empty;
        return notices.PostAsync(
            new("上位システムからの頼みを、キーが合わないので断りました", "Request from the host system refused because the key did not match"),
            new($"上位システムからの窓口に、設定したキー（{HostConnectionSetting.ApiKeyKey}）と合わないキーか、キーのない頼み（{request}）が届いたので、断りました。{suppressed.Japanese}上位システムの側のキーの設定を確かめてください。", $"A request ({request}) arrived at the host system endpoint without a key, or with one that does not match the configured key ({HostConnectionSetting.ApiKeyKey}), so it was refused. {suppressed.English}Check the key configured on the host system."),
            NoticeAudience.Administrators, cancellationToken);
    }

    public Task HostPreviousKeyUsedAsync(string request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        lock (_keyRejected)
        {
            var now = timeProvider.GetUtcNow();
            if (_previousKeyNoticedAt is { } last && now - last < PreviousKeyNoticeInterval)
            {
                return Task.CompletedTask;
            }

            _previousKeyNoticedAt = now;
        }

        LogPreviousKeyUsed(logger, request);
        return notices.PostAsync(
            new("上位システムが、入れ替える前のキーを使っています", "The host system is using the previous key"),
            new($"上位システムの頼み（{request}）に、前のキーが付いていました（受け付けました）。上位システムの側のキーを、新しいものに替えてください。替わる前に設定の {HostConnectionSetting.PreviousApiKeyKey} を消すと、頼みを断ることになります。", $"A host system request ({request}) used the previous key (it was accepted). Change the key on the host system to the new one. If {HostConnectionSetting.PreviousApiKeyKey} is removed from the settings before that, its requests will be refused."),
            NoticeAudience.Administrators, cancellationToken);
    }

    private static string Shorten(string body) => body.Length > MaxLoggedBody ? $"{body[..MaxLoggedBody]}…（{body.Length}文字）" : body;

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Agv} から読めない通知が届いたので、受け付けませんでした：{Body}")]
    private static partial void LogUnreadable(ILogger logger, string agv, string body);

    [LoggerMessage(Level = LogLevel.Warning, Message = "上位システムから読めない頼み（{Request}）が届いたので、断りました：{Body}")]
    private static partial void LogUnreadableHost(ILogger logger, string request, string body);

    [LoggerMessage(Level = LogLevel.Warning, Message = "上位システムからの窓口に、キーが合わない頼み（{Request}）が届いたので、断りました。")]
    private static partial void LogKeyRejected(ILogger logger, string request);

    [LoggerMessage(Level = LogLevel.Warning, Message = "上位システムが、入れ替える前のキーを使っています（{Request}。受け付けました）。")]
    private static partial void LogPreviousKeyUsed(ILogger logger, string request);
}
