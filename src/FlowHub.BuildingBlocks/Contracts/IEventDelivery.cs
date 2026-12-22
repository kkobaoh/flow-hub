namespace FlowHub.BuildingBlocks.Contracts;

/// <summary>
/// イベントを届ける側の口（組み立てが、後始末で呼ぶ）。公開する側の口（<see cref="IEventPublisher"/>）とは分ける。
/// 今はプロセス内で届ける <c>InProcessEvents</c>（BuildingBlocks の入り口）が実装する。失われないアウトボックス方式に替えるときは、この口の実装を差し替える（R13。2026-12-21）。
/// </summary>
public interface IEventDelivery
{
    /// <summary>手が空いているか（届けている途中のものがなく、たまっているイベントもない）。</summary>
    bool IsIdle { get; }

    /// <summary>ためておいたイベントを届ける（ほかが届けている途中なら、何もせずに戻る）。</summary>
    Task FlushAsync(CancellationToken cancellationToken);
}
