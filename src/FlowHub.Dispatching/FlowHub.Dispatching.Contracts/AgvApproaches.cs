using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Map.Contracts;
using FlowHub.Traffic.Contracts;

namespace FlowHub.Dispatching.Contracts;

// 寄せておく頼み（docs/domain.md「ワークの段階」の「段階2の中身」の「先回り」）。
// 「このパネルの近くへ、空の AGV を1台寄せておいて」という頼み。どの AGV を寄せるか、搬送が来たら譲ること、充電との兼ね合いは、配車が受け持つ。
// 頼む側は「いつ・どこへ」だけを決める。配車は、何のために寄せるか（運ぶもの）を知らない。

/// <summary>寄せておく頼みの番号。頼まれた順に 1 から付ける（再起動したら、1 からやり直す。寄せておく頼みは、再起動で残らない）。</summary>
public sealed record ApproachId
{
    /// <param name="value">番号（1 以上）。</param>
    public ApproachId(long value)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
        Value = value;
    }

    public long Value { get; }

    public override string ToString() => Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>寄せておく頼み。</summary>
/// <param name="Requester">だれの頼みか（要求元。終わった知らせに添える）。</param>
/// <param name="Near">この受け渡しパネルの近く（寄せる先は、その手前のパネル。受け渡しパネルは、ふさがない）。</param>
/// <param name="Carrier">あとで来る搬送が求めるキャリアの種類（そのキャリアを付けた AGV だけを寄せる）。</param>
public sealed record ApproachOrder
{
    public ApproachOrder(string Requester, PanelId Near, CarrierTypeId Carrier)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(Requester);
        ArgumentNullException.ThrowIfNull(Near);
        ArgumentNullException.ThrowIfNull(Carrier);
        this.Requester = Requester;
        this.Near = Near;
        this.Carrier = Carrier;
    }

    public string Requester { get; }

    public PanelId Near { get; }

    public CarrierTypeId Carrier { get; }
}

/// <summary>寄せないわけ。</summary>
public enum ApproachRefusal
{
    /// <summary>運転状態が停止（停止のあいだは寄せない）。</summary>
    OperationStopped,

    /// <summary>寄せる先を選べない（マップがない、受け渡しパネルでない、手前のパネルがない）。</summary>
    NoSpot,

    /// <summary>寄せられる AGV がいない（搬送も充電も抱えていない、そのキャリアを付けた空の AGV で、寄せる先へ行けるものがいない）。</summary>
    NoFreeAgv,
}

/// <summary>寄せておく頼みへの答え。</summary>
public abstract record ApproachRequestResult
{
    private protected ApproachRequestResult()
    {
    }
}

/// <summary>寄せ始めた（もう寄せている同じ頼みがあれば、その寄せ）。</summary>
/// <param name="Agv">寄せる AGV。</param>
/// <param name="Spot">寄せる先のパネル。</param>
/// <param name="Detail">選んだわけ（人が読む文。頼んだ側がログに残す）。</param>
public sealed record ApproachStarted(ApproachId Approach, AgvSerialNumber Agv, PanelId Spot, string Detail) : ApproachRequestResult;

/// <summary>寄せなかった（待たない。あとで AGV が空いても、配車からは寄せない。頼む側が、頼み直す）。</summary>
/// <param name="Detail">寄せなかったわけ（人が読む文）。</param>
public sealed record ApproachNotStarted(ApproachRefusal Reason, string Detail) : ApproachRequestResult;

/// <summary>寄せるのにかかる時間の見積もり。</summary>
public abstract record ApproachEstimate
{
    private protected ApproachEstimate()
    {
    }
}

/// <summary>いま頼めば寄せる AGV が、寄せる先まで動く時間（移動コスト。予約は考えない）。</summary>
public sealed record ApproachTravelTime(TimeSpan Duration) : ApproachEstimate;

/// <summary>いま頼んでも寄せない。</summary>
public sealed record ApproachUnavailable(ApproachRefusal Reason) : ApproachEstimate;

/// <summary>寄せておく頼みの取りやめの結果。</summary>
public enum ApproachCancelResult
{
    /// <summary>取りやめた（寄せている途中なら AGV を止め、寄せ終えていれば、そのまま。AGV は、ふつうの空きに戻る）。</summary>
    Canceled,

    /// <summary>もう終わっている（知らない番号も）。何もしない。</summary>
    AlreadyEnded,
}

/// <summary>寄せておく頼みが、配車の側のわけで終わったわけ。</summary>
public enum ApproachEndReason
{
    /// <summary>寄せた AGV に、搬送を割り当てた（先回りは、いつでも搬送に譲る）。</summary>
    TakenByTransport,

    /// <summary>寄せた AGV に、充電が要るようになった。</summary>
    Charging,

    /// <summary>寄せた AGV を、システムの判断で使えなくなった（異常、オートでなくなった、登録から外した）。</summary>
    AgvUnavailable,

    /// <summary>運転状態を停止にした。</summary>
    OperationStopped,

    /// <summary>寄せ終えた AGV が、寄せた先にいなくなった（通り道を塞いだので、交通整理が待機パネルへどかした、など）。</summary>
    Displaced,
}

/// <summary>
/// 寄せておく頼みが、配車の側のわけで終わった（頼んだ側の取りやめでは出さない）。頼んだ側が、寄せ直すかを決める。
/// </summary>
public sealed record ApproachEnded(EventMetadata Metadata, ApproachId Approach, string Requester, AgvSerialNumber Agv, ApproachEndReason Reason) : IIntegrationEvent;

/// <summary>
/// 配車の窓口のうち、「このパネルの近くへ、空の AGV を1台寄せておいて」という頼みの口（上位との連携の先回りが使う）。
/// </summary>
/// <remarks>
/// 寄せるのは、搬送も充電も抱えていない AGV のうち、寄せる先に一番近い1台。寄せた AGV は、割り当ての候補のままで、搬送が来たらそちらに使う。
/// 走らせるのは交通整理で、走行の安全は、今までどおりパネルの予約で守る。
/// </remarks>
public interface IAgvApproaches
{
    /// <summary>いま頼めば寄せる AGV が、寄せる先まで動く時間を見積もる（何も変えない）。</summary>
    Task<ApproachEstimate> EstimateApproachAsync(ApproachOrder order, CancellationToken cancellationToken);

    /// <summary>
    /// 空の AGV を1台、受け渡しパネルの手前のパネルへ寄せる。同じ要求元の、同じパネルへの頼みがまだ続いていれば、2台めは寄せずに、その寄せを答える。
    /// 寄せられなければ、待たずに、寄せなかったと答える。
    /// </summary>
    Task<ApproachRequestResult> RequestApproachAsync(ApproachOrder order, CancellationToken cancellationToken);

    /// <summary>寄せておく頼みを取りやめる。寄せている途中なら AGV を止める。寄せ終えた AGV は動かさない（ふつうの空きに戻るだけ）。</summary>
    Task<ApproachCancelResult> CancelApproachAsync(ApproachId approach, CancellationToken cancellationToken);
}
