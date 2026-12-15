using FlowHub.HostLink.Contracts;

namespace FlowHub.Api.Composition.Screens;

/// <summary>
/// ワークのコネクテッドの見える化の読み元（docs/domain/host-link.md「コネクテッドの中身」）：装置とローダーの知らせから覚えた様子と、
/// 配車へ頼まずに待たせている上位の頼み（搬送先の装置が受け入れできない、搬送元の装置の加工が終わっていない）。コネクテッドでなければ、何もない。
/// </summary>
/// <param name="Equipment">装置とローダーの様子（シリアルナンバーの順）。</param>
/// <param name="HeldBack">待たせている頼み（受けた順。配車の搬送がないので、搬送の一覧にはない）。</param>
internal sealed record HostWorkWatchState(HostEquipmentWatch Equipment, IReadOnlyList<HostTransportStatus> HeldBack)
{
    /// <summary>何も見ていない（インテグレーテッド、スタンダード）。</summary>
    public static HostWorkWatchState Nothing { get; } = new(HostEquipmentWatch.Nothing, []);

    /// <summary>装置ごとの、加工が終わる見込みと待ち時間の実績、先回りで寄せている AGV（M2d-2）。</summary>
    public HostTimingWatch Timing { get; init; } = HostTimingWatch.Nothing;

    /// <summary>画面へ送る形（番号を付ける）。</summary>
    public WorkWatchSnapshot ToSnapshot(long version) => new(
        version,
        [.. Equipment.Devices.Select(device => WatchedDeviceWire.From(device).With(Timing.Devices.FirstOrDefault(t => t.Device == device.Device)))],
        [.. Equipment.Loaders.Select(WatchedLoaderWire.From)],
        [.. HeldBack.Select(WaitingTransportWire.From)])
    {
        Prepositions = [.. Timing.Prepositions.Select(WatchedPrepositionWire.From)],
    };

    public bool Equals(HostWorkWatchState? other) =>
        other is not null && Equipment.Equals(other.Equipment) && HeldBack.SequenceEqual(other.HeldBack) && Timing.Equals(other.Timing);

    public override int GetHashCode() => HashCode.Combine(Equipment, HeldBack.Count, Timing);
}

/// <summary>
/// 画面へ送る、ワークのコネクテッドの見える化（装置とローダーの様子、待たせている頼み）。変わるたびに番号を進め、画面は古い番号の様子を捨てる。
/// コネクテッドでなければ、どれも空。
/// </summary>
/// <param name="Version">様子の番号。1から始まり、変わるたびに1つ進む。</param>
/// <param name="Devices">ワークを扱う装置の様子（シリアルナンバーの順）。ワークか地図の閲覧があれば送る。</param>
/// <param name="Loaders">設定のあるローダーの様子（シリアルナンバーの順）。ワークか地図の閲覧があれば送る。</param>
/// <param name="Waiting">待たせている頼み（受けた順）。搬送の閲覧があれば送る。</param>
internal sealed record WorkWatchSnapshot(
    long Version, IReadOnlyList<WatchedDeviceWire> Devices, IReadOnlyList<WatchedLoaderWire> Loaders, IReadOnlyList<WaitingTransportWire> Waiting)
{
    /// <summary>先回りで寄せている AGV（装置のシリアルナンバーの順。1つの装置に1台だけ）。ワークか地図の閲覧があれば送る。</summary>
    public IReadOnlyList<WatchedPrepositionWire> Prepositions { get; init; } = [];

    public bool Equals(WorkWatchSnapshot? other) =>
        other is not null && Version == other.Version && Devices.SequenceEqual(other.Devices) && Loaders.SequenceEqual(other.Loaders) && Waiting.SequenceEqual(other.Waiting)
        && Prepositions.SequenceEqual(other.Prepositions);

    public override int GetHashCode() => HashCode.Combine(Version, Devices.Count, Loaders.Count, Waiting.Count, Prepositions.Count);
}

/// <summary>先回りで寄せている AGV（寄せている途中か、寄せ終えたもの）。</summary>
/// <param name="DeviceSerialNumber">どの装置のためか。</param>
/// <param name="Agv">寄せている AGV のシリアルナンバー。</param>
/// <param name="WorkId">加工が終わるのを待っている（か、加工が終わって取りに来るのを待っている）ワークの ID。</param>
/// <param name="ExpectedFinishAt">加工が終わる見込みの時刻（見積もりで寄せたとき）。「加工が終わった」の知らせで寄せたときは null。</param>
/// <param name="FinishedAt">「加工が終わった」の知らせを受けた時刻（その知らせで寄せたとき）。見積もりで寄せたときは null。</param>
internal sealed record WatchedPrepositionWire(string DeviceSerialNumber, string Agv, string WorkId, DateTimeOffset? ExpectedFinishAt, DateTimeOffset? FinishedAt)
{
    /// <exception cref="ArgumentOutOfRangeException">知らない、先回りのもとのとき。</exception>
    public static WatchedPrepositionWire From(HostPrepositionedAgv preposition)
    {
        ArgumentNullException.ThrowIfNull(preposition);
        return preposition.Basis switch
        {
            HostPrepositionForecast { ExpectedAt: var expectedAt } => new(preposition.Device.Value, preposition.Agv.Value, preposition.Work.Value, expectedAt, null),
            HostPrepositionFinished { FinishedAt: var finishedAt } => new(preposition.Device.Value, preposition.Agv.Value, preposition.Work.Value, null, finishedAt),
            var other => throw new ArgumentOutOfRangeException(nameof(preposition), other, "知らない、先回りのもとです。"),
        };
    }
}

