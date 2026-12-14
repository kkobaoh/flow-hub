using System.Globalization;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.Traffic.Contracts;
using FlowHub.Works.Contracts;

namespace FlowHub.HostLink.Domain;

/// <summary>寄せる AGV が、寄せる先まで動く時間（配車に聞いたもの）。</summary>
internal abstract record HostApproachTravel
{
    private HostApproachTravel()
    {
    }

    /// <summary>まだ聞いていない。</summary>
    public static HostApproachTravel NotAsked { get; } = new Unasked();

    /// <summary>寄せられる AGV がいない（あとで空くかもしれない）。</summary>
    public static HostApproachTravel NoAgv { get; } = new NoFreeAgv();

    /// <summary>寄せる先を選べない（受け渡しパネルの手前のパネルがない）。</summary>
    public static HostApproachTravel NoSpot { get; } = new SpotMissing();

    public static HostApproachTravel Takes(TimeSpan duration) => new Known(duration);

    public sealed record Unasked : HostApproachTravel;

    public sealed record NoFreeAgv : HostApproachTravel;

    public sealed record SpotMissing : HostApproachTravel;

    public sealed record Known(TimeSpan Duration) : HostApproachTravel;
}

/// <summary>先回りの判断に使う、今の様子。</summary>
/// <param name="ExpectedAt">加工が終わる見込みの時刻。</param>
/// <param name="GiveUpAfter">見込みの時刻を、この時間過ぎても積む頼みが来なければ、やめる。</param>
/// <param name="RetryInterval">見直す間隔。</param>
/// <param name="Approaching">もう寄せているか（寄せている途中か、寄せ終えた）。</param>
/// <param name="NextCheckAt">まだ寄せていないとき、次に配車へ動く時間を聞く時刻（それまでは聞かない）。</param>
/// <param name="PickupRequested">その装置から積む上位の頼みが、もうあるか（待たせているものも）。</param>
/// <param name="Finished">そのワークの「加工が終わった」が、もう来たか。</param>
/// <param name="Running">運転状態がスタートか。</param>
internal sealed record HostPrepositionFacts(
    DateTimeOffset Now,
    DateTimeOffset ExpectedAt,
    TimeSpan GiveUpAfter,
    TimeSpan RetryInterval,
    bool Approaching,
    DateTimeOffset NextCheckAt,
    bool PickupRequested,
    bool Finished,
    bool Running,
    HostApproachTravel Travel);

/// <summary>先回りを終えるわけ。</summary>
internal enum HostPrepositionEndReason
{
    /// <summary>その装置から積む頼みが来た（役目を終えた。寄せた AGV は、ふつうの割り当てで選ばれる）。</summary>
    Served,

    /// <summary>運転状態が停止（スタートしても、やり直さない）。</summary>
    OperationStopped,

    /// <summary>見込みの時刻を、決まった時間過ぎても、積む頼みが来なかった。</summary>
    GaveUp,

    /// <summary>寄せる前に、加工が終わった（見込みより早かった）。</summary>
    FinishedBeforeApproach,

    /// <summary>見込みの時刻までに、寄せられなかった。</summary>
    ExpectedTimePassed,

    /// <summary>寄せる先を選べない。</summary>
    NoSpot,

    /// <summary>ワークが、AGV が積む以外で装置を離れた（手直し、取り除いた）。</summary>
    WorkGone,

    /// <summary>寄せ終えた AGV が、寄せた先にいなくなった（通り道を塞いだので、どかされた）。</summary>
    Displaced,
}

/// <summary>先回りの判断（わけを添える）。</summary>
internal abstract record HostPrepositionDecision(string Why)
{
    /// <summary>先回りを終える（寄せていれば、配車の寄せておく頼みを取りやめる）。</summary>
    public sealed record End(HostPrepositionEndReason Reason, string Why) : HostPrepositionDecision(Why);

    /// <summary>いま、配車へ寄せておく頼みを出す。</summary>
    public sealed record Approach(string Why) : HostPrepositionDecision(Why);

    /// <summary>配車に、寄せる AGV が動く時間を聞いてから、もう一度判断する。</summary>
    public sealed record AskTravel() : HostPrepositionDecision("配車に、寄せる AGV が動く時間を聞きます。");

    /// <summary>その時刻まで待って、もう一度判断する。</summary>
    /// <param name="WaitingForAgv">寄せられる AGV がいなくて待つのか（ログに、待ちはじめに1回残す）。</param>
    public sealed record Hold(DateTimeOffset Until, string Why, bool WaitingForAgv = false) : HostPrepositionDecision(Why);
}

/// <summary>先回りの予定の段階。</summary>
internal abstract record HostPrepositionStage
{
    private HostPrepositionStage()
    {
    }

