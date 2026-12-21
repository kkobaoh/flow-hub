using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.Works.Contracts;
using FlowHub.Works.Domain;

namespace FlowHub.Works.Tests;

/// <summary>
/// ワークの管理の決まり（副作用のない計算）を、表で直に確かめるテスト：レシピの合わないところ（<see cref="RecipeRules.Problems"/>）、
/// 指定の形の合い方（<see cref="WorkDesignations.FormsFit"/>）、所在の手直し（<see cref="WorkCorrections.Check"/>）。
/// </summary>
/// <remarks>
/// 表のレシピは、工程を「|」で、同じ工程に並ぶ装置を「,」で区切って書く（例：FR0001|DC0001,DC0002）。装置の種類は、シリアルナンバーの頭の2文字。
/// </remarks>
public class WorkDomainRulesTests
{
    private static readonly LoaderSerialNumber Ld1 = new("LD0001");
    private static readonly DateTimeOffset Start = new(2026, 12, 9, 9, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// 装置のワークの設定：FR0001（そのまま → フレーム）、DC0001・DC0002・GR0001（フレーム → フレーム）、BR0001（そのまま → そのまま）。
    /// NW0001 は、登録にはあるが、ワークを扱わない（設定がない）。
    /// </summary>
    private static readonly Dictionary<DeviceSerialNumber, DeviceWorkSetting> Settings = new DeviceWorkSetting[]
    {
        new(new DeviceSerialNumber("FR0001"), WorkForm.Bare, WorkForm.Framed, 1),
        new(new DeviceSerialNumber("DC0001"), WorkForm.Framed, WorkForm.Framed, 1),
        new(new DeviceSerialNumber("DC0002"), WorkForm.Framed, WorkForm.Framed, 1),
        new(new DeviceSerialNumber("GR0001"), WorkForm.Framed, WorkForm.Framed, 1),
        new(new DeviceSerialNumber("BR0001"), WorkForm.Bare, WorkForm.Bare, 1),
    }.ToDictionary(s => s.Device);

    private static readonly Dictionary<DeviceSerialNumber, DeviceKind> Kinds =
        new[] { "FR0001", "DC0001", "DC0002", "GR0001", "BR0001", "NW0001" }.ToDictionary(d => new DeviceSerialNumber(d), d => new DeviceKind(d[..2]));

    /// <summary>ローダー LD0001（そのままで入庫、フレームで出庫）。</summary>
    private static readonly Dictionary<LoaderSerialNumber, LoaderWorkSetting> Loaders = new() { [Ld1] = new LoaderWorkSetting(WorkForm.Bare, WorkForm.Framed, 2) };

    private static Recipe RecipeOf(string steps) => new(
        new RecipeId("R"),
        [.. steps.Split('|').Select(step => new RecipeStep([.. step.Split(',').Select(d => new RecipeStepDevice(new DeviceSerialNumber(d), new DeviceDataName("d")))]))]);

    /// <summary>合わないところを、表に書ける文字にする（工程の番号と、合わないわけ）。</summary>
    private static string Describe(RecipeProblem problem) => problem switch
    {
        DeviceNotHandlingWorks p => $"{p.Step}:{p.Device} はワークを扱わない",
        DeviceKindsDiffer p => $"{p.Step}:種類がそろっていない",
        FormsDisconnected p => $"{p.Step}:{p.From} から {p.To} へ形がつながらない",
        _ => throw new ArgumentOutOfRangeException(nameof(problem), problem, "知らない、レシピの合わないところです。"),
    };

    [Theory]
    [InlineData("FR0001")] // 工程が1つ
    [InlineData("FR0001|DC0001,DC0002|GR0001")] // 形がつながり、並んだ装置は同じ種類
    [InlineData("BR0001|FR0001|DC0001")] // そのまま → そのまま → フレーム → フレーム
    [InlineData("NW0001", "1:NW0001 はワークを扱わない")]
    [InlineData("DC0001,GR0001", "1:種類がそろっていない")]
    [InlineData("FR0001|BR0001", "2:FR0001 から BR0001 へ形がつながらない")]
    [InlineData("DC0001|FR0001", "2:DC0001 から FR0001 へ形がつながらない")] // 順が逆
    [InlineData("DC0001,DC0002|BR0001", "2:DC0001 から BR0001 へ形がつながらない", "2:DC0002 から BR0001 へ形がつながらない")] // 前の工程のどの装置からも確かめる
    [InlineData("FR0001|NW0001|DC0001", "2:NW0001 はワークを扱わない")] // ワークを扱わない装置の前後の形は、確かめない
    [InlineData(
        "NW0001|DC0001,GR0001|BR0001",
        "1:NW0001 はワークを扱わない",
        "2:種類がそろっていない",
        "3:DC0001 から BR0001 へ形がつながらない",
        "3:GR0001 から BR0001 へ形がつながらない")] // 工程の順に、扱わない装置、種類、形の順
    public void レシピの合わないところを工程の順に返し合っていれば空(string recipe, params string[] expected)
    {
        var problems = RecipeRules.Problems(RecipeOf(recipe), Settings, Kinds);

        Assert.Equal(expected, problems.Select(Describe));
    }

    [Theory]
    [InlineData("FR0001|DC0001", WorkForm.Bare, WorkForm.Framed, DesignationResult.Designated)]
    [InlineData("BR0001", WorkForm.Bare, WorkForm.Bare, DesignationResult.Designated)] // 工程が1つなら、その装置が受け取って出す
    [InlineData("DC0001,DC0002", WorkForm.Framed, WorkForm.Framed, DesignationResult.Designated)]
    [InlineData("DC0001", WorkForm.Bare, WorkForm.Framed, DesignationResult.InputFormMismatch)] // 最初の工程が、ワークの形を受け取らない
    [InlineData("FR0001|DC0001", WorkForm.Framed, WorkForm.Framed, DesignationResult.InputFormMismatch)]
    [InlineData("FR0001|DC0001", WorkForm.Bare, WorkForm.Bare, DesignationResult.OutputFormMismatch)] // 最後の工程が、出庫する形で出さない
    [InlineData("BR0001", WorkForm.Bare, WorkForm.Framed, DesignationResult.OutputFormMismatch)]
    [InlineData("FR0001|DC0001", WorkForm.Framed, WorkForm.Bare, DesignationResult.InputFormMismatch)] // どちらも合わなければ、受け取る形のほうを先に断る
    [InlineData("NW0001|DC0001", WorkForm.Bare, WorkForm.Framed, DesignationResult.InputFormMismatch)] // ワークの設定のない装置は、合わない
    [InlineData("FR0001|NW0001", WorkForm.Bare, WorkForm.Framed, DesignationResult.OutputFormMismatch)]
    public void 指定は最初の工程が受け取る形と最後の工程が出す形が合うときだけ受ける(string recipe, WorkForm workForm, WorkForm exitForm, DesignationResult expected)
    {
        Assert.Equal(expected, WorkDesignations.FormsFit(workForm, exitForm, RecipeOf(recipe), Settings));
    }

    /// <summary>レシピ FR0001 → DC0001 を指定したワーク（今の所在は、表の文字で決める）。</summary>
    private static WorkRecord WorkAt(string current) => new(
        new WorkNumber(1),
        new WorkId("W-1"),
        WorkForm.Bare,
        current switch
        {
            "所在不明" => new WorkLocationUnknown(WorkLostReason.IdMismatch),
            "AGVの中" => new InAgv(new TransportId(1)),
            _ => Place(current),
        },
        WorkEntrySource.Loader(Ld1),
        Start,
        Start,
        new WorkDesignated(RecipeOf("FR0001|DC0001"), new WorkSizeId("12インチ"), WorkPriority.None, 0));

    /// <summary>表の文字を所在にする：ローダーはシリアルナンバーだけ、装置は「FR0001/Processing」のように段階を付ける。</summary>
    private static WorkLocation Place(string place) => place.Split('/') switch
    {
        [var loader] => new OnLoader(new LoaderSerialNumber(loader)),
        [var device, var phase] => new OnDevice(new DeviceSerialNumber(device), Enum.Parse<DeviceWorkPhase>(phase)),
        _ => throw new ArgumentException($"所在として読めません（{place}）。", nameof(place)),
    };

    [Theory]
    [InlineData("所在不明", "LD0001", 0, WorkForm.Bare)] // まだ工程がない：入庫する形
    [InlineData("所在不明", "LD0001", 2, WorkForm.Framed)] // すべて終わった：出庫する形
    [InlineData("所在不明", "FR0001/Processing", 0, WorkForm.Bare)] // 加工中：その装置が次の工程。受け取る形
    [InlineData("所在不明", "FR0001/Finished", 1, WorkForm.Framed)] // 加工が終わった：その装置が最後に終えた工程。出す形
    [InlineData("所在不明", "DC0001/Processing", 1, WorkForm.Framed)]
    [InlineData("所在不明", "DC0001/Finished", 2, WorkForm.Framed)]
    [InlineData("AGVの中", "FR0001/Processing", 0, WorkForm.Bare)]
    [InlineData("FR0001/NeedsCheck", "FR0001/Processing", 0, WorkForm.Bare)] // 装置の上で要確認のワークも直せる
    public void 異常のワークの所在はレシピと合えば直せ形はその所在での形にする(string current, string to, int completedSteps, WorkForm expectedForm)
    {
        var (result, form) = WorkCorrections.Check(WorkAt(current), Place(to), completedSteps, Settings, Loaders);

        Assert.Equal((LocationCorrectionResult.Corrected, expectedForm), (result, form));
    }

    [Theory]
    [InlineData("LD0001", "LD0001", 0, LocationCorrectionResult.NotAbnormal)] // 異常でないワークは直さない
    [InlineData("FR0001/Processing", "FR0001/Finished", 1, LocationCorrectionResult.NotAbnormal)]
    [InlineData("FR0001/Finished", "DC0001/Processing", 1, LocationCorrectionResult.NotAbnormal)]
    [InlineData("所在不明", "LD0001", -1, LocationCorrectionResult.StepsOutOfRange)]
    [InlineData("所在不明", "LD0001", 3, LocationCorrectionResult.StepsOutOfRange)]
    [InlineData("所在不明", "LD0001", 1, LocationCorrectionResult.DoesNotFitRecipe)] // ローダーは、まだ工程がないか、すべて終わったときだけ
    [InlineData("所在不明", "LD0009", 0, LocationCorrectionResult.PlaceNotConfigured)] // 設定のないローダー
    [InlineData("所在不明", "ZZ0001/Processing", 0, LocationCorrectionResult.PlaceNotConfigured)] // ワークの設定のない装置
    [InlineData("所在不明", "DC0001/Processing", 0, LocationCorrectionResult.DoesNotFitRecipe)] // 次の工程の装置でない
    [InlineData("所在不明", "FR0001/Processing", 1, LocationCorrectionResult.DoesNotFitRecipe)]
    [InlineData("所在不明", "DC0001/Processing", 2, LocationCorrectionResult.DoesNotFitRecipe)] // すべて終わったあとに、加工中はない
    [InlineData("所在不明", "FR0001/Finished", 0, LocationCorrectionResult.DoesNotFitRecipe)] // まだ何も終えていないのに、加工が終わったはない
    [InlineData("所在不明", "FR0001/Finished", 2, LocationCorrectionResult.DoesNotFitRecipe)] // 最後に終えた工程の装置でない
    public void レシピと合わない直し方と異常でないワークの手直しは断る(string current, string to, int completedSteps, LocationCorrectionResult expected)
    {
        var (result, _) = WorkCorrections.Check(WorkAt(current), Place(to), completedSteps, Settings, Loaders);

        Assert.Equal(expected, result);
    }

    [Fact]
    public void 終わった工程の数はレシピの工程の数の範囲に限る()
    {
        var recipe = RecipeOf("FR0001|DC0001");
        var designated = new WorkDesignated(recipe, new WorkSizeId("12インチ"), WorkPriority.None, 2);

        Assert.Equal(2, designated.CompletedSteps);
        Assert.Throws<ArgumentOutOfRangeException>(() => new WorkDesignated(recipe, new WorkSizeId("12インチ"), WorkPriority.None, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new WorkDesignated(recipe, new WorkSizeId("12インチ"), WorkPriority.None, 3));
        Assert.Throws<ArgumentOutOfRangeException>(() => designated with { CompletedSteps = 3 });
    }

    [Fact]
    public void 記録にないワークと指定を待っているワークの所在は直さない()
    {
        var awaiting = WorkAt("所在不明") with { Stage = new AwaitingDesignation() };

        Assert.Equal(LocationCorrectionResult.WorkNotFound, WorkCorrections.Check(null, Place("LD0001"), 0, Settings, Loaders).Result);
        Assert.Equal(LocationCorrectionResult.NotDesignated, WorkCorrections.Check(awaiting, Place("LD0001"), 0, Settings, Loaders).Result);
    }

    [Fact]
    public void 直す先に所在不明とAGVの中は選べない()
    {
        Assert.Throws<ArgumentException>(() => WorkCorrections.Check(WorkAt("所在不明"), new InAgv(new TransportId(1)), 0, Settings, Loaders));
        Assert.Throws<ArgumentException>(() => WorkCorrections.Check(WorkAt("所在不明"), new WorkLocationUnknown(WorkLostReason.IdMismatch), 0, Settings, Loaders));
    }
}