/// <summary>
/// 装置の待ち時間の実績：加工が終わってから、AGV が積み終えるまで待った時間。
/// </summary>
/// <param name="TodayCount">今日（サーバーの現地時刻の 0 時から）積み終えた回数。</param>
/// <param name="TodayAverageSeconds">今日の平均（秒）。今日の実績がなければ null。</param>
/// <param name="LatestSeconds">直近の値（秒。今日でなくても）。まだ実績がなければ null。</param>
/// <param name="LatestAt">直近の、AGV が積み終えた時刻。まだ実績がなければ null。</param>
internal sealed record WatchedPickupWaitsWire(int TodayCount, double? TodayAverageSeconds, double? LatestSeconds, DateTimeOffset? LatestAt)
{
    /// <summary>まだ実績がない。</summary>
    public static WatchedPickupWaitsWire None { get; } = new(0, null, null, null);

    /// <exception cref="ArgumentOutOfRangeException">知らない、直近の値のとき。</exception>
    public static WatchedPickupWaitsWire From(HostPickupWaitSummary waits)
    {
        ArgumentNullException.ThrowIfNull(waits);
        double? average = waits.TodayCount == 0 ? null : waits.TodayAverage.TotalSeconds;
        return waits.Latest switch
        {
            HostNoPickupWait => new(waits.TodayCount, average, null, null),
            HostPickupWaited { Duration: var duration, LoadedAt: var at } => new(waits.TodayCount, average, duration.TotalSeconds, at),
            var other => throw new ArgumentOutOfRangeException(nameof(waits), other, "知らない、直近の待った時間です。"),
        };
    }
}

/// <summary>装置の様子（知らせから覚えたもの）。</summary>
/// <param name="AcceptSignals">
/// 「受け入れできる」の知らせを、<c>neverHeard</c>（まだ一度も受けていない。この装置へ運ぶ頼みは、待たせない）か、<c>heard</c>（受けたことがある）。
/// </param>
/// <param name="FinishSignals">
/// 「加工が終わった」の知らせを、<c>neverHeard</c>（まだ一度も受けていない。この装置から積む頼みは、待たせない）か、<c>heard</c>（受けたことがある）。
/// どちらも <c>neverHeard</c> なら、知らせをまだ一度も受けていない装置（ほかの項目は、空）。
/// </param>
/// <param name="Accepting">まだ使っていない「受け入れできる」の知らせがあるか（運ぶ途中の搬送が押さえているものも含む）。</param>
/// <param name="Processing">加工中のワークの ID（装置の上にあって、「加工が終わった」がまだ来ていないもの）。</param>
/// <param name="Finished">加工が終わって、取りに来るのを待っているワークの ID。</param>
internal sealed record WatchedDeviceWire(
    string SerialNumber, string AcceptSignals, string FinishSignals, bool Accepting, IReadOnlyList<string> Processing, IReadOnlyList<string> Finished)
{
    /// <summary>知らせを、まだ一度も受けていない。</summary>
    public const string NeverHeard = "neverHeard";

    /// <summary>知らせを受けたことがある。</summary>
    public const string Heard = "heard";

    /// <exception cref="ArgumentOutOfRangeException">知らない様子のとき。</exception>
    public static WatchedDeviceWire From(HostDeviceWatch watch)
    {
        ArgumentNullException.ThrowIfNull(watch);
        return watch.Condition switch
        {
            HostDeviceNeverHeard => new(watch.Device.Value, NeverHeard, NeverHeard, false, [], []),
            HostDeviceHeard heard => new(
                watch.Device.Value,
                heard.Signals.IncludesAcceptance() ? Heard : NeverHeard,
                heard.Signals.IncludesWork() ? Heard : NeverHeard,
                heard.Accepting,
                [.. heard.Processing.Select(w => w.Value)],
                [.. heard.Finished.Select(w => w.Value)]),
            var other => throw new ArgumentOutOfRangeException(nameof(watch), other, "知らない、装置の様子です。"),
        };
    }

    /// <summary>
    /// 加工が終わる見込みの時刻（装置ごとの加工の時間の実績から見積もったもの。加工中のワークが複数あれば、一番早いもの）。
    /// 見込みがなければ null（加工中のワークがない、始まりを知らない、実績が 3 回に足りない）。
    /// </summary>
    public DateTimeOffset? ExpectedFinishAt { get; init; }

    /// <summary>装置の待ち時間の実績（加工が終わってから、AGV が積み終えるまで）。</summary>
    public WatchedPickupWaitsWire PickupWaits { get; init; } = WatchedPickupWaitsWire.None;

    /// <summary>加工が終わる見込みと、待ち時間の実績を添える（その装置のものがなければ、そのまま）。</summary>
    /// <exception cref="ArgumentOutOfRangeException">知らない見込みのとき。</exception>
    public WatchedDeviceWire With(HostDeviceTiming? timing) => timing is null
        ? this
        : this with
        {
            ExpectedFinishAt = timing.Forecast switch
            {
                HostFinishNotForecast => null,
                HostFinishExpected { At: var at } => at,
                var other => throw new ArgumentOutOfRangeException(nameof(timing), other, "知らない、加工が終わる見込みです。"),
            },
            PickupWaits = WatchedPickupWaitsWire.From(timing.Waits),
        };

    public bool Equals(WatchedDeviceWire? other) =>
        other is not null && SerialNumber == other.SerialNumber && AcceptSignals == other.AcceptSignals && FinishSignals == other.FinishSignals && Accepting == other.Accepting
        && Processing.SequenceEqual(other.Processing) && Finished.SequenceEqual(other.Finished)
        && ExpectedFinishAt == other.ExpectedFinishAt && PickupWaits == other.PickupWaits;

    public override int GetHashCode() => HashCode.Combine(SerialNumber, AcceptSignals, FinishSignals, Accepting, Processing.Count, Finished.Count);
}

