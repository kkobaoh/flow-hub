using FlowHub.Consumables.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;

namespace FlowHub.Consumables.Domain;

/// <summary>頼んだプレートの変わり方（判断の結果）。保存してから <see cref="PlateRequestBook.Commit"/> で台帳に反映する。</summary>
internal abstract record PlateRequestChange
{
    private PlateRequestChange()
    {
    }

    /// <summary>何も変わらない（知らない番号、同じ知らせが2回届いた、取りやめたあと、など）。</summary>
    public static PlateRequestChange None { get; } = new Unchanged();

    /// <summary>何も変わらない。</summary>
    public sealed record Unchanged : PlateRequestChange;

    /// <summary>頼みを足すか、書き換える。</summary>
    public sealed record Saved(PlateRequestRecord Record) : PlateRequestChange;

    /// <summary>頼みを消す（作れないと応答があった、取りやめた、届け終えた、など）。</summary>
    public sealed record Removed(PlateRequestRecord Record) : PlateRequestChange;
}

/// <summary>
/// 頼んだプレートの台帳（docs/domain/consumables.md「ステーション」「プレート」）。頼みの段階の進み方を決める。
/// 変わり方を決めるメソッドは台帳を書き換えず、<see cref="PlateRequestChange"/> を返す。保存が済んでから <see cref="Commit"/> で反映する
/// （保存に失敗したのに、台帳だけ進むことがないように）。
/// </summary>
internal sealed class PlateRequestBook
{
    private readonly Dictionary<PlateRequestId, PlateRequestRecord> _requests = [];
    private long _next = 1;

    /// <summary>頼んでいるプレート（番号の順）。</summary>
    public IReadOnlyList<PlateRequestRecord> All => [.. _requests.Values.OrderBy(r => r.Id.Value)];

    public PlateRequestRecord? Find(PlateRequestId request) => _requests.GetValueOrDefault(request);

    /// <summary>その置き場所に頼んでいるプレート（1つの置き場所に頼めるのは1枚）。</summary>
    public PlateRequestRecord? For(DeviceSerialNumber device, int place) => _requests.Values.FirstOrDefault(r => r.Device == device && r.Place == place);

    public bool HasFor(DeviceSerialNumber device, int place) => For(device, place) is not null;

    /// <summary>そのステーションに頼んでいるプレート（番号の順）。</summary>
    public IReadOnlyList<PlateRequestRecord> At(StationSerialNumber station) => [.. _requests.Values.Where(r => r.Station == station).OrderBy(r => r.Id.Value)];

    /// <summary>作れると応答があったか、できたプレートのうち、まだ搬送を頼んでいないもの（番号の順）。</summary>
    public IReadOnlyList<PlateRequestRecord> ToDeliver() =>
        [.. _requests.Values.Where(r => r.Stage != PlateRequestStage.Requested && r.Delivery is PlateDeliveryNotRequested).OrderBy(r => r.Id.Value)];

    /// <summary>搬送を頼んだもの（番号の順）。</summary>
    public IReadOnlyList<PlateRequestRecord> WithDelivery() =>
        [.. _requests.Values.Where(r => r.Delivery is PlateDeliveryRequested).OrderBy(r => r.Id.Value)];

    /// <summary>その搬送で届けるように頼んだプレート。なければ null。</summary>
    public PlateRequestRecord? DeliveredBy(TransportId transport) =>
        _requests.Values.FirstOrDefault(r => r.Delivery is PlateDeliveryRequested delivery && delivery.Transport == transport);

    /// <summary>そのステーションに頼んでいて、まだできていないプレートに載せるその品種の数（指名したものを除く）。</summary>
    /// <param name="varietyOf">消耗品の品種（登録されていないか、わからなければ null）。</param>
    public int PendingCount(StationSerialNumber station, VarietyId variety, Func<ConsumableId, VarietyId?> varietyOf) =>
        _requests.Values
            .Where(r => r.Station == station && r.Stage != PlateRequestStage.Made)
            .Sum(r => r.Contents.Where(c => c.Variety == variety).Sum(c => c.Count) - r.Designated.Count(id => varietyOf(id) == variety));

    /// <summary>そのステーションに頼んでいて、まだできていない、そのプレートの種類のプレートの枚数（空のプレートを使うぶん）。</summary>
    public int PlatesInMaking(StationSerialNumber station, PlateTypeId plateType) =>
        _requests.Values.Count(r => r.Station == station && r.PlateType == plateType && r.Stage != PlateRequestStage.Made);

    /// <summary>できたプレートに載っている消耗品か。</summary>
    public bool IsOnMadePlate(ConsumableId id) => _requests.Values.Any(r => r.Stage == PlateRequestStage.Made && r.Made.Contains(id));

    /// <summary>プレートを頼む。その置き場所にもう頼んでいれば、頼まない。</summary>
    public PlateRequestChange Open(PlateNeed need, StationSerialNumber station, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(need);
        if (HasFor(need.Device, need.Place))
        {
            return PlateRequestChange.None;
        }

        return new PlateRequestChange.Saved(
            new PlateRequestRecord(
                new PlateRequestId(_next), need.Device, need.Place, station, need.PlateType, need.Contents, need.Designated, now, PlateRequestStage.Requested, [], UnansweredNoticed: false)
            {
                Priority = need.Priority,
                NeededBy = need.NeededBy,
            });
    }

