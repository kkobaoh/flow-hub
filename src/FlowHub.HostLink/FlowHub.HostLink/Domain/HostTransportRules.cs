using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.HostLink.Contracts;
using FlowHub.Map.Contracts;
using FlowHub.Works.Contracts;

namespace FlowHub.HostLink.Domain;

/// <summary>受け渡しをする場所：受け渡しパネルと、配車に渡す受け渡しの相手の参照（<c>device:…</c>、<c>loader:…</c>）。</summary>
internal sealed record HostTransferPlace(PanelId Panel, string Endpoint);

/// <summary>
/// 受けた頼み（コマンド ID ごとの覚え。DB に残す）。同じコマンド ID の頼みがもう一度届いたら、中身を比べて、前の答えを返す。
/// </summary>
/// <param name="Request">受けた頼みの中身。</param>
/// <param name="Work">運ぶワークの、変わらない内部の番号（配車への頼みの、運ぶものの参照）。</param>
/// <param name="Source">搬送元（頼みを受けたときの所在から決めたもの）。</param>
/// <param name="Dispatch">配車への頼み方（待たせている、頼んだ、頼まないまま終わった）。</param>
/// <param name="Answer">返した答え。</param>
/// <param name="AcceptedAt">受けた時刻。</param>
internal sealed record HostCommand(HostWorkTransportRequest Request, WorkNumber Work, WorkAcceptor Source, HostDispatch Dispatch, HostRequestAccepted Answer, DateTimeOffset AcceptedAt)
{
    /// <summary>
    /// 待たせていた頼みを、配車へ頼んだ。
    /// </summary>
    /// <param name="holdsAcceptance">搬送先の装置の「受け入れできる」の知らせを、この頼みのために押さえたか。</param>
    /// <exception cref="InvalidOperationException">待たせている頼みでないとき（2度は頼まない）。</exception>
    public HostCommand Requested(TransportId transport, bool holdsAcceptance) => Dispatch is HostDispatch.Held
        ? this with { Dispatch = new HostDispatch.Requested(transport) { HoldsAcceptance = holdsAcceptance } }
        : throw new InvalidOperationException($"コマンド {Request.Command} は、待たせている頼みではありません（{Dispatch}）。");

    /// <summary>押さえていた「受け入れできる」の知らせを手放す（使い切った、または、運ばずに終わった）。押さえていなければ、この記録をそのまま返す。</summary>
    public HostCommand WithoutAcceptance() => Dispatch is HostDispatch.Requested { HoldsAcceptance: true } requested
        ? this with { Dispatch = requested with { HoldsAcceptance = false } }
        : this;

    /// <summary>進み具合（最後に報告したもの）。</summary>
    public HostTransportProgress Progress { get; init; } = HostTransportProgress.Accepted;

    /// <summary>待っているわけ（進み具合が「待っている」のときだけ）。</summary>
    public HostWaitingReason Waiting { get; init; } = HostWaitingReason.NotWaiting;

    /// <summary>もう終わったか（終わった、取りやめた。再起動で搬送が残らなかったものも）。終わった頼みは、今ある搬送に数えない。</summary>
    public bool Ended { get; init; }

    /// <summary>
    /// 進み具合を進める。もう終わった頼みと、同じ進み具合（待っているなら、同じわけ）は、変えずにこの記録をそのまま返す
    /// （同じ知らせが重なって届いても、遅れて届いても、結果が変わらない）。終わった・取りやめたで、終わりにする。
    /// </summary>
    public HostCommand Advance(HostTransportProgress progress, HostWaitingReason waiting)
    {
        if (Ended || (Progress == progress && Waiting == waiting))
        {
            return this;
        }

        var ended = progress is HostTransportProgress.Completed or HostTransportProgress.Canceled;
        return this with
        {
            Progress = progress,
            Waiting = waiting,
            Ended = ended,

            // 待たせたまま終わった頼みは、配車へ頼まないまま終わった
            Dispatch = ended && Dispatch is HostDispatch.Held ? HostDispatch.NotRequested : Dispatch,
        };
    }

    /// <summary>
    /// AGV を割り当てた。まだ積んでいない頼み（受けた、待っている）だけを進める。もう「AGV を割り当てた」より先へ進んだ頼み（積んだ、降ろした、中断した、終わった）と、
    /// 付け替えのあとに割り当て直された頼み（進み具合は「AGV を割り当てた」のまま）は、変えずにこの記録をそのまま返す（遅れて届いた知らせで、進み具合を戻さない）。
    /// </summary>
    public HostCommand AssignAgv() => Progress switch
    {
        HostTransportProgress.Accepted or HostTransportProgress.Waiting => Advance(HostTransportProgress.AgvAssigned, HostWaitingReason.NotWaiting),
        HostTransportProgress.AgvAssigned or HostTransportProgress.Loaded or HostTransportProgress.Unloaded
            or HostTransportProgress.Interrupted or HostTransportProgress.Completed or HostTransportProgress.Canceled => this,
        _ => throw new InvalidOperationException($"知らない進み具合です（{Progress}）。"),
    };
}

