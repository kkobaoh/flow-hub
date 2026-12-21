namespace FlowHub.BuildingBlocks.Contracts;

/// <summary>
/// イベントを受けた処理（ハンドラー）が失敗した。どのイベントを、どのハンドラーが、どの流れで処理しそこねたかを持つ。
/// 自動ではやり直さない。受け取った側が、わけをログと画面で知らせ、人が確かめる（docs/domain/system.md「応答時間」）。
/// </summary>
/// <remarks><see cref="AggregateException.InnerExceptions"/> は、ハンドラーが投げた例外そのもの（<see cref="Failures"/> と同じ順）。</remarks>
public sealed class EventDeliveryException : AggregateException
{
    public EventDeliveryException()
    {
        Failures = [];
    }

    public EventDeliveryException(string message)
        : base(message)
    {
        Failures = [];
    }

    public EventDeliveryException(string message, Exception innerException)
        : base(message, innerException)
    {
        Failures = [];
    }

    public EventDeliveryException(IReadOnlyList<EventHandlingFailure> failures)
        : base("イベントを届けるときに、失敗したハンドラーがあります。", (failures ?? throw new ArgumentNullException(nameof(failures))).Select(f => f.Exception))
    {
        Failures = failures;
    }

    public IReadOnlyList<EventHandlingFailure> Failures { get; }
}

/// <summary>1つのハンドラーの失敗。</summary>
/// <param name="EventName">イベントの種類の名前。</param>
/// <param name="HandlerName">ハンドラーの名前。</param>
/// <param name="CorrelationId">一連の流れの ID（例：搬送 ID）。</param>
public sealed record EventHandlingFailure(string EventName, string HandlerName, string CorrelationId, Exception Exception);
