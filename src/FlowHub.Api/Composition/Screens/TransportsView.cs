using FlowHub.Consumables.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.ToolPlanning.Contracts;
using FlowHub.Works.Contracts;

namespace FlowHub.Api.Composition.Screens;

/// <summary>
/// 画面へ送る搬送の一覧（待ち行列と、AGV に割り当てているもの）。変わるたびに番号を進める。
/// </summary>
/// <param name="Version">様子の番号。1から始まり、変わるたびに1つ進む。</param>
/// <param name="Transports">搬送（番号の順）。</param>
internal sealed record TransportsSnapshot(long Version, IReadOnlyList<TransportSnapshot> Transports)
{
    public bool Equals(TransportsSnapshot? other) => other is not null && Version == other.Version && Transports.SequenceEqual(other.Transports);

    public override int GetHashCode() => HashCode.Combine(Version, Transports.Count);
}

/// <summary>画面へ送る、搬送で運んでいるワーク。レシピは、指定を待っているワークなら null。</summary>
/// <param name="CompletedSteps">終わった工程の数。</param>
/// <param name="TotalSteps">レシピの工程の数（指定を待っているなら 0）。</param>
internal sealed record TransportWorkView(string Id, string? Recipe, int CompletedSteps, int TotalSteps)
{
    /// <summary>
    /// ワークの中身（レシピ、工程の数）を、上位が持つので、送っていないか（ワークの搬送が上位と連携しているとき。送るのは ID だけ。
    /// レシピを指定していないワーク＝中身を知っていて、まだない、とは別）。
    /// </summary>
    public bool ContentsHeldByHost { get; private init; }

    /// <summary>ワークの中身（レシピ、工程の数）を送らない形にする（上位が持つ。ID だけを送る）。</summary>
    public TransportWorkView WithoutContents() => this with { Recipe = null, CompletedSteps = 0, TotalSteps = 0, ContentsHeldByHost = true };

    /// <summary>ワークの記録から作る。記録になければ（取り除いた、など）、ID だけ。</summary>
    public static TransportWorkView Of(string id, WorkRecord? record) => record?.Stage switch
    {
        WorkDesignated designated => new(id, designated.Recipe.Id.Value, designated.CompletedSteps, designated.Recipe.Steps.Count),
        _ => new(id, null, 0, 0),
    };

    /// <summary>記録から外したワークを覚えていないときの、<see cref="OfCargo(string, IReadOnlyDictionary{WorkNumber, WorkRecord}, IReadOnlyDictionary{WorkNumber, WorkId})"/>。</summary>
    public static TransportWorkView OfCargo(string cargo, IReadOnlyDictionary<WorkNumber, WorkRecord> works) =>
        OfCargo(cargo, works, new Dictionary<WorkNumber, WorkId>());

    /// <summary>
    /// ワークの搬送の運ぶものの参照（ワークの変わらない内部の番号）から作る。今の ID に引き直す（仮の ID を直したあとも、新しい ID を出す）。
    /// 搬送の途中で記録から外したワークは、外したときの ID に「（記録から外した）」を添える。どちらにもなければ、参照の文字のまま。
    /// </summary>
    /// <param name="works">ワークの記録（内部の番号ごと）。</param>
    /// <param name="removed">記録から外したワークの、外したときの ID（内部の番号ごと）。</param>
    public static TransportWorkView OfCargo(string cargo, IReadOnlyDictionary<WorkNumber, WorkRecord> works, IReadOnlyDictionary<WorkNumber, WorkId> removed)
    {
        ArgumentNullException.ThrowIfNull(cargo);
        ArgumentNullException.ThrowIfNull(works);
        ArgumentNullException.ThrowIfNull(removed);
        if (!WorkNumber.TryParseCargoRef(cargo, out var number))
        {
            return Of(cargo, null);
        }

        return works.TryGetValue(number, out var record) ? Of(record.Id.Value, record)
            : removed.TryGetValue(number, out var lastId) ? Of(WorkDisplayNames.Removed(lastId), null)
            : Of(cargo, null);
    }

    /// <summary>
    /// 頼んだワークの搬送（搬送の番号と、ワークの変わらない内部の番号）から、搬送ごとに運んでいるワークの今の ID を引く（記録にないワークの搬送は入れない）。
    /// </summary>
    public static IReadOnlyDictionary<TransportId, string> WorkIdsOnTrips(IReadOnlyDictionary<TransportId, WorkNumber> trips, IReadOnlyList<WorkRecord> works)
    {
        ArgumentNullException.ThrowIfNull(trips);
        ArgumentNullException.ThrowIfNull(works);
        var ids = works.ToDictionary(w => w.Number, w => w.Id.Value);
        return trips.Where(t => ids.ContainsKey(t.Value)).ToDictionary(t => t.Key, t => ids[t.Value]);
    }
}