/// <summary>
/// 受けた頼みの、配車への頼み方。待たせている（コネクテッド：搬送先の装置が受け入れできない、搬送元の加工が終わっていない）あいだは、配車の搬送がない。
/// </summary>
internal abstract record HostDispatch
{
    private HostDispatch()
    {
    }

    /// <summary>配車へ頼まないまま終わった（待たせているあいだに取りやめた、再起動した）。</summary>
    public static HostDispatch NotRequested { get; } = new NeverRequested();

    /// <summary>待たせている（まだ配車へ頼んでいない）。運び方は、頼みを受けたときに決めたもの（メモリーにだけ持つ。再起動したら、頼みは中断にする）。</summary>
    internal sealed record Held(HostTransportPlan Plan) : HostDispatch;

    /// <summary>配車へ頼んだ。</summary>
    /// <param name="Transport">配車に頼んだ搬送。</param>
    internal sealed record Requested(TransportId Transport) : HostDispatch
    {
        /// <summary>
        /// 搬送先の装置の「受け入れできる」の知らせを、この搬送のために押さえているか（降ろし終えたら使い切り、運ばずに終わったら手放す。
        /// メモリーにだけ持つ。再起動したら、知らせはまだ使っていないに戻る）。
        /// </summary>
        public bool HoldsAcceptance { get; init; }
    }

    /// <summary>配車へ頼まないまま終わった。</summary>
    internal sealed record NeverRequested : HostDispatch;
}

/// <summary>頼みを判断するのに要る、今の様子（読んだときの写し）。</summary>
/// <param name="Remembered">同じコマンド ID の、前に受けた頼み（なければ null）。</param>
/// <param name="Work">頼まれた ID のワークの記録（知らない ID なら null）。</param>
/// <param name="WorkInTransport">そのワークを運ぶ、まだ終わっていない上位の頼みの搬送があるか。</param>
/// <param name="Devices">装置のワークの設定。</param>
/// <param name="Loaders">設定のあるローダーの、ワークの設定。</param>
/// <param name="CarrierFor">その形のワークを運ぶキャリアの種類。</param>
/// <param name="PlaceOf">登録にある、受け渡しをする場所（登録になければ null）。</param>
/// <param name="Running">運転状態がスタートか。</param>
/// <param name="Now">頼みを受けた時刻。</param>
internal sealed record HostTransportFacts(
    HostCommand? Remembered,
    WorkRecord? Work,
    bool WorkInTransport,
    IReadOnlyDictionary<DeviceSerialNumber, DeviceWorkSetting> Devices,
    IReadOnlyDictionary<LoaderSerialNumber, LoaderWorkSetting> Loaders,
    Func<WorkForm, WorkCarrier> CarrierFor,
    Func<WorkAcceptor, HostTransferPlace?> PlaceOf,
    bool Running,
    DateTimeOffset Now);

/// <summary>受けた頼みの運び方。</summary>
/// <param name="RegisterAtSource">知らない ID なので、搬送元にあるものとして、先に記録を作るか。</param>
/// <param name="Form">積むときのワークの形（搬送元の設定から決めたもの）。</param>
/// <param name="Waiting">待っているわけ（運転状態が停止なら、そのこと）。</param>
internal sealed record HostTransportPlan(
    bool RegisterAtSource,
    WorkAcceptor Source,
    HostTransferPlace From,
    HostTransferPlace To,
    WorkForm Form,
    CarrierTypeId Carrier,
    TransportPriority Priority,
    DateTimeOffset NeededBy,
    HostWaitingReason Waiting);

/// <summary>頼みを判断した結果。</summary>
internal abstract record HostTransportDecision
{
    private HostTransportDecision()
    {
    }

    /// <summary>同じコマンド ID で、中身も同じ：2度運ばずに、前の答えを返す。</summary>
    internal sealed record Replay(HostRequestAccepted Answer) : HostTransportDecision;

    /// <summary>断る。</summary>
    internal sealed record Refuse(HostRequestRefusal Reason) : HostTransportDecision;

    /// <summary>受けて運ぶ。</summary>
    internal sealed record Carry(HostTransportPlan Plan) : HostTransportDecision;
}

/// <summary>
/// 上位からの搬送の頼みを、受けるか断るかの判断（副作用のない計算）。docs/domain/host-link.md「上位からの搬送の頼み」「ワークのモード」。
/// </summary>
internal static class HostTransportRules
{
    public static HostTransportDecision Decide(HostWorkTransportRequest request, HostTransportFacts facts)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(facts);

        // 同じコマンド ID：中身が同じなら前の答え、違えば断る（今の様子では判断し直さない）
        if (facts.Remembered is { } remembered)
        {
            return remembered.Request == request ? new HostTransportDecision.Replay(remembered.Answer) : new HostTransportDecision.Refuse(HostRequestRefusal.CommandIdReused);
        }

        if (facts.WorkInTransport)
        {
            return new HostTransportDecision.Refuse(HostRequestRefusal.AlreadyInTransport);
        }