/// <summary>ローダーの様子（知らせから覚えたもの。見える化だけ）。</summary>
/// <param name="Signals"><c>neverHeard</c>（知らせを、まだ一度も受けていない）か <c>heard</c>（受けたことがある。ローダーは搬送を待たせないので、種類ごとには分けない）。</param>
/// <param name="Accepting">まだ使っていない「出庫を受け入れできる」の知らせがあるか。</param>
/// <param name="Entered">「入庫した」と知らせてきて、まだ運び出されても取り出されてもいないワークの ID。</param>
internal sealed record WatchedLoaderWire(string SerialNumber, string Signals, bool Accepting, IReadOnlyList<string> Entered)
{
    /// <exception cref="ArgumentOutOfRangeException">知らない様子のとき。</exception>
    public static WatchedLoaderWire From(HostLoaderWatch watch)
    {
        ArgumentNullException.ThrowIfNull(watch);
        return watch.Condition switch
        {
            HostLoaderNeverHeard => new(watch.Loader.Value, WatchedDeviceWire.NeverHeard, false, []),
            HostLoaderHeard heard => new(watch.Loader.Value, WatchedDeviceWire.Heard, heard.Accepting, [.. heard.Entered.Select(w => w.Value)]),
            var other => throw new ArgumentOutOfRangeException(nameof(watch), other, "知らない、ローダーの様子です。"),
        };
    }

    public bool Equals(WatchedLoaderWire? other) =>
        other is not null && SerialNumber == other.SerialNumber && Signals == other.Signals && Accepting == other.Accepting && Entered.SequenceEqual(other.Entered);

    public override int GetHashCode() => HashCode.Combine(SerialNumber, Signals, Accepting, Entered.Count);
}

/// <summary>搬送元か搬送先。</summary>
/// <param name="Kind"><c>loader</c> か <c>device</c>。</param>
internal sealed record WatchedPlaceWire(string Kind, string SerialNumber)
{
    /// <exception cref="ArgumentOutOfRangeException">ローダーでも装置でもないとき。</exception>
    public static WatchedPlaceWire From(HostWorkPlace place)
    {
        ArgumentNullException.ThrowIfNull(place);
        return place.Kind switch
        {
            HostWorkPlaceKind.Loader => new("loader", place.SerialNumber),
            HostWorkPlaceKind.Device => new("device", place.SerialNumber),
            var other => throw new ArgumentOutOfRangeException(nameof(place), other, "搬送元と搬送先は、ローダーか装置です。"),
        };
    }
}

/// <summary>待たせている頼み（まだ配車へ頼んでいないので、搬送の番号はない）。</summary>
/// <param name="CommandId">上位のコマンド ID。</param>
/// <param name="Reason">
/// 待っているわけ。<c>destinationNotAccepting</c>（搬送先の装置が「受け入れできる」と知らせていない）か、
/// <c>sourceNotFinished</c>（搬送元の装置から「加工が終わった」が来ていない）。
/// </param>
internal sealed record WaitingTransportWire(string CommandId, string WorkId, WatchedPlaceWire Source, WatchedPlaceWire Destination, string Reason)
{
    /// <exception cref="ArgumentOutOfRangeException">待たせている頼みのわけでないとき。</exception>
    public static WaitingTransportWire From(HostTransportStatus status)
    {
        ArgumentNullException.ThrowIfNull(status);
        return new(
            status.Command.Value,
            status.Work.Value,
            WatchedPlaceWire.From(status.Source),
            WatchedPlaceWire.From(status.Destination),
            status.Waiting switch
            {
                HostWaitingReason.DestinationNotAccepting => "destinationNotAccepting",
                HostWaitingReason.SourceNotFinished => "sourceNotFinished",
                var other => throw new ArgumentOutOfRangeException(nameof(status), other, "待たせている頼みのわけではありません。"),
            });
    }
}