/// <summary>
/// 画面へ送る、1つの搬送。
/// </summary>
/// <param name="Id">搬送の番号。</param>
/// <param name="Source">搬送元の名前（受け渡しの相手。ものを積んだまま止まっていた AGV 自身なら、その AGV）。</param>
/// <param name="Destination">搬送先の名前（受け渡しの相手）。</param>
/// <param name="Purpose">目的（頼んだ側から聞いたもの）。<c>delivery</c>、<c>recovery</c>、<c>deliveryFromAgv</c>、<c>returnFromAgv</c>、ワークの搬送なら <c>work</c>。聞けなければ null。</param>
/// <param name="Method">搬送の方式（頼んだ側から聞いたもの）。<c>kanban</c>、<c>oneTimeKanban</c>、<c>abnormalRecovery</c>。聞けなければ null。</param>
/// <param name="Cargo">運ぶものの、品種ごとの数（品種がわからないものは null）。頼んだ側から聞けなければ、品種なしの数だけ。</param>
/// <param name="Stage">段階。<c>waiting</c>（AGV の割り当て待ち）と、AGV の様子の搬送と同じ段階（<c>movingToSource</c> … <c>interrupted</c>）。</param>
/// <param name="Agv">割り当てた AGV。割り当て待ちなら null。</param>
/// <param name="Paused">一時停止しているか。</param>
/// <param name="NotReady">中断した搬送の AGV が、まだ動かせない理由（やり直す・取りやめるを選べない）。<c>positionReset</c>（位置リセットの前）、<c>notAuto</c>（コントロールステータスがオートでない）。選べるか、中断していなければ null。</param>
internal sealed record TransportSnapshot(long Id, string Source, string Destination, DateTimeOffset NeededBy, string? Purpose, string? Method, IReadOnlyList<CargoCountView> Cargo, string Stage, string? AgvSerialNumber, bool Paused, string? NotReady = null)
{
    /// <summary>配車の搬送と、頼んだ側から聞いた中身を、画面へ送る形にする。</summary>
    /// <param name="description">頼んだ側から聞いた中身。聞けなければ null。</param>
    /// <param name="endpointName">受け渡しの相手の参照を、画面に出す名前にする。</param>
    /// <param name="readinessOf">その AGV の中断した搬送を、やり直すか取りやめてよいか。中断した搬送のときだけ聞く。</param>
    /// <param name="refusal">受け渡しの許可を断ったまま止まっていれば、そのわけ。なければ null。</param>
    /// <param name="running">運転状態がスタートか（許可を頼み直せるかに使う）。</param>
    /// <param name="work">ワークの搬送なら、運んでいるワーク（目的は <c>work</c>、運ぶものは1個）。ワークの搬送でなければ null。</param>
    /// <param name="container">消耗品の入れ物の搬送（消耗品のスタンダード）なら、運んでいる入れ物（目的は <c>container</c>）。でなければ null。</param>
    public static TransportSnapshot From(
        TransportListing listing,
        TransportDescription? description,
        Func<string, string> endpointName,
        Func<string, InterruptedReadiness>? readinessOf = null,
        RefusedTransfer? refusal = null,
        bool running = true,
        TransportWorkView? work = null,
        TransportContainerView? container = null)
    {
        ArgumentNullException.ThrowIfNull(listing);
        ArgumentNullException.ThrowIfNull(endpointName);
        var (stage, agv, paused) = listing.Progress switch
        {
            WaitingForAgv => ("waiting", (string?)null, false),
            AssignedTo assigned => (TransportTexts.Stage(assigned.Stage), assigned.Agv.Value, assigned.Paused),
            _ => throw new ArgumentOutOfRangeException(nameof(listing), listing.Progress, "知らない搬送の進み具合です。"),
        };
        IReadOnlyList<CargoCountView> cargo = description is null
            ? [new CargoCountView(null, listing.CargoRefs.Count)]
            : [.. description.Cargo.Select(c => new CargoCountView((c.Variety as KnownVariety)?.Variety.Value, c.Count))];
        var purpose = work is not null ? "work" : container is not null ? "container" : description is null ? null : PurposeText(description.Purpose);
        return new TransportSnapshot(
            listing.Transport.Value,
            TransportTexts.SourceName(listing.Source, endpointName),
            endpointName(listing.DestinationEndpoint),
            listing.NeededBy,
            purpose,
            description is null ? null : MethodText(description.Method),
            cargo,
            stage,
            agv,
            paused,
            agv is not null && stage is "interrupted" or "interruptedDuringTransfer" && readinessOf is not null ? NotReadyText(readinessOf(agv)) : null)
        {
            Plate = description is null ? null : TransportPlateView.From(description.Plate),
            Refusal = refusal is null ? null : TransportRefusalView.From(refusal, TransferReadinessRule.Of(running, listing.Progress)),
            Work = work,
            Container = container,
            HostRequested = HostRequestedTransports.Includes(listing.Requester),
            PanelCrowded = listing.Progress is WaitingForAgv { PanelCrowded: true },
        };
    }