        // 搬送元：このシステムが持つ所在から決める。知らない ID は、添えた搬送元（ローダーでも装置でも）にあるものとして記録を作る
        WorkAcceptor source;
        var register = false;
        switch (facts.Work?.Location, request.Source)
        {
            case (null, SourceNotGiven):
                return new HostTransportDecision.Refuse(HostRequestRefusal.UnknownWorkWithoutSource);
            case (null, SourceGiven { Place: var given }):
                source = given;
                register = true;
                break;
            case (OnLoader { Loader: var loader }, _):
                source = WorkAcceptor.Loader(loader);
                break;
            case (OnDevice { Device: var device, Phase: DeviceWorkPhase.Processing or DeviceWorkPhase.Finished }, _):
                source = WorkAcceptor.Device(device);
                break;
            case (WorkLocationUnknown or InAgv or OnDevice { Phase: DeviceWorkPhase.NeedsCheck }, _):
                return new HostTransportDecision.Refuse(HostRequestRefusal.WorkNotTransportable);
            default:
                throw new InvalidOperationException($"知らない、ワークの所在か搬送元です（{facts.Work?.Location}、{request.Source}）。");
        }

        if (request.Source is SourceGiven { Place: var stated } && stated != source)
        {
            return new HostTransportDecision.Refuse(HostRequestRefusal.SourceMismatch);
        }

        // ワークの形は、搬送元の設定から決める（装置は出す形、ローダーは入庫する形）
        if (FormLeaving(source, facts) is not { } form || facts.PlaceOf(source) is not { } from)
        {
            return new HostTransportDecision.Refuse(HostRequestRefusal.SourceNotRegistered);
        }

        if (request.Destination == source)
        {
            return new HostTransportDecision.Refuse(HostRequestRefusal.DestinationCannotAccept);
        }

        // 搬送先の受け取る形（ローダーは出庫する形）と合わなければ断る
        if (FormEntering(request.Destination, facts) is not { } accepted || facts.PlaceOf(request.Destination) is not { } to)
        {
            return new HostTransportDecision.Refuse(HostRequestRefusal.DestinationNotRegistered);
        }

        if (accepted != form)
        {
            return new HostTransportDecision.Refuse(HostRequestRefusal.DestinationCannotAccept);
        }

        if (facts.CarrierFor(form) is not WorkCarrierSet { Carrier: var carrier })
        {
            return new HostTransportDecision.Refuse(HostRequestRefusal.CarrierNotDecided);
        }

        return new HostTransportDecision.Carry(new HostTransportPlan(
            register,
            source,
            from,
            to,
            form,
            carrier,
            PriorityOf(request.Priority),
            NeededByOf(request.NeededBy, facts.Now),
            facts.Running ? HostWaitingReason.NotWaiting : HostWaitingReason.OperationStopped));
    }

    /// <summary>そこから出るワークの形（装置は出す形、ローダーは入庫する形）。ワークの設定がなければ null。</summary>
    private static WorkForm? FormLeaving(WorkAcceptor place, HostTransportFacts facts) => place switch
    {
        DeviceAcceptor { SerialNumber: var device } => facts.Devices.TryGetValue(device, out var setting) ? setting.Output : null,
        LoaderAcceptor { SerialNumber: var loader } => facts.Loaders.TryGetValue(loader, out var setting) ? setting.Input : null,
        _ => throw new ArgumentOutOfRangeException(nameof(place), place, "知らない、受け入れる相手です。"),
    };

    /// <summary>そこが受け取るワークの形（装置は受け取る形、ローダーは出庫する形）。ワークの設定がなければ null。</summary>
    private static WorkForm? FormEntering(WorkAcceptor place, HostTransportFacts facts) => place switch
    {
        DeviceAcceptor { SerialNumber: var device } => facts.Devices.TryGetValue(device, out var setting) ? setting.Input : null,
        LoaderAcceptor { SerialNumber: var loader } => facts.Loaders.TryGetValue(loader, out var setting) ? setting.Output : null,
        _ => throw new ArgumentOutOfRangeException(nameof(place), place, "知らない、受け入れる相手です。"),
    };

    /// <summary>このシステムが決める搬送と同じ物差しの優先度（1 が一番先。省いたら順位なし）。</summary>
    private static TransportPriority PriorityOf(WorkPriority priority) => priority switch
    {
        RankedPriority { Order: var rank } => TransportPriority.Rank(rank),
        UnrankedPriority => TransportPriority.Unranked,
        _ => throw new ArgumentOutOfRangeException(nameof(priority), priority, "知らない優先度です。"),
    };

    /// <summary>必要時刻（省いたら、頼みを受けた時刻）。</summary>
    private static DateTimeOffset NeededByOf(HostNeededBy neededBy, DateTimeOffset now) => neededBy switch
    {
        NeededByGiven { Time: var at } => at,
        NeededByNotGiven => now,
        _ => throw new ArgumentOutOfRangeException(nameof(neededBy), neededBy, "知らない必要時刻です。"),
    };
}
