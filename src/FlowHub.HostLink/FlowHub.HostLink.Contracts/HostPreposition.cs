using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.Traffic.Contracts;
using FlowHub.Works.Contracts;

namespace FlowHub.HostLink.Contracts;

// ワークのコネクテッド：先回りと、時間の実績の見える化（docs/domain/host-link.md「ワークのモード」の「コネクテッドの中身」の「先回り」「見える化」）。
// 加工が終わる時刻を、装置ごとの加工の時間の実績から見積もって、空の AGV を装置の受け渡しパネルの手前へ寄せておく。
// 寄せるだけで、積み込みは上位の頼みが来てから。装置には指示を出さない。

/// <summary>先回りの決めごと（設定で決める）。</summary>
public sealed record HostPrepositionSettings
{
    /// <summary>取りに来るまで待った時間の記録を残す日数の既定値（消耗品のこれまでの動きと同じ 365 日）。</summary>
    public const int DefaultPickupWaitRetentionDays = 365;

    /// <param name="giveUpAfter">終わる見込みの時刻を、この時間過ぎても、その装置から積む頼みが来なければ、先回りをやめる。</param>
    /// <param name="retryInterval">寄せられる AGV がいないときなどに、見直すまでの間隔。</param>
    /// <param name="pickupWaitRetention">取りに来るまで待った時間の記録を残す長さ。これより古い記録は消す。</param>
    /// <exception cref="ArgumentOutOfRangeException">時間が 0 以下のとき。</exception>
    public HostPrepositionSettings(TimeSpan giveUpAfter, TimeSpan retryInterval, TimeSpan pickupWaitRetention)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(giveUpAfter, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(retryInterval, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(pickupWaitRetention, TimeSpan.Zero);
        GiveUpAfter = giveUpAfter;
        RetryInterval = retryInterval;
        PickupWaitRetention = pickupWaitRetention;
    }

    /// <summary>やめるまでの時間の既定値（5 分。docs/domain/host-link.md「コネクテッドの中身」）。</summary>
    public static TimeSpan DefaultGiveUpAfter => TimeSpan.FromMinutes(5);

    /// <summary>見直す間隔の既定値（10 秒。設定にはしていない）。</summary>
    public static TimeSpan DefaultRetryInterval => TimeSpan.FromSeconds(10);

    /// <summary>既定：5 分過ぎたらやめる、10 秒ごとに見直す、待った時間の記録は 365 日残す。</summary>
    public static HostPrepositionSettings Default => new(DefaultGiveUpAfter, DefaultRetryInterval, TimeSpan.FromDays(DefaultPickupWaitRetentionDays));

    public TimeSpan GiveUpAfter { get; }

    public TimeSpan RetryInterval { get; }

    public TimeSpan PickupWaitRetention { get; }
}

/// <summary>加工が終わる見込み（装置ごと）。</summary>
public abstract record HostFinishForecast
{
    private protected HostFinishForecast()
    {
    }

    /// <summary>見込みがない（加工中のワークがない、始まりを知らない、実績が足りない）。</summary>
    public static HostFinishForecast None { get; } = new HostFinishNotForecast();

    public static HostFinishForecast Expected(WorkId work, DateTimeOffset at) => new HostFinishExpected(work, at);
}

/// <summary>見込みがない。</summary>
public sealed record HostFinishNotForecast : HostFinishForecast
{
    internal HostFinishNotForecast()
    {
    }
}

/// <summary>加工が終わる見込みの時刻（加工中のワークが複数あれば、一番早く終わる見込みのもの）。見積もりなので、外れることがある。</summary>
public sealed record HostFinishExpected : HostFinishForecast
{
    internal HostFinishExpected(WorkId work, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(work);
        Work = work;
        At = at;
    }

    public WorkId Work { get; }

    public DateTimeOffset At { get; }
}

/// <summary>直近の、取りに来るまで待った時間。</summary>
public abstract record HostLatestPickupWait
{
    private protected HostLatestPickupWait()
    {
    }

    /// <summary>まだ実績がない。</summary>
    public static HostLatestPickupWait None { get; } = new HostNoPickupWait();

    public static HostLatestPickupWait Of(TimeSpan duration, DateTimeOffset loadedAt) => new HostPickupWaited(duration, loadedAt);
}

/// <summary>まだ実績がない。</summary>
public sealed record HostNoPickupWait : HostLatestPickupWait
{
    internal HostNoPickupWait()
    {
    }
}

/// <summary>待った時間と、AGV が積み終えた時刻。</summary>
public sealed record HostPickupWaited : HostLatestPickupWait
{
    internal HostPickupWaited(TimeSpan duration, DateTimeOffset loadedAt)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(duration, TimeSpan.Zero);
        Duration = duration;
        LoadedAt = loadedAt;
    }

    public TimeSpan Duration { get; }

    public DateTimeOffset LoadedAt { get; }
}

/// <summary>
/// 装置の待ち時間の実績のまとめ：加工が終わってから、AGV が積み終えるまで待った時間。
/// </summary>
/// <param name="TodayCount">今日（サーバーの現地時刻の 0 時から）積み終えた回数。</param>
/// <param name="TodayAverage">今日の平均（回数が 0 なら 0）。</param>
/// <param name="Latest">直近の値（今日でなくても）。</param>
public sealed record HostPickupWaitSummary(int TodayCount, TimeSpan TodayAverage, HostLatestPickupWait Latest)
{
    /// <summary>まだ実績がない。</summary>
    public static HostPickupWaitSummary None { get; } = new(0, TimeSpan.Zero, HostLatestPickupWait.None);
}