    /// <summary>消耗品の入れ物の搬送（消耗品のスタンダード）なら、運んでいる入れ物。でなければ null。</summary>
    public TransportContainerView? Container { get; init; }

    /// <summary>
    /// 上位の頼みの搬送か（要求元が、上位との連携）。上位の頼みの搬送は、中断しても、画面から「やり直す」を出さない（取りやめだけ。
    /// docs/domain/host-link.md「モードごとの原則に合わせて決めたこと」）。
    /// </summary>
    public bool HostRequested { get; init; }

    /// <summary>搬送元か搬送先の受け渡しパネルが混んでいるので、AGV を割り当てずに待たせているか（docs/domain/dispatching.md「AGV の割り当て」）。</summary>
    public bool PanelCrowded { get; init; }

    /// <summary>ワークの搬送なら、運んでいるワーク。ワークの搬送でなければ null。</summary>
    public TransportWorkView? Work { get; init; }

    /// <summary>受け渡しの許可を断ったまま止まっていれば、そのわけ（画面に「許可を頼み直す」を出す）。なければ null。</summary>
    public TransportRefusalView? Refusal { get; init; }

    /// <summary>プレートごと運ぶなら、プレートの種類と置き場所。プレートで運ばないか、頼んだ側から聞けなければ null。</summary>
    public TransportPlateView? Plate { get; init; }

    public bool Equals(TransportSnapshot? other) =>
        other is not null
        && Id == other.Id
        && Source == other.Source
        && Destination == other.Destination
        && NeededBy == other.NeededBy
        && Purpose == other.Purpose
        && Method == other.Method
        && Cargo.SequenceEqual(other.Cargo)
        && Stage == other.Stage
        && AgvSerialNumber == other.AgvSerialNumber
        && Paused == other.Paused
        && NotReady == other.NotReady
        && Plate == other.Plate
        && Equals(Refusal, other.Refusal)
        && Work == other.Work
        && Container == other.Container
        && HostRequested == other.HostRequested
        && PanelCrowded == other.PanelCrowded;

    public override int GetHashCode() => HashCode.Combine(Id, Stage, AgvSerialNumber, Paused);

    private static string? NotReadyText(InterruptedReadiness readiness) => readiness switch
    {
        InterruptedReadiness.Ready => null,
        InterruptedReadiness.AgvNotIdle => "positionReset",
        InterruptedReadiness.AgvNotAuto => "notAuto",
        _ => throw new ArgumentOutOfRangeException(nameof(readiness), readiness, "知らない、選べるかの答えです。"),
    };

    private static string MethodText(TransportMethod method) => method switch
    {
        TransportMethod.Kanban => "kanban",
        TransportMethod.OneTimeKanban => "oneTimeKanban",
        TransportMethod.AbnormalRecovery => "abnormalRecovery",
        _ => throw new ArgumentOutOfRangeException(nameof(method), method, "知らない搬送の方式です。"),
    };

    private static string PurposeText(TransportPurpose purpose) => purpose switch
    {
        TransportPurpose.Delivery => "delivery",
        TransportPurpose.Recovery => "recovery",
        TransportPurpose.DeliveryFromAgv => "deliveryFromAgv",
        TransportPurpose.ReturnFromAgv => "returnFromAgv",
        _ => throw new ArgumentOutOfRangeException(nameof(purpose), purpose, "知らない搬送の目的です。"),
    };
}

/// <summary>
/// 上位の頼みの搬送の見分け方（副作用のない判断）。要求元が、上位との連携（<see cref="FlowHub.HostLink.Contracts.HostLinkTransports"/>）の搬送。
/// 上位の頼みの搬送は、中断したら、やり直さずに、上位の次の頼みを待つ（モードごとの原則のスタンダード3「困ったら上位に返す」）。
/// </summary>
internal static class HostRequestedTransports
{
    /// <summary>その要求元の搬送は、上位の頼みの搬送か（ワークの頼みも、消耗品の入れ物の頼みも）。</summary>
    public static bool Includes(string requester) =>
        requester is FlowHub.HostLink.Contracts.HostLinkTransports.WorkRequester or FlowHub.HostLink.Contracts.HostLinkTransports.ConsumableRequester;

