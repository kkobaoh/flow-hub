using FlowHub.Traffic.Contracts;

namespace FlowHub.Gateway;

/// <summary>
/// 外との窓口が、受け付けなかったことを知らせる口。ログに残すことと、画面で知らせる文は、組み立て（FlowHub.Api）が受け持つ
/// （何を知らせるかを、組み立ての1か所にそろえるため）。
/// </summary>
public interface IGatewayAlerts
{
    /// <summary>
    /// AGV から、意味のわからない通知（知らない種類、壊れた内容）が届いたので、受け付けなかった（docs/domain/traffic.md「予期しない通知の扱い」）。
    /// </summary>
    /// <param name="body">届いた通知の中身（そのまま）。</param>
    Task UnreadableAgvNotificationAsync(AgvSerialNumber agv, string body, CancellationToken cancellationToken);

    /// <summary>
    /// 上位システムから、読めない頼み（項目が足りない、値の型が違う、壊れた内容）が届いたので、「読めない頼み」で断った（docs/host-protocol.md）。
    /// </summary>
    /// <param name="request">どの頼みか（HTTP のメソッドと道）。</param>
    /// <param name="body">届いた頼みの中身（そのまま）。</param>
    Task UnreadableHostRequestAsync(string request, string body, CancellationToken cancellationToken);

    /// <summary>
    /// 上位からの窓口に、設定したキーと合わないキー（または、キーなし）の頼みが届いたので、401 で断った（docs/host-protocol.md「認証」）。
    /// 送ってきたキーは、渡さない（ログに出さないため）。
    /// </summary>
    /// <param name="request">どの頼みか（HTTP のメソッドと道）。</param>
    Task HostKeyRejectedAsync(string request, CancellationToken cancellationToken);

    /// <summary>上位システムが、入れ替える前のキーを使っている（受け付けた。前のキーを消すと、断ることになる）。</summary>
    /// <param name="request">どの頼みか（HTTP のメソッドと道）。</param>
    Task HostPreviousKeyUsedAsync(string request, CancellationToken cancellationToken);
}
