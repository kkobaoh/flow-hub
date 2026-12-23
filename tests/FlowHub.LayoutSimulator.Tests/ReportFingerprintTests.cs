namespace FlowHub.LayoutSimulator.Tests;

/// <summary>数えた結果の中身を、比べるための文字にすることのテスト。</summary>
public sealed class ReportFingerprintTests
{
    private sealed record Inner(string Name, TimeSpan Time);

    private sealed record Sample(int Count, double Ratio, bool Included, IReadOnlyDictionary<string, Inner> ByName, IReadOnlyList<int> Items)
    {
        /// <summary>あとから足した数字（ここに足すだけで、比べる中身に入る）。</summary>
        public int Added { get; init; }
    }

    private static readonly Sample Base = new(
        3, 0.5, true, new Dictionary<string, Inner> { ["a"] = new("A", TimeSpan.FromSeconds(1)), ["b"] = new("B", TimeSpan.FromSeconds(2)) }, [1, 2]);

    [Fact]
    public void 辞書に入れた順が違っても中身が同じなら同じ文字になる()
    {
        var reordered = Base with { ByName = Base.ByName.Reverse().ToDictionary(p => p.Key, p => p.Value), Items = [1, 2] };

        Assert.Equal(ReportFingerprint.Of(Base), ReportFingerprint.Of(reordered));
    }

    [Fact]
    public void どのプロパティが違っても違う文字になる()
    {
        Sample[] others =
        [
            Base with { Count = 4 },
            Base with { Ratio = 0.25 },
            Base with { Included = false },
            Base with { ByName = new Dictionary<string, Inner>(Base.ByName) { ["b"] = new("B", TimeSpan.FromSeconds(3)) } },
            Base with { ByName = new Dictionary<string, Inner>() },
            Base with { Items = [2, 1] },
            Base with { Added = 1 },
        ];

        Assert.Equal(others.Length + 1, others.Append(Base).Select(ReportFingerprint.Of).Distinct().Count());
    }

    [Fact]
    public void 今の言語の設定で文字が変わらない()
    {
        var expected = ReportFingerprint.Of(Base);
        var before = System.Globalization.CultureInfo.CurrentCulture;
        System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo("de-DE"); // 小数点がコンマ
        try
        {
            Assert.Equal(expected, ReportFingerprint.Of(Base));
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = before;
        }
    }
}
