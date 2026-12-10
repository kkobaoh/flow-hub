using FlowHub.Identity.Application;
using FlowHub.Identity.Contracts;
using FlowHub.Identity.Domain;

namespace FlowHub.Identity.Tests;

/// <summary>
/// 最初の管理者を作るときの決まりごと（Application）を、DB なしで確かめるテスト。
/// </summary>
public class FirstAdministratorServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 9, 0, 0, TimeSpan.Zero);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 初期設定のログインの失敗がほかの人の失敗と重なったら読み直して数え直す()
    {
        var store = new MemoryIdentityRepository { ConcurrentSetupFailuresToSimulate = 1 };
        var service = new FirstAdministratorService(store);

        // 書く直前に、ほかの人の失敗が1回入る。読み直すと2回目の失敗なので、上限（2回）でロックする
        var result = await service.CheckLoginAsync(matches: false, Now, failureLimit: 2, TimeSpan.FromMinutes(15), Token);

        Assert.Equal(SetupLoginResult.Locked, result);
        Assert.Equal(new SetupLoginState(0, Now.AddMinutes(15).UtcTicks), store.SetupLogin);
    }
}
