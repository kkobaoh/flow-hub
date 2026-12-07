using FlowHub.Traffic.Contracts;

namespace FlowHub.Gateway;

/// <summary>
/// 外との窓口が、受け付けなかったことを知らせる口。ログに残すことと、画面で知らせる文は、組み立て（FlowHub.Api）が受け持つ
/// （何を知らせるかを、組み立ての1か所にそろえるため）。
/// </summary>
public interface IGatewayAlerts
{
    /// <summary>
    /// AGV から、意味のわからない通知（知らない種類、壊れた内容）が届いたので、受け付けなかった（docs/domain.md「予期しない通知の扱い」）。
    /// </summary>
    /// <param name="body">届いた通知の中身（そのまま）。</param>
    Task UnreadableAgvNotificationAsync(AgvSerialNumber agv, string body, CancellationToken cancellationToken);
}