    /// <summary>
    /// ステーションが、作れるかを応答した。作れないなら頼みを消す。
    /// 知らない番号や、もう応答した頼みへの応答は、何も変えない（同じ知らせが2回届いたときや、取りやめたあと）。
    /// </summary>
    public PlateRequestChange Answer(PlateRequestId request, PlateAnswer answer)
    {
        if (!_requests.TryGetValue(request, out var record) || record.Stage != PlateRequestStage.Requested)
        {
            return PlateRequestChange.None;
        }

        return answer switch
        {
            PlateAnswer.CanMake => new PlateRequestChange.Saved(record with { Stage = PlateRequestStage.Accepted }),
            PlateAnswer.CannotMake => new PlateRequestChange.Removed(record),
            _ => throw new ArgumentOutOfRangeException(nameof(answer), answer, "知らない応答です。"),
        };
    }

    /// <summary>
    /// プレートができた（載せた消耗品の ID の知らせがあったか、できる前に積んだ）。応答がなくても、できたものとする。
    /// 知らない番号や、もうできた頼みへの知らせは、何も変えない。
    /// </summary>
    public PlateRequestChange Made(PlateRequestId request, IReadOnlyList<ConsumableId> made)
    {
        ArgumentNullException.ThrowIfNull(made);
        return _requests.TryGetValue(request, out var record) && record.Stage != PlateRequestStage.Made
            ? new PlateRequestChange.Saved(record with { Stage = PlateRequestStage.Made, Made = [.. made] })
            : PlateRequestChange.None;
    }

    /// <summary>応答もできた知らせもないまま、決まった時間がたった。まだ応答を待っていて、知らせていなければ、知らせたことにする。</summary>
    public PlateRequestChange NoteUnanswered(PlateRequestId request) =>
        _requests.TryGetValue(request, out var record) && record.Stage == PlateRequestStage.Requested && !record.UnansweredNoticed
            ? new PlateRequestChange.Saved(record with { UnansweredNoticed = true })
            : PlateRequestChange.None;

    /// <summary>届ける搬送を頼んだ・取りやめたことを書く。頼みがなければ（取りやめたあとなど）、何も変えない。</summary>
    public PlateRequestChange SetDelivery(PlateRequestId request, PlateDelivery delivery) =>
        _requests.TryGetValue(request, out var record)
            ? new PlateRequestChange.Saved(record with { Delivery = delivery })
            : PlateRequestChange.None;

    /// <summary>
    /// 届け先の置き場所を変える（積んだまま止まったプレートや、設定が変わったあとにできたプレートを、同じ設定のほかの置き場所へ届けるとき）。
    /// 搬送の優先度と必要時刻も、新しい置き場所のものにする。頼みがないか、もうその置き場所なら、何も変えない。
    /// </summary>
    /// <exception cref="InvalidOperationException">その置き場所に、ほかのプレートを頼んでいるとき。</exception>
    public PlateRequestChange Redirect(PlateRequestId request, DeviceSerialNumber device, int place, DevicePriority priority, DateTimeOffset neededBy)
    {
        if (!_requests.TryGetValue(request, out var record) || (record.Device == device && record.Place == place))
        {
            return PlateRequestChange.None;
        }

        return HasFor(device, place)
            ? throw new InvalidOperationException($"装置 {device} の置き場所 {place} には、ほかのプレートを頼んでいます。")
            : new PlateRequestChange.Saved(record with { Device = device, Place = place, Priority = priority, NeededBy = neededBy });
    }

    /// <summary>頼みを終える（取りやめた、届け終えた、プレートが所在不明になった、ステーションへ返した）。頼みがなければ、何も変えない。</summary>
    public PlateRequestChange Close(PlateRequestId request) =>
        _requests.TryGetValue(request, out var record) ? new PlateRequestChange.Removed(record) : PlateRequestChange.None;

    /// <summary>決めた変わり方を、台帳に反映する（保存が済んでから呼ぶ）。</summary>
    public void Commit(PlateRequestChange change)
    {
        switch (change)
        {
            case PlateRequestChange.Unchanged:
                break;
            case PlateRequestChange.Saved saved:
                _requests[saved.Record.Id] = saved.Record;
                _next = Math.Max(_next, saved.Record.Id.Value + 1);
                break;
            case PlateRequestChange.Removed removed:
                _requests.Remove(removed.Record.Id);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(change), change, "知らない変わり方です。");
        }
    }

    /// <summary>起動したときに、残してあった頼みを戻す。</summary>
    public void Restore(PlateRequestRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        _requests.Add(record.Id, record);
        _next = Math.Max(_next, record.Id.Value + 1);
    }

    /// <summary>できたプレートの中身（品種ごとの個数）が、頼んだとおりか。品種のわからないものが載っていれば、合わない。</summary>
    public static bool ContentsMatch(PlateRequestRecord record, IEnumerable<VarietyId?> made)
    {
        ArgumentNullException.ThrowIfNull(record);
        var actual = made.GroupBy(v => v?.Value ?? string.Empty).ToDictionary(g => g.Key, g => g.Count());
        var expected = record.Contents.ToDictionary(c => c.Variety.Value, c => c.Count);
        return actual.Count == expected.Count && expected.All(e => actual.GetValueOrDefault(e.Key) == e.Value);
    }
    /// <summary>今の中身の写しを取り、写しに戻す処理を返す（保存に失敗したときに戻すため。2026-12-21）。</summary>
    public Action Snapshot()
    {
        var requests = new Dictionary<PlateRequestId, PlateRequestRecord>(_requests, _requests.Comparer);
        var next = _next;
        return () =>
        {
            StateCopies.Refill(_requests, requests);
            _next = next;
        };
    }

}
