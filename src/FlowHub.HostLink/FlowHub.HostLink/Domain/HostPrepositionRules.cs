using System.Globalization;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.HostLink.Contracts;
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
/// <param name="Basis">先回りのもと（加工が終わる見込みの時刻か、「加工が終わった」の知らせ）。</param>
/// <param name="GiveUpAfter">もとの時刻（見込みの時刻か、加工が終わった時刻）を、この時間過ぎても積む頼みが来なければ、やめる。</param>
/// <param name="RetryInterval">見直す間隔。</param>
/// <param name="Approaching">もう寄せているか（寄せている途中か、寄せ終えた）。</param>
/// <param name="NextCheckAt">まだ寄せていないとき、次に配車へ動く時間を聞く時刻（それまでは聞かない）。</param>
/// <param name="PickupRequested">その装置から積む上位の頼みが、もうあるか（待たせているものも）。</param>
/// <param name="Running">運転状態がスタートか。</param>
internal sealed record HostPrepositionFacts(
    DateTimeOffset Now,
    HostPrepositionBasis Basis,
    TimeSpan GiveUpAfter,
    TimeSpan RetryInterval,
    bool Approaching,
    DateTimeOffset NextCheckAt,
    bool PickupRequested,
    bool Running,
    HostApproachTravel Travel);

/// <summary>「加工が終わった」の知らせを初めて受けたときの、その装置の様子。</summary>
/// <param name="PickupRequested">その装置から積む上位の頼みが、もうあるか（待たせているものも）。</param>
/// <param name="Running">運転状態がスタートか。</param>
/// <param name="Approaching">その装置に、もう先回りの AGV がいるか（寄せている途中か、寄せ終えた）。いるなら、どのワークのためか。</param>
/// <param name="Barred">その加工の先回りを、やり直さないわけでやめていたか（運転の停止、どかされた、寄せる先を選べない、寄せておく頼みに失敗した）。</param>
internal sealed record HostFinishedFacts(bool PickupRequested, bool Running, HostFinishedApproach Approaching, bool Barred);

/// <summary>「加工が終わった」の知らせを受けたとき、その装置に、もう先回りの AGV がいるか。</summary>
internal enum HostFinishedApproach
{
    /// <summary>いない（まだ寄せていない予定は、いないに数える）。</summary>
    None,

    /// <summary>加工が終わったワークのために、寄せている（寄せている途中か、寄せ終えた）。</summary>
    ForThisWork,

    /// <summary>ほかのワークのために、寄せている。</summary>
    ForOtherWork,
}

/// <summary>「加工が終わった」の知らせを受けたときの判断（わけを添える）。</summary>
internal abstract record HostFinishedDecision(string Why)
{
    /// <summary>その場で寄せる（加工が終わった知らせをもとにした先回りを予定する）。</summary>
    public sealed record Approach(string Why) : HostFinishedDecision(Why);

    /// <summary>寄せない（今の先回りがあれば、そのまま）。</summary>
    public sealed record Leave(string Why) : HostFinishedDecision(Why);

    /// <summary>
    /// そのワークのために寄せた AGV は、そのままにする。先回りのもとを「加工が終わった」の知らせに替え、やめる時刻を、加工が終わった時刻から数え直す
    /// （見込みより早く終わったら早くやめ、遅く終わったら延びる）。
    /// </summary>
    public sealed record Recount(string Why) : HostFinishedDecision(Why);
}

/// <summary>先回りを終えるわけ。</summary>
internal enum HostPrepositionEndReason
{
    /// <summary>その装置から積む頼みが来た（役目を終えた。寄せた AGV は、ふつうの割り当てで選ばれる）。</summary>
    Served,

    /// <summary>運転状態が停止（スタートしても、やり直さない）。</summary>
    OperationStopped,

    /// <summary>もとの時刻（見込みの時刻か、加工が終わった時刻）を、決まった時間過ぎても、積む頼みが来なかった。</summary>
    GaveUp,

    /// <summary>見込みの時刻までに、寄せられなかった（見積もりで寄せるとき）。</summary>
    ExpectedTimePassed,

