using FlowHub.Consumables.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.HostLink.Contracts;

namespace FlowHub.HostLink.Domain;

/// <summary>
/// 受けた入れ物の頼み（コマンド ID ごとの覚え。DB に残す。消耗品のスタンダード）。同じコマンド ID の頼みがもう一度届いたら、中身を比べて、前の答えを返す。
/// 進み具合の進め方は、ワークの頼みと同じ（<see cref="HostProgressRules"/>）。待たせることはない（コネクテッドは、消耗品では作っていない）ので、いつも配車へ頼んだ頼み。
/// </summary>
/// <param name="Request">受けた頼みの中身。</param>
/// <param name="Source">搬送元（頼みを受けたときの所在から決めたもの）。</param>
/// <param name="Transport">配車に頼んだ搬送。</param>
/// <param name="Answer">返した答え。</param>
/// <param name="AcceptedAt">受けた時刻。</param>
internal sealed record HostContainerCommand(HostContainerTransportRequest Request, ContainerPlace Source, TransportId Transport, HostRequestAccepted Answer, DateTimeOffset AcceptedAt)
{
    /// <summary>進み具合（最後に報告したもの）。</summary>
    public HostTransportProgress Progress { get; init; } = HostTransportProgress.Accepted;

    /// <summary>待っているわけ（進み具合が「待っている」のときだけ）。</summary>
    public HostWaitingReason Waiting { get; init; } = HostWaitingReason.NotWaiting;

    /// <summary>もう終わったか（終わった、取りやめた。再起動で搬送が残らなかったものも）。終わった頼みは、今ある搬送に数えない。</summary>
    public bool Ended { get; init; }

    /// <summary>進み具合を最後に変えた時刻（受けたときは、受けた時刻）。終わった頼みなら、終わった時刻（覚えを消す期間を、ここから数える）。</summary>
    public DateTimeOffset ProgressAt { get; init; } = AcceptedAt;

    /// <summary>進み具合を進める（決まりは <see cref="HostProgressRules.Advance"/>。変わらなければ、この記録をそのまま返す）。</summary>
    /// <param name="at">知らせを受けた時刻（進み具合を変えたら、<see cref="ProgressAt"/> にする）。</param>
    public HostContainerCommand Advance(HostTransportProgress progress, HostWaitingReason waiting, DateTimeOffset at) =>
        With(HostProgressRules.Advance(new HostProgress(Progress, Waiting, Ended), progress, waiting), at);

    /// <summary>AGV を割り当てた（決まりは <see cref="HostProgressRules.AssignAgv"/>。変わらなければ、この記録をそのまま返す）。</summary>
    public HostContainerCommand AssignAgv(DateTimeOffset at) => With(HostProgressRules.AssignAgv(new HostProgress(Progress, Waiting, Ended)), at);

    private HostContainerCommand With(HostProgress? next, DateTimeOffset at) => next is null ? this : this with { Progress = next.Progress, Waiting = next.Waiting, Ended = next.Ended, ProgressAt = at };
}

/// <summary>入れ物の頼みを判断するのに要る、今の様子（読んだときの写し）。</summary>
/// <param name="Remembered">同じコマンド ID の、前に受けた頼み（なければ null）。</param>
/// <param name="Record">頼まれた ID の入れ物の記録（知らない ID なら null）。</param>
/// <param name="InTransport">その入れ物を運ぶ、まだ終わっていない上位の頼みの搬送があるか。</param>
/// <param name="Setup">入れ物を運ぶために要る、消耗品の構成の写し。</param>
/// <param name="Running">運転状態がスタートか。</param>
/// <param name="Now">頼みを受けた時刻。</param>
internal sealed record HostContainerTransportFacts(HostContainerCommand? Remembered, ContainerRecord? Record, bool InTransport, ContainerSetup Setup, bool Running, DateTimeOffset Now);

/// <summary>受けた入れ物の頼みの運び方。</summary>
/// <param name="RegisterAtSource">知らない ID なので、搬送元にあるものとして、先に記録を作るか。</param>
/// <param name="Carrier">入れ物（プレート）を運ぶキャリアの種類。</param>
/// <param name="Waiting">待っているわけ（運転状態が停止なら、そのこと）。</param>
internal sealed record HostContainerPlan(
    bool RegisterAtSource,
    ContainerPlace Source,
    HostTransferPlace From,
    HostTransferPlace To,
    CarrierTypeId Carrier,
    TransportPriority Priority,
    DateTimeOffset NeededBy,
    HostWaitingReason Waiting);