    /// <summary>その搬送は、上位の頼みの搬送か（配車の一覧にない搬送は、上位の頼みの搬送として扱わない）。</summary>
    public static bool Includes(TransportId transport, IEnumerable<TransportListing> transports)
    {
        ArgumentNullException.ThrowIfNull(transport);
        ArgumentNullException.ThrowIfNull(transports);
        return transports.Any(t => t.Transport == transport && Includes(t.Requester));
    }
}

/// <summary>受け渡しの許可を断ったわけ。</summary>
/// <param name="Reason"><c>notEnoughFreeSlots</c>（空いているスロットが足りない）、<c>notInStocker</c>（回収するものが記録上ストッカーにない）。</param>
/// <param name="Consumables">わけにかかわる消耗品の ID。</param>
/// <param name="Retry">いま許可を頼み直せるか。<c>ready</c>、<c>systemStopped</c>（停止中）、<c>paused</c>（一時停止中）、<c>interrupted</c>（中断した）、<c>notTransferring</c>。</param>
internal sealed record TransportRefusalView(string Reason, IReadOnlyList<string> Consumables, string Retry = "ready")
{
    public static TransportRefusalView From(RefusedTransfer refusal, TransferReadiness readiness)
    {
        ArgumentNullException.ThrowIfNull(refusal);
        return new(ReasonText(refusal.Reason), [.. refusal.Consumables.Select(c => c.Value)], ReadinessText(readiness));
    }

    public static string ReadinessText(TransferReadiness readiness) => readiness switch
    {
        TransferReadiness.Ready => "ready",
        TransferReadiness.SystemStopped => "systemStopped",
        TransferReadiness.Paused => "paused",
        TransferReadiness.Interrupted => "interrupted",
        TransferReadiness.NotTransferring => "notTransferring",
        _ => throw new ArgumentOutOfRangeException(nameof(readiness), readiness, "知らない受け渡しの状態です。"),
    };

    public static string ReasonText(TransferRefusalReason reason) => reason switch
    {
        TransferRefusalReason.NotEnoughFreeSlots => "notEnoughFreeSlots",
        TransferRefusalReason.NotInStocker => "notInStocker",
        _ => throw new ArgumentOutOfRangeException(nameof(reason), reason, "知らない断ったわけです。"),
    };

    public bool Equals(TransportRefusalView? other) => other is not null && Reason == other.Reason && Retry == other.Retry && Consumables.SequenceEqual(other.Consumables);

    public override int GetHashCode() => Reason.GetHashCode(StringComparison.Ordinal);
}

/// <summary>運ぶものの、品種ごとの数。</summary>
/// <param name="Variety">品種。わからなければ null。</param>
internal sealed record CargoCountView(string? Variety, int Count);

/// <summary>プレートごと運ぶ搬送の、プレートの種類と置き場所（届けるなら届ける先、回収するなら回収する元）。</summary>
internal sealed record TransportPlateView(string PlateType, string DeviceSerialNumber, int Place)
{
    public static TransportPlateView? From(TransportPlate plate) => plate switch
    {
        NoTransportPlate => null,
        PlateAtPlace at => new TransportPlateView(at.PlateType.Value, at.Device.Value, at.Place),
        _ => throw new ArgumentOutOfRangeException(nameof(plate), plate, "知らないプレートの運び方です。"),
    };
}

/// <summary>搬送を画面へ送るときの言葉（AGV の様子の搬送と、搬送の一覧で同じにする）。</summary>
internal static class TransportTexts
{
    /// <summary>搬送元の名前（受け渡しの相手か、ものを積んだまま止まっていた AGV 自身）。</summary>
    public static string SourceName(AssignmentSource source, Func<string, string> endpointName) => source switch
    {
        SourceTransferPoint point => endpointName(point.Endpoint),
        SourceAgv agv => agv.Agv.Value,
        _ => throw new ArgumentOutOfRangeException(nameof(source), source, "知らない搬送元です。"),
    };

    public static string Stage(AssignedTransportStage stage) => stage switch
    {
        AssignedTransportStage.MovingToSource => "movingToSource",
        AssignedTransportStage.LoweringAtSource => "loweringAtSource",
        AssignedTransportStage.TransferringAtSource => "transferringAtSource",
        AssignedTransportStage.RaisingAtSource => "raisingAtSource",
        AssignedTransportStage.MovingToDestination => "movingToDestination",
        AssignedTransportStage.LoweringAtDestination => "loweringAtDestination",
        AssignedTransportStage.TransferringAtDestination => "transferringAtDestination",
        AssignedTransportStage.RaisingAtDestination => "raisingAtDestination",
        AssignedTransportStage.Interrupted => "interrupted",
        AssignedTransportStage.InterruptedDuringTransfer => "interruptedDuringTransfer",
        AssignedTransportStage.RaisingForRetry => "raisingForRetry",
        _ => throw new ArgumentOutOfRangeException(nameof(stage), stage, "知らない搬送の段階です。"),
    };
}
