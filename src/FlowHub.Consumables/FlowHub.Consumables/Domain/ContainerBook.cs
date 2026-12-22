using FlowHub.Consumables.Contracts;
using FlowHub.Dispatching.Contracts;

namespace FlowHub.Consumables.Domain;

/// <summary>許可を出して、完了を待っている入れ物の受け渡し。</summary>
/// <param name="Container">許可で伝えた入れ物の ID（相手は、この ID で完了を知らせる）。</param>
/// <param name="Partner">受け渡しの相手。</param>
internal sealed record PendingContainerTransfer(TransportId Transport, TransferSide Side, ContainerId Container, ContainerPlace Partner);

/// <summary>受け渡しの完了で決まったこと。</summary>
internal abstract record ContainerTransferOutcome
{
    private ContainerTransferOutcome()
    {
    }

    /// <summary>約束どおりの入れ物が届いた：所在をこう変える。</summary>
    internal sealed record Moved(ContainerId Container, ContainerLocation After) : ContainerTransferOutcome;

    /// <summary>約束と違う入れ物が届いた：約束した入れ物を所在不明にする（推測で直さない。基本の原則2）。</summary>
    internal sealed record Mismatched(ContainerId Expected, ContainerId Reported) : ContainerTransferOutcome;
}

/// <summary>完了を受けた、入れ物の受け渡しの覚え（搬送と向き。同じ完了が重なって届いたら、何もしない）。</summary>
/// <param name="capacity">覚えておく数（1以上）。</param>
internal sealed class CompletedContainerTransfers(int capacity) : RecentKeys<(TransportId Transport, TransferSide Side)>(capacity);

/// <summary>
/// 入れ物の記録（集約。消耗品のスタンダード。docs/domain/host-link.md「消耗品のスタンダード」）。入れ物の ID と種類と所在、
/// 許可を出して完了を待っている受け渡しを持つ。状態の変わり方は、ここで閉じる（I/O はしない。残す・知らせるのは、Application の層）。
/// </summary>
internal sealed class ContainerBook
{
    private readonly Dictionary<ContainerId, ContainerRecord> _records = [];
    private readonly Dictionary<(TransportId Transport, TransferSide Side), PendingContainerTransfer> _pending = [];
    private readonly CompletedContainerTransfers _completed = new(capacity: 1000);

    /// <summary>入れ物の記録（ID の順）。</summary>
    public IReadOnlyList<ContainerRecord> Records => [.. _records.Values.OrderBy(r => r.Id.Value, StringComparer.Ordinal)];

    public ContainerRecord? Find(ContainerId container) => _records.GetValueOrDefault(container);

    /// <summary>
    /// 残してあった記録を戻す（起動のとき）。AGV の中にあった入れ物は、積んだ搬送が残らないので、所在不明にする（基本の原則2）。
    /// </summary>
    /// <returns>所在不明にした入れ物の、前と後の記録（残し直すため）。</returns>
    public IReadOnlyList<(ContainerRecord Before, ContainerRecord After)> Restore(IEnumerable<ContainerRecord> records)
    {
        ArgumentNullException.ThrowIfNull(records);
        List<(ContainerRecord Before, ContainerRecord After)> lost = [];
        foreach (var record in records)
        {
            var restored = record.Location is ContainerInAgv ? record with { Location = new ContainerLost(ContainerLostReason.Restarted) } : record;
            if (!ReferenceEquals(restored, record))
            {
                lost.Add((record, restored));
            }

            _records[record.Id] = restored;
        }

        return lost;
    }

    /// <summary>知らない ID の入れ物を、その場所にあるものとして記録する。</summary>
    /// <returns>作った記録。同じ ID の記録がもうあれば null（記録は変えない）。</returns>
    public ContainerRecord? Register(ContainerId container, PlateTypeId kind, ContainerPlace place, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(container);
        ArgumentNullException.ThrowIfNull(kind);
        ArgumentNullException.ThrowIfNull(place);
        if (_records.ContainsKey(container))
        {
            return null;
        }

        var record = new ContainerRecord(container, kind, new ContainerAt(place), at);
        _records[container] = record;
        return record;
    }

    /// <summary>記録から外す。外した記録（なければ null）。</summary>
    public ContainerRecord? Remove(ContainerId container) => _records.Remove(container, out var removed) ? removed : null;