    /// <summary>やめる時刻までに、寄せられなかった（「加工が終わった」の知らせで寄せるとき）。</summary>
    GiveUpTimePassed,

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
/// <param name="Work">加工が終わるのを待っている（か、加工が終わって取りに来るのを待っている）ワーク。</param>
/// <param name="Basis">先回りのもと（加工が終わる見込みの時刻か、「加工が終わった」の知らせ）。</param>
internal sealed record HostPrepositionPlan(DeviceSerialNumber Device, WorkId Work, HostPrepositionBasis Basis, HostPrepositionStage Stage);

/// <summary>
/// 先回りの判断（docs/domain/host-link.md「コネクテッドの中身」の「先回り」）。副作用のない計算。
/// 先回りで動かすのは空の AGV だけで、外れても物は動かない。
/// </summary>
internal static class HostPrepositionRules
{
    /// <summary>
    /// やめる時刻：「加工が終わった」が来ないあいだ（もとが見込み）は、見込みの時刻から決まった時間。「加工が終わった」が来たら（もとが、その知らせ）、
    /// どちらの寄せ方でも、加工が終わった時刻から決まった時間（見積もりで寄せたあとに知らせが来たら、もとを知らせに替える。
    /// <see cref="HostFinishedDecision.Recount"/>）。
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">知らない、先回りのもとのとき。</exception>
    public static DateTimeOffset GiveUpAt(HostPrepositionBasis basis, TimeSpan giveUpAfter) => basis switch
    {
        HostPrepositionForecast { ExpectedAt: var expectedAt } => expectedAt + giveUpAfter,
        HostPrepositionFinished { FinishedAt: var finishedAt } => finishedAt + giveUpAfter,
        _ => throw new ArgumentOutOfRangeException(nameof(basis), basis, "知らない、先回りのもとです。"),
    };

    /// <summary>
    /// 寄せ始められるのは、この時刻より前（ちょうどこの時刻からあとは、寄せない）：見積もりで寄せるなら見込みの時刻、
    /// 「加工が終わった」の知らせで寄せるなら、やめる時刻。
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">知らない、先回りのもとのとき。</exception>
    public static DateTimeOffset ApproachLimit(HostPrepositionBasis basis, TimeSpan giveUpAfter) => basis switch
    {
        HostPrepositionForecast { ExpectedAt: var expectedAt } => expectedAt,
        HostPrepositionFinished => GiveUpAt(basis, giveUpAfter),
        _ => throw new ArgumentOutOfRangeException(nameof(basis), basis, "知らない、先回りのもとです。"),
    };

    /// <summary>
    /// 「加工が終わった」の知らせを初めて受けたとき、その場で寄せるか：その装置から積む上位の頼みがまだなく、先回りの AGV もいなければ、寄せる
    /// （見込みより早く終わって、まだ寄せていなかったとき。実績が足りなくて見積もれない装置）。
    /// そのワークのために、もう寄せていれば、寄せた AGV はそのままにして、やめる時刻を、加工が終わった時刻から数え直す。
    /// </summary>
    public static HostFinishedDecision DecideOnFinished(HostFinishedFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        if (facts.PickupRequested)
        {
            return new HostFinishedDecision.Leave("加工が終わりましたが、その装置から積む頼みがもうあるので、寄せません。");
        }

        switch (facts.Approaching)
        {
            case HostFinishedApproach.None:
                break;
            case HostFinishedApproach.ForThisWork:
                return new HostFinishedDecision.Recount(
                    "加工が終わりました。このワークのために寄せた AGV は、そのままにして、積む頼みを待ちます。やめる時刻は、加工が終わった時刻から数え直します。");
            case HostFinishedApproach.ForOtherWork:
                return new HostFinishedDecision.Leave("加工が終わりました。その装置には、もう、ほかのワークのための先回りの AGV がいるので、そのまま、積む頼みを待ちます。");
            default:
                throw new ArgumentOutOfRangeException(nameof(facts), facts.Approaching, "知らない、先回りの AGV の様子です。");
        }

        if (!facts.Running)
        {
            return new HostFinishedDecision.Leave("加工が終わりましたが、運転状態が停止なので、寄せません（スタートしても、やり直しません）。");
        }

        if (facts.Barred)
        {
            return new HostFinishedDecision.Leave("加工が終わりましたが、この加工の先回りは、もうやめているので、寄せません（やり直しません）。");
        }

        return new HostFinishedDecision.Approach("加工が終わった知らせを受けました。その装置から積む頼みがまだなく、先回りの AGV もいないので、すぐ、空の AGV を寄せます。");
    }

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

