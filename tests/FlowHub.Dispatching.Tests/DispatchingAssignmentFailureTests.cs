using FlowHub.Dispatching.Contracts;
using static FlowHub.Dispatching.Tests.DispatchingServiceFixture;

namespace FlowHub.Dispatching.Tests;

/// <summary>
/// 搬送を受け付けた（待ち行列に入れた）あとの、割り当ての失敗のテスト（H13）。
/// 受け付けたことは成功として返し、割り当ての失敗は配車の中で扱う（呼んだ側が、同じものを2回頼まないように。基本の原則3）。
/// </summary>
public class DispatchingAssignmentFailureTests
{
    [Fact]
    public async Task 受け付けたあとの割り当てが失敗しても例外にせず受け付けた搬送の番号を返す()
    {
        var (service, traffic, _) = await Setup(A);
        service.AttachAssignmentFailures((_, _) => Task.CompletedTask);
        traffic.FailNextSetHasTransport = new InvalidOperationException("交通整理に知らせられなかった");

        var exception = await Record.ExceptionAsync(() => service.RequestTransportAsync(Order(), None));

        Assert.Null(exception);
        Assert.Single(service.ListTransports()); // 受け付けた搬送は、配車に残っている
    }

    [Fact]
    public async Task 割り当ての失敗はどの搬送かと例外を割り当ての失敗の口へ渡す()
    {
        var (service, traffic, _) = await Setup(A);
        var failures = new List<(string Work, Exception Exception)>();
        service.AttachAssignmentFailures((work, exception) =>
        {
            failures.Add((work, exception));
            return Task.CompletedTask;
        });
        var thrown = new InvalidOperationException("交通整理に知らせられなかった");
        traffic.FailNextSetHasTransport = thrown;

        var id = await service.RequestTransportAsync(Order(), None);

        var failure = Assert.Single(failures);
        Assert.Contains($"transport:{id}", failure.Work, StringComparison.Ordinal);
        Assert.Same(thrown, failure.Exception);
    }

    [Fact]
    public async Task 割り当ての失敗の口をつないでいなければ今までどおり例外を返す()
    {
        var (service, traffic, _) = await Setup(A);
        traffic.FailNextSetHasTransport = new InvalidOperationException("交通整理に知らせられなかった");

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.RequestTransportAsync(Order(), None));
    }

    [Fact]
    public async Task 割り当てに失敗しなければ割り当ての失敗の口は呼ばない()
    {
        var (service, _, _) = await Setup(A);
        var called = false;
        service.AttachAssignmentFailures((_, _) =>
        {
            called = true;
            return Task.CompletedTask;
        });

        await service.RequestTransportAsync(Order(), None);

        Assert.False(called);
    }
}
