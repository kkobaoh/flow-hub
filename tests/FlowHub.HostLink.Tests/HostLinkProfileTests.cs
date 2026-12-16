using FlowHub.HostLink.Contracts;

namespace FlowHub.HostLink.Tests;

/// <summary>
/// 上位システムとの連携の判定をまとめた型のテスト（ワークと消耗品のモードと、ワークのインテグレーテッドで上位とつなぐかから、
/// 「上位と連携しているか」「上位とつないでいるか」「報告を送るか」などを答える。docs/domain/host-link.md「上位システムとの連携のモード」）。
/// </summary>
public sealed class HostLinkProfileTests
{
    private const HostLinkMode I = HostLinkMode.Integrated;
    private const HostLinkMode S = HostLinkMode.Standard;
    private const HostLinkMode C = HostLinkMode.Connected;

    /// <summary>すべての組み合わせ（ワーク 3 × 消耗品 3 × つなぐか 2）。</summary>
    public static TheoryData<HostLinkMode, HostLinkMode, bool, bool, bool, bool, bool, bool, bool> AllCombinations => new()
    {
        // ワーク, 消耗品, つなぐ設定, ワークが連携, 消耗品が連携, ワークをつないでいる, スタンドアロン, ワークのコネクテッド, 報告を送る
        { I, I, false, false, false, false, true, false, false },
        { I, I, true, false, false, true, false, false, true },
        { I, S, false, false, true, false, true, false, true },
        { I, S, true, false, true, true, false, false, true },
        { I, C, false, false, true, false, true, false, true },
        { I, C, true, false, true, true, false, false, true },
        { S, I, false, true, false, false, false, false, true },
        { S, I, true, true, false, false, false, false, true }, // スタンダードでは、つなぐ設定を読まない
        { S, S, false, true, true, false, false, false, true },
        { S, S, true, true, true, false, false, false, true },
        { S, C, false, true, true, false, false, false, true },
        { S, C, true, true, true, false, false, false, true },
        { C, I, false, true, false, false, false, true, true },
        { C, I, true, true, false, false, false, true, true }, // コネクテッドでも、つなぐ設定を読まない
        { C, S, false, true, true, false, false, true, true },
        { C, S, true, true, true, false, false, true, true },
        { C, C, false, true, true, false, false, true, true },
        { C, C, true, true, true, false, false, true, true },
    };

    [Theory]
    [MemberData(nameof(AllCombinations))]
    public void モードとつなぐかから連携の判定を答える(
        HostLinkMode work, HostLinkMode consumable, bool integratedWorkLinked,
        bool workLinked, bool consumableLinked, bool workCellLinked, bool workStandalone, bool workConnected, bool sendsReports)
    {
        var profile = new HostLinkProfile(new HostLinkModes(work, consumable), integratedWorkLinked);

        Assert.Equal(
            (workLinked, consumableLinked, workCellLinked, workStandalone, workConnected, sendsReports),
            (profile.WorkLinked, profile.ConsumableLinked, profile.WorkCellLinked, profile.WorkStandalone, profile.WorkConnected, profile.SendsReports));
    }

    [Fact]
    public void モードを1つずつ判定できる()
    {
        Assert.Equal([false, true, true], new[] { I, S, C }.Select(HostLinkProfile.IsLinked));
        Assert.Equal([false, false, true], new[] { I, S, C }.Select(HostLinkProfile.IsConnected));
    }

    [Fact]
    public void 決めていない値のモードは判定しない()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => HostLinkProfile.IsLinked((HostLinkMode)3));
        Assert.Throws<ArgumentOutOfRangeException>(() => HostLinkProfile.IsConnected((HostLinkMode)3));
        Assert.Throws<ArgumentNullException>(() => new HostLinkProfile(null!, false));
    }

    [Fact]
    public void モードを持ち続ける()
    {
        var modes = new HostLinkModes(S, I);

        Assert.Same(modes, new HostLinkProfile(modes, false).Modes);
    }
}
