namespace FlowHub.Traffic.Contracts;

/// <summary>
/// AGV とやり取りする窓口（外部との窓口のプロジェクト）が使う、交通整理の入り口。
/// コマンドの取り出し、位置の問い合わせ、通知の受け付けを、交通整理の公開の形（<see cref="AgvOutgoingCommand"/>、<see cref="AgvReport"/>）で行う。
/// </summary>
public interface IAgvLink
{
    /// <summary>
    /// AGV が GET してきた。未登録の AGV なら、種類を決めないまま登録する（画面で知らせる）。
    /// </summary>
    Task<AgvLinkContact> ContactAsync(AgvSerialNumber id, CancellationToken cancellationToken);

    /// <summary>通知を送ってきた AGV の扱い（通知では、未登録の AGV を登録しない）。</summary>
    AgvLinkSender Sender(AgvSerialNumber id);

    /// <summary>その AGV に、次に何か変わったら終わるタスク（渡すコマンドができるのを待つため。取り出す前に用意する）。</summary>
    Task NextChangeAsync(AgvSerialNumber id);

    /// <summary>まだ受け取っていないコマンドを取り出す。</summary>
    /// <param name="lastReceived">AGV が最後に受け取ったコマンドの番号（まだなければ -1）。</param>
    Task<IReadOnlyList<AgvOutgoingCommand>> TakeCommandsAsync(AgvSerialNumber id, long lastReceived, CancellationToken cancellationToken);

    /// <summary>AGV に教える今の位置（わかっている位置か、わからないか）。</summary>
    Task<AgvLinkPositionAnswer> PositionAsync(AgvSerialNumber id, CancellationToken cancellationToken);

    /// <summary>AGV からの通知を受け付ける。</summary>
    Task ReportAsync(AgvSerialNumber id, AgvReport report, CancellationToken cancellationToken);
}
