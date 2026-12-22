using FlowHub.Dispatching.Contracts;

namespace FlowHub.Dispatching.Application;

/// <summary>
/// 次に付ける搬送の番号を、メモリーの中にだけ持つ（保存場所を渡されなかったとき。再起動すると 1 に戻る）。
/// </summary>
internal sealed class InMemoryTransportNumberStore : ITransportNumberStore
{
    private long _next = 1;

    public long NextTransportNumber() => Interlocked.Read(ref _next);

    public void SaveNextTransportNumber(long nextNumber)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(nextNumber);
        Interlocked.Exchange(ref _next, nextNumber);
    }
}
