namespace FlowHub.Traffic.Tests;

/// <summary>
/// ランダムなマップの現場（<see cref="RandomSite"/>）で、通信や AGV がどう乱れても、予約が安全を守り、だまって止まる AGV がいないことのテスト。
/// 失敗したら、文に出る種と「起きたこと」を短くして、固定のテストに書き写す。
/// </summary>
public class RandomSiteTests
{
    private const int MovesPerSite = 600;

    public static TheoryData<int> Seeds() => [.. RandomMap.Seeds()];

    [Theory]
    [MemberData(nameof(Seeds))]
    public async Task どう乱れても現物は予約したパネルにだけいて直せば動き出す(int seed)
    {
        using var site = await RandomSite.CreateAsync(seed);
        await site.RunAsync(MovesPerSite);
        await site.SettleAsync();
    }

    [Fact]
    public async Task ふだん試す現場の中に確かめたいことがそれぞれいくつも起きる()
    {
        var counts = new Dictionary<string, int>();
        foreach (var seed in Enumerable.Range(1, 60))
        {
            using var site = await RandomSite.CreateAsync(seed);
            await site.RunAsync(MovesPerSite);
            await site.SettleAsync();
            foreach (var (what, count) in site.Counts)
            {
                counts[what] = counts.GetValueOrDefault(what) + count;
            }
        }

        // どれかが起きなくなると、ランダムな現場のテストが、気づかないうちに何も確かめなくなる
        Assert.All(
            new Dictionary<string, int>
            {
                ["頼み：Started"] = 100,
                ["頼み：Waiting"] = 30,
                ["通知が重なった"] = 30,
                ["通知が入れ替わった"] = 2,
                ["応答が失われた"] = 30,
                ["アラームクリア"] = 100,
                ["位置リセット"] = 50,
                ["サーバーの再起動"] = 20,
                ["切り替え：Manual"] = 20,
                ["切り替え：Detached"] = 5,
                ["マップへ戻した"] = 5,
                ["十字を通り過ぎた"] = 5,
                ["違うパネルに着いた"] = 5,
                ["マップの差し替え"] = 10,
                ["マニュアルの行き先：Started"] = 3,
                ["マニュアルの動作：Accepted"] = 3,
                ["キャリアを下げる"] = 3,
                ["落ち着いてから、着いた"] = 20,
                ["落ち着いてから、塞がれている"] = 5,
            },
            least => Assert.True(counts.GetValueOrDefault(least.Key) >= least.Value, $"「{least.Key}」が {counts.GetValueOrDefault(least.Key)} 回しか起きません。"));
    }
}