/// <summary>装置ごとの、加工が終わる見込みと、待ち時間の実績（見える化）。</summary>
public sealed record HostDeviceTiming(DeviceSerialNumber Device, HostFinishForecast Forecast, HostPickupWaitSummary Waits);

/// <summary>
/// 先回りのもと：何をきっかけに寄せるか。見積もった見込みの時刻か、「加工が終わった」の知らせ
/// （見込みより早く終わって、まだ寄せていなかったときと、実績が足りなくて見積もれない装置）。
/// </summary>
public abstract record HostPrepositionBasis
{
    private protected HostPrepositionBasis()
    {
    }

    /// <summary>加工が終わる見込みの時刻をもとに、その前に寄せる。</summary>
    public static HostPrepositionBasis Forecast(DateTimeOffset expectedAt) => new HostPrepositionForecast(expectedAt);

    /// <summary>「加工が終わった」の知らせをもとに、その場で寄せる。</summary>
    public static HostPrepositionBasis Finished(DateTimeOffset finishedAt) => new HostPrepositionFinished(finishedAt);
}

/// <summary>加工が終わる見込みの時刻をもとにした先回り（見積もりなので、外れることがある）。</summary>
public sealed record HostPrepositionForecast : HostPrepositionBasis
{
    internal HostPrepositionForecast(DateTimeOffset expectedAt) => ExpectedAt = expectedAt;

    /// <summary>加工が終わる見込みの時刻。</summary>
    public DateTimeOffset ExpectedAt { get; }
}

/// <summary>「加工が終わった」の知らせをもとにした先回り。</summary>
public sealed record HostPrepositionFinished : HostPrepositionBasis
{
    internal HostPrepositionFinished(DateTimeOffset finishedAt) => FinishedAt = finishedAt;

    /// <summary>「加工が終わった」の知らせを受けた時刻。</summary>
    public DateTimeOffset FinishedAt { get; }
}

/// <summary>先回りで寄せている AGV（寄せている途中か、寄せ終えたもの）。</summary>
/// <param name="Device">どの装置のためか。</param>
/// <param name="Work">加工が終わるのを待っている（か、加工が終わって取りに来るのを待っている）ワーク。</param>
/// <param name="Basis">先回りのもと（見込みの時刻か、「加工が終わった」の知らせ）。</param>
public sealed record HostPrepositionedAgv(DeviceSerialNumber Device, AgvSerialNumber Agv, WorkId Work, HostPrepositionBasis Basis);

/// <summary>見える化に出す、時間の実績と先回り（コネクテッド）。</summary>
public sealed record HostTimingWatch
{
    public HostTimingWatch(IEnumerable<HostDeviceTiming> devices, IEnumerable<HostPrepositionedAgv> prepositions)
    {
        ArgumentNullException.ThrowIfNull(devices);
        ArgumentNullException.ThrowIfNull(prepositions);
        Devices = [.. devices.OrderBy(d => d.Device.Value, StringComparer.Ordinal)];
        Prepositions = [.. prepositions.OrderBy(p => p.Device.Value, StringComparer.Ordinal)];
    }

    /// <summary>何も見ていない（スタンダード）。</summary>
    public static HostTimingWatch Nothing { get; } = new([], []);

    /// <summary>ワークを扱う装置ごと（シリアルナンバーの順）。</summary>
    public IReadOnlyList<HostDeviceTiming> Devices { get; }

    /// <summary>先回りで寄せている AGV（装置のシリアルナンバーの順。1つの装置に1台だけ）。</summary>
    public IReadOnlyList<HostPrepositionedAgv> Prepositions { get; }

    public bool Equals(HostTimingWatch? other) => other is not null && Devices.SequenceEqual(other.Devices) && Prepositions.SequenceEqual(other.Prepositions);

    public override int GetHashCode() => HashCode.Combine(Devices.Count, Prepositions.Count);
}

/// <summary>先回りの進み具合（ログに残す）。</summary>
public enum HostPrepositionStep
{
    /// <summary>先回りを予定した（終わる時刻を見積もった。または、「加工が終わった」の知らせで、すぐ寄せることにした）。</summary>
    Planned,

    /// <summary>先回りしない（実績が足りないので見積もらない。「加工が終わった」が来たが、寄せない）。</summary>
    NotPlanned,

    /// <summary>空の AGV を寄せ始めた。</summary>
    Approaching,

    /// <summary>まだ寄せられないので、待っている（寄せられる AGV がいない、など）。</summary>
    Waiting,

    /// <summary>先回りを終えた（積む頼みが来た、やめた）。</summary>
    Ended,
}

/// <summary>
/// 先回りの判断をした（見積もり、寄せ始める時刻、寄せるか寄せないか、やめるか。組み立てが、わけをログに残す。画面のメッセージには出さない）。
/// </summary>
/// <param name="Detail">判断のわけ。</param>
public sealed record HostPrepositionChanged(EventMetadata Metadata, DeviceSerialNumber Device, WorkId Work, HostPrepositionStep Step, string Detail) : IIntegrationEvent;
