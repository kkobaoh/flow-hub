using static FlowHub.Dispatching.Tests.DispatchingServiceFixture;

namespace FlowHub.Dispatching.Tests;

/// <summary>
/// 運転状態の切り替えの順番のテスト：交通整理を呼んで済んでから、書き換える（docs/domain/system.md「状態を変える処理の順番」）。
/// </summary>
public class DispatchingOperationChangeOrderTests
{
    [Fact]
    public async Task 停止で交通整理を呼べなければ失敗にして運転状態を変えない()
    {
        var (service, traffic, _) = await Setup(A);
        traffic.FailNextEvacuationChange = new InvalidOperationException("交通整理を呼べない");

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.StopAsync(None));

        Assert.True(service.IsRunning);
    }

    [Fact]
    public async Task スタートで交通整理を呼べなければ失敗にして運転状態を変えない()
    {
        var (service, traffic, _) = await Setup(A);
        await service.StopAsync(None);
        traffic.FailNextEvacuationChange = new InvalidOperationException("交通整理を呼べない");

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.StartAsync(None));

        Assert.False(service.IsRunning);
    }
}
