namespace FlowHub.LayoutSimulator.Tests;

public sealed class WorkDemandSettingsTests
{
    private static WorkDemandSettings Valid() => new()
    {
        Entry = new TimeSpread { Minutes = 10, SpreadMinutes = 2 },
        Designations = [new WorkDesignationSetting { Recipe = "R-STD", Size = "12インチ" }],
        Processing = new TimeSpread { Minutes = 8 },
        TakeOut = new TimeSpread { Minutes = 2 },
    };

    [Fact]
    public void 加工の時間は装置の決まりがあればそれをなければ全体の値を使う()
    {
        var works = Valid() with { ProcessingOverrides = [new WorkProcessingOverride { Device = "AA0001", Minutes = 3 }] };
        var random = new Random(1);

        Assert.Equal(TimeSpan.FromMinutes(3), works.ProcessingTime("AA0001", random));
        Assert.Equal(TimeSpan.FromMinutes(8), works.ProcessingTime("BB0001", random));
    }

    [Fact]
    public void 指定は重みの割合で選ぶ()
    {
        var works = Valid() with
        {
            Designations = [new WorkDesignationSetting { Recipe = "A", Size = "S", Weight = 3 }, new WorkDesignationSetting { Recipe = "B", Size = "S", Weight = 1 }],
        };
        var random = new Random(1);

        var picks = Enumerable.Range(0, 400).Select(_ => works.ChooseDesignation(random).Recipe).ToArray();

        Assert.InRange(picks.Count(r => r == "A"), 260, 340); // 4回に3回ほど
    }

    [Fact]
    public void ばらつきは平均の前後の幅の中で一様に決める()
    {
        var spread = new TimeSpread { Minutes = 10, SpreadMinutes = 4 };
        var random = new Random(1);

        Assert.All(Enumerable.Range(0, 200).Select(_ => spread.Sample(random).TotalMinutes), minutes => Assert.InRange(minutes, 6, 14));
    }

    private static readonly Dictionary<string, WorkDemandSettings> Invalids = new()
    {
        ["入庫の間隔が 0"] = Valid() with { Entry = new TimeSpread { Minutes = 0 } },
        ["ばらつきが平均以上"] = Valid() with { Processing = new TimeSpread { Minutes = 5, SpreadMinutes = 5 } },
        ["取り出す時間が 0"] = Valid() with { TakeOut = new TimeSpread { Minutes = 0 } },
        ["指定がない"] = Valid() with { Designations = [] },
        ["レシピが空"] = Valid() with { Designations = [new WorkDesignationSetting { Recipe = "", Size = "S" }] },
        ["重みが 0"] = Valid() with { Designations = [new WorkDesignationSetting { Recipe = "R", Size = "S", Weight = 0 }] },
        ["優先度が 0"] = Valid() with { Designations = [new WorkDesignationSetting { Recipe = "R", Size = "S", Priority = 0 }] },
        ["同じローダーを2回"] = Valid() with { Loaders = ["LD0001", "LD0001"] },
        ["装置の加工の時間が 0"] = Valid() with { ProcessingOverrides = [new WorkProcessingOverride { Device = "AA0001", Minutes = 0 }] },
    };

    [Theory]
    [InlineData("入庫の間隔が 0")]
    [InlineData("ばらつきが平均以上")]
    [InlineData("取り出す時間が 0")]
    [InlineData("指定がない")]
    [InlineData("レシピが空")]
    [InlineData("重みが 0")]
    [InlineData("優先度が 0")]
    [InlineData("同じローダーを2回")]
    [InlineData("装置の加工の時間が 0")]
    public void 正しくない値は受け付けない(string name)
    {
        Assert.Throws<ArgumentException>(Invalids[name].Validate);
    }

    [Fact]
    public void 正しい値は受け付ける()
    {
        Valid().Validate();
    }
}