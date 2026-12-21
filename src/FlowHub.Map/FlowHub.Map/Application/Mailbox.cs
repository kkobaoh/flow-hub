using System.Threading.Channels;

namespace FlowHub.Map.Application;

/// <summary>
/// 頼まれた仕事を、1つの処理役が順番待ちの列から1件ずつ取り出して行う（メールボックス）。
/// ロックを使わずに、状態の書き換えを1つずつにするために使う（2026-12-21。Map で試す）。
/// </summary>
/// <remarks>
/// <para>仕事は、頼まれた順に、重ならずに行う。仕事が例外を投げたら、頼んだ側へ返し、列の次の仕事は続けて行う。</para>
/// <para>始める前に取り消された仕事は行わない。始めたあとは、最後まで行う（途中で取り消すと、残したものと手元がずれるため）。</para>
/// <para>仕事の中で、ほかのメールボックスの仕事を待たない（待ち合って止まらないように）。</para>
/// </remarks>
internal sealed class Mailbox
{
    private readonly Channel<Work> _inbox = Channel.CreateUnbounded<Work>(new UnboundedChannelOptions { SingleReader = true });

    public Mailbox()
    {
        _ = Task.Run(ProcessAsync);
    }

    /// <summary>仕事を列に入れ、行い終えたら結果を返す。</summary>
    public Task<T> PostAsync<T>(Func<T> work, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(work);
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var queued = _inbox.Writer.TryWrite(new Work(
            () =>
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    completion.TrySetCanceled(cancellationToken);
                    return;
                }

                try
                {
                    completion.TrySetResult(work());
                }
                catch (Exception exception)
                {
                    completion.TrySetException(exception); // 頼んだ側へ返す。列は止めない
                }
            }));
        if (!queued)
        {
            throw new InvalidOperationException("メールボックスが仕事を受け付けません。");
        }

        return completion.Task;
    }

    private async Task ProcessAsync()
    {
        await foreach (var work in _inbox.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            work.Run();
        }
    }

    private sealed record Work(Action Run);
}