/// <summary>入れ物の頼みを判断した結果。</summary>
internal abstract record HostContainerDecision
{
    private HostContainerDecision()
    {
    }

    /// <summary>同じコマンド ID で、中身も同じ：2度運ばずに、前の答えを返す。</summary>
    internal sealed record Replay(HostRequestAccepted Answer) : HostContainerDecision;

    /// <summary>断る。</summary>
    internal sealed record Refuse(HostRequestRefusal Reason) : HostContainerDecision;

    /// <summary>受けて運ぶ。</summary>
    internal sealed record Carry(HostContainerPlan Plan) : HostContainerDecision;
}

/// <summary>
/// 上位からの入れ物の搬送の頼みを、受けるか断るかの判断（副作用のない計算。消耗品のスタンダード）。docs/domain/host-link.md「消耗品のスタンダード」。
/// 運ぶために要る分だけを確かめる：種類を知っているか、記録の種類と合うか、搬送元と搬送先が登録にあるか、搬送先がその種類を受けられるか、キャリアの種類を決めてあるか。
/// 入れ物に載っている消耗品は知らない（確かめない）。
/// </summary>
internal static class HostContainerTransportRules
{
    public static HostContainerDecision Decide(HostContainerTransportRequest request, HostContainerTransportFacts facts)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(facts);

        if (facts.Remembered is { } remembered)
        {
            return HostRequestRules.Remembered(remembered.Request, remembered.Answer, request) switch
            {
                HostRequestAccepted previous => new HostContainerDecision.Replay(previous),
                HostRequestRefused { Reason: var reason } => new HostContainerDecision.Refuse(reason),
                var unknown => throw new InvalidOperationException($"知らない答えです（{unknown}）。"),
            };
        }

        if (facts.InTransport)
        {
            return new HostContainerDecision.Refuse(HostRequestRefusal.AlreadyInTransport);
        }

        if (!facts.Setup.Kinds.Contains(request.Kind))
        {
            return new HostContainerDecision.Refuse(HostRequestRefusal.UnknownKind);
        }

        // 搬送元：このシステムが持つ所在から決める。知らない ID は、添えた搬送元にあるものとして記録を作る
        ContainerPlace source;
        var register = false;
        switch (facts.Record?.Location, request.Source)
        {
            case (null, ContainerSourceNotGiven):
                return new HostContainerDecision.Refuse(HostRequestRefusal.UnknownWorkWithoutSource);
            case (null, ContainerSourceGiven { Place: var given }):
                source = given;
                register = true;
                break;
            case (ContainerAt { Place: var at }, _):
                source = at;
                break;
            case (ContainerInAgv or ContainerLost, _):
                return new HostContainerDecision.Refuse(HostRequestRefusal.WorkNotTransportable);
            default:
                throw new InvalidOperationException($"知らない、入れ物の所在か搬送元です（{facts.Record?.Location}、{request.Source}）。");
        }

        if (facts.Record is { Kind: var recorded } && recorded != request.Kind)
        {
            return new HostContainerDecision.Refuse(HostRequestRefusal.KindMismatch);
        }

        if (request.Source is ContainerSourceGiven { Place: var stated } && stated != source)
        {
            return new HostContainerDecision.Refuse(HostRequestRefusal.SourceMismatch);
        }

        if (!facts.Setup.TryFindSite(source, out var from))
        {
            return new HostContainerDecision.Refuse(HostRequestRefusal.SourceNotRegistered);
        }

        if (request.Destination == source)
        {
            return new HostContainerDecision.Refuse(HostRequestRefusal.DestinationCannotAccept);
        }

        if (!facts.Setup.TryFindSite(request.Destination, out var to))
        {
            return new HostContainerDecision.Refuse(HostRequestRefusal.DestinationNotRegistered);
        }

        if (!to.Accepts.Contains(request.Kind))
        {
            return new HostContainerDecision.Refuse(HostRequestRefusal.DestinationCannotAccept);
        }

        if (facts.Setup.Carrier is not PlateCarrierSet { Carrier: var carrier })
        {
            return new HostContainerDecision.Refuse(HostRequestRefusal.CarrierNotDecided);
        }

        return new HostContainerDecision.Carry(new HostContainerPlan(
            register,
            source,
            new HostTransferPlace(from.Panel, source.Endpoint),
            new HostTransferPlace(to.Panel, request.Destination.Endpoint),
            carrier,
            HostRequestRules.PriorityOf(request.Priority),
            HostRequestRules.NeededByOf(request.NeededBy, facts.Now),
            HostRequestRules.WaitingOf(facts.Running)));
    }
}