    /// <summary>まだ寄せていない。</summary>
    /// <param name="NextCheckAt">次に、配車へ動く時間を聞く時刻。</param>
    public sealed record Waiting(DateTimeOffset NextCheckAt) : HostPrepositionStage;

    /// <summary>寄せている（途中か、寄せ終えた）。</summary>
    public sealed record Approaching(ApproachId Approach, AgvSerialNumber Agv) : HostPrepositionStage;
}

/// <summary>先回りの予定（1つの装置に1つ。メモリーにだけ持ち、再起動したら残らない）。</summary>
/// <param name="Work">加工が終わるのを待っているワーク。</param>
/// <param name="ExpectedAt">加工が終わる見込みの時刻。</param>
/// <param name="Finished">「加工が終わった」が、もう来たか。</param>
internal sealed record HostPrepositionPlan(DeviceSerialNumber Device, WorkId Work, DateTimeOffset ExpectedAt, HostPrepositionStage Stage, bool Finished);

/// <summary>
/// 先回りの判断（docs/domain.md「ワークのモード」の「コネクテッドの中身」の「先回り」）。副作用のない計算。
/// 先回りで動かすのは空の AGV だけで、外れても物は動かない。
/// </summary>
internal static class HostPrepositionRules
{
    public static HostPrepositionDecision Decide(HostPrepositionFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        if (facts.PickupRequested)
        {
            return new HostPrepositionDecision.End(HostPrepositionEndReason.Served, "その装置から積む頼みがあるので、先回りは役目を終えました（寄せた AGV がいれば、ふつうの割り当てで選ばれます）。");
        }

        if (!facts.Running)
        {
            return new HostPrepositionDecision.End(HostPrepositionEndReason.OperationStopped, "運転状態が停止なので、先回りをやめます（スタートしても、やり直しません）。");
        }

        if (facts.Approaching)
        {
            var giveUpAt = facts.ExpectedAt + facts.GiveUpAfter;
            return facts.Now >= giveUpAt
                ? new HostPrepositionDecision.End(
                    HostPrepositionEndReason.GaveUp,
                    string.Create(CultureInfo.InvariantCulture, $"加工が終わる見込みの時刻を {facts.GiveUpAfter.TotalSeconds:0} 秒過ぎても、その装置から積む頼みが来ないので、先回りをやめます。"))
                : new HostPrepositionDecision.Hold(giveUpAt, "寄せた AGV で、その装置から積む頼みを待ちます。");
        }

        if (facts.Finished)
        {
            return new HostPrepositionDecision.End(HostPrepositionEndReason.FinishedBeforeApproach, "寄せる前に加工が終わったので、寄せません（見込みより早く終わりました）。");
        }

        if (facts.Now >= facts.ExpectedAt)
        {
            return new HostPrepositionDecision.End(HostPrepositionEndReason.ExpectedTimePassed, "加工が終わる見込みの時刻までに寄せられなかったので、先回りしません。");
        }

        if (facts.Now < facts.NextCheckAt)
        {
            return new HostPrepositionDecision.Hold(facts.NextCheckAt, "次に見直す時刻まで待ちます。");
        }

        // 見込みの時刻より先へは延ばさない（その時刻に、あきらめる）
        var retryAt = Earlier(facts.Now + facts.RetryInterval, facts.ExpectedAt);
        switch (facts.Travel)
        {
            case HostApproachTravel.Unasked:
                return new HostPrepositionDecision.AskTravel();
            case HostApproachTravel.SpotMissing:
                return new HostPrepositionDecision.End(HostPrepositionEndReason.NoSpot, "装置の受け渡しパネルの手前のパネルを選べないので、先回りしません。");
            case HostApproachTravel.NoFreeAgv:
                return new HostPrepositionDecision.Hold(retryAt, "寄せられる空の AGV がいないので、寄せません（見込みの時刻までは、見直します）。", WaitingForAgv: true);
            case HostApproachTravel.Known { Duration: var travel }:
                var startAt = facts.ExpectedAt - travel;
                return facts.Now >= startAt
                    ? new HostPrepositionDecision.Approach(
                        string.Create(CultureInfo.InvariantCulture, $"加工が終わる見込みの時刻まで {(facts.ExpectedAt - facts.Now).TotalSeconds:0} 秒、AGV が動く時間は {travel.TotalSeconds:0} 秒なので、寄せ始めます。"))
                    : new HostPrepositionDecision.Hold(
                        Earlier(startAt, retryAt),
                        string.Create(CultureInfo.InvariantCulture, $"AGV が動く時間は {travel.TotalSeconds:0} 秒なので、見込みの時刻の {travel.TotalSeconds:0} 秒前に寄せ始めます。"));
            default:
                throw new ArgumentOutOfRangeException(nameof(facts), facts.Travel, "知らない、動く時間の見積もりです。");
        }
    }

    private static DateTimeOffset Earlier(DateTimeOffset a, DateTimeOffset b) => a <= b ? a : b;
}
