namespace FlowHub.Api.Tests;

/// <summary>テストの待ち方の小道具。</summary>
internal static class TestWait
{
    /// <summary>別のスレッドで進む処理（シミュレーターの通知、窓口の後始末）を、しばらく待つ（50ms ずつ、既定は100回まで）。</summary>
    /// <returns>待っているあいだに条件が成り立ったら true。</returns>
    public static async Task<bool> EventuallyAsync(Func<bool> condition, int attempts = 100)
    {
        ArgumentNullException.ThrowIfNull(condition);
        for (var i = 0; i < attempts; i++)
        {
            if (condition())
            {
                return true;
            }

            await Task.Delay(50, TestContext.Current.CancellationToken);
        }

        return condition();
    }
}