        var byForecast = facts.Basis is HostPrepositionForecast;
        if (facts.Approaching)
        {
            var giveUpAt = GiveUpAt(facts.Basis, facts.GiveUpAfter);
            return facts.Now >= giveUpAt
                ? new HostPrepositionDecision.End(
                    HostPrepositionEndReason.GaveUp,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"{(byForecast ? "加工が終わる見込みの時刻" : "加工が終わった時刻")}を {facts.GiveUpAfter.TotalSeconds:0} 秒過ぎても、その装置から積む頼みが来ないので、先回りをやめます。"))
                : new HostPrepositionDecision.Hold(giveUpAt, "寄せた AGV で、その装置から積む頼みを待ちます。");
        }

        var limit = ApproachLimit(facts.Basis, facts.GiveUpAfter);
        if (facts.Now >= limit)
        {
            return byForecast
                ? new HostPrepositionDecision.End(HostPrepositionEndReason.ExpectedTimePassed, "加工が終わる見込みの時刻までに寄せられなかったので、先回りしません。")
                : new HostPrepositionDecision.End(
                    HostPrepositionEndReason.GiveUpTimePassed,
                    string.Create(CultureInfo.InvariantCulture, $"加工が終わった時刻から {facts.GiveUpAfter.TotalSeconds:0} 秒のあいだに寄せられなかったので、寄せません。"));
        }

        if (facts.Now < facts.NextCheckAt)
        {
            return new HostPrepositionDecision.Hold(facts.NextCheckAt, "次に見直す時刻まで待ちます。");
        }

        // 寄せ始められる時刻より先へは延ばさない（その時刻に、あきらめる）
        var retryAt = Earlier(facts.Now + facts.RetryInterval, limit);
        switch (facts.Travel)
        {
            case HostApproachTravel.Unasked:
                return new HostPrepositionDecision.AskTravel();
            case HostApproachTravel.SpotMissing:
                return new HostPrepositionDecision.End(HostPrepositionEndReason.NoSpot, "装置の受け渡しパネルの手前のパネルを選べないので、先回りしません。");
            case HostApproachTravel.NoFreeAgv:
                return new HostPrepositionDecision.Hold(
                    retryAt,
                    byForecast ? "寄せられる空の AGV がいないので、寄せません（見込みの時刻までは、見直します）。" : "寄せられる空の AGV がいないので、寄せません（やめる時刻までは、見直します）。",
                    WaitingForAgv: true);
            case HostApproachTravel.Known { Duration: var travel } when travel <= TimeSpan.Zero:
                // もう寄せる先（装置の受け渡しパネルか、その手前のパネル）にいる。動かさないので、動く時間ぶん前を待たない（ほかの AGV を寄せないように、覚える）
                return new HostPrepositionDecision.Approach("寄せる AGV が、もう寄せる先にいるので、動かさず、寄せ終えた先回りとして覚えます。");
            case HostApproachTravel.Known { Duration: var travel }:
                if (facts.Basis is not HostPrepositionForecast { ExpectedAt: var expectedAt })
                {
                    return new HostPrepositionDecision.Approach(
                        string.Create(CultureInfo.InvariantCulture, $"加工が終わった知らせを受けているので、動く時間（{travel.TotalSeconds:0} 秒）を待たずに、寄せ始めます。"));
                }

                var startAt = expectedAt - travel;
                return facts.Now >= startAt
                    ? new HostPrepositionDecision.Approach(
                        string.Create(CultureInfo.InvariantCulture, $"加工が終わる見込みの時刻まで {(expectedAt - facts.Now).TotalSeconds:0} 秒、AGV が動く時間は {travel.TotalSeconds:0} 秒なので、寄せ始めます。"))
                    : new HostPrepositionDecision.Hold(
                        Earlier(startAt, retryAt),
                        string.Create(CultureInfo.InvariantCulture, $"AGV が動く時間は {travel.TotalSeconds:0} 秒なので、見込みの時刻の {travel.TotalSeconds:0} 秒前に寄せ始めます。"));
            default:
                throw new ArgumentOutOfRangeException(nameof(facts), facts.Travel, "知らない、動く時間の見積もりです。");
        }
    }

    private static DateTimeOffset Earlier(DateTimeOffset a, DateTimeOffset b) => a <= b ? a : b;
}