    /// <summary>所在を変える（記録がなければ例外）。変える前の記録を返す。</summary>
    /// <exception cref="InvalidOperationException">記録にない入れ物のとき。</exception>
    public ContainerRecord Move(ContainerId container, ContainerLocation location)
    {
        var before = _records.GetValueOrDefault(container) ?? throw new InvalidOperationException($"入れ物 {container} は、記録にありません。");
        _records[container] = before with { Location = location };
        return before;
    }

    /// <summary>
    /// 受け渡しの許可を出してよいか（積むときは、入れ物が相手の場所にある。降ろすときは、この搬送の AGV の中にある）。出してよければ null。
    /// </summary>
    public ContainerTransferRefusal? CheckTransfer(ContainerId container, TransportId transport, TransferSide side, ContainerPlace partner) =>
        (_records.GetValueOrDefault(container)?.Location, side) switch
        {
            (null, _) => ContainerTransferRefusal.ContainerNotFound,
            (ContainerAt { Place: var at }, TransferSide.Load) when at == partner => null,
            (ContainerInAgv { LoadedBy: var loadedBy }, TransferSide.Unload) when loadedBy == transport => null,
            (ContainerAt or ContainerInAgv or ContainerLost, TransferSide.Load or TransferSide.Unload) => ContainerTransferRefusal.ContainerNotThere,
            var unknown => throw new InvalidOperationException($"知らない、入れ物の所在か受け渡しの向きです（{unknown}）。"),
        };

    /// <summary>許可を出した受け渡しがもうあるか（同じ搬送の同じ向きに、許可を2回は出さない。基本の原則3）。</summary>
    public bool IsGranted(TransportId transport, TransferSide side) => _pending.ContainsKey((transport, side));

    /// <summary>許可を出した受け渡しを覚える（完了を待つ）。</summary>
    public void Grant(PendingContainerTransfer pending)
    {
        ArgumentNullException.ThrowIfNull(pending);
        _pending[(pending.Transport, pending.Side)] = pending;
    }

    /// <summary>完了をもう受けた受け渡しか（重なって届いた完了）。</summary>
    public bool IsCompleted(TransportId transport, TransferSide side) => _completed.Contains((transport, side));

    /// <summary>許可を出して、完了を待っている受け渡し（なければ null）。</summary>
    public PendingContainerTransfer? PendingOf(TransportId transport, TransferSide side) => _pending.GetValueOrDefault((transport, side));

    /// <summary>
    /// 受け渡しの完了を決める（副作用のない判断）：約束どおりなら、積んだら AGV の中、降ろしたら相手の場所。違えば、約束した入れ物を所在不明にする。
    /// </summary>
    public static ContainerTransferOutcome Decide(PendingContainerTransfer pending, ContainerId reported)
    {
        ArgumentNullException.ThrowIfNull(pending);
        ArgumentNullException.ThrowIfNull(reported);
        if (reported != pending.Container)
        {
            return new ContainerTransferOutcome.Mismatched(pending.Container, reported);
        }

        return pending.Side switch
        {
            TransferSide.Load => new ContainerTransferOutcome.Moved(pending.Container, new ContainerInAgv(pending.Transport)),
            TransferSide.Unload => new ContainerTransferOutcome.Moved(pending.Container, new ContainerAt(pending.Partner)),
            _ => throw new InvalidOperationException($"知らない受け渡しの向きです（{pending.Side}）。"),
        };
    }

    /// <summary>受け渡しの完了を扱い終えた（許可の覚えを消して、完了を覚える）。</summary>
    public void Complete(PendingContainerTransfer pending)
    {
        ArgumentNullException.ThrowIfNull(pending);
        _pending.Remove((pending.Transport, pending.Side));
        _completed.Add((pending.Transport, pending.Side));
    }

    /// <summary>搬送を取りやめた。その搬送の、完了を待っていた受け渡しを外して返す（なければ空）。</summary>
    public IReadOnlyList<PendingContainerTransfer> Abandon(TransportId transport)
    {
        List<PendingContainerTransfer> abandoned = [];
        foreach (var side in new[] { TransferSide.Load, TransferSide.Unload })
        {
            if (_pending.Remove((transport, side), out var pending))
            {
                abandoned.Add(pending);
            }
        }

        return abandoned;
    }
}
