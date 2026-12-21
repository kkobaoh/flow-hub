using FlowHub.Consumables.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;

namespace FlowHub.Consumables.Domain;

/// <summary>
/// ステーションの、プレートを作るための様子（docs/domain/consumables.md「ステーション」「プレート」）。空のプレートの枚数（ステーションの知らせを正とする）、
/// 作れないと応答したステーションを持つ。
/// </summary>
internal sealed class StationPlateStock
{
    /// <summary>ステーションごと、プレートの種類ごとの空のプレートの枚数。</summary>
    private readonly Dictionary<(StationSerialNumber Station, PlateTypeId PlateType), int> _empty = [];

    /// <summary>作れないと応答したステーション（その在庫か空のプレートが増えるまで、頼まない）。</summary>
    private readonly HashSet<StationSerialNumber> _refused = [];

    /// <summary>ステーションごとの、最後に受け入れた空のプレートの知らせの番号（ないステーションは、何番でも受け入れる）。</summary>
    private readonly Dictionary<StationSerialNumber, long> _lastReport = [];

    /// <summary>
    /// その知らせが、古い（または重なった）ものか。最後に受け入れた番号以下なら古い。振り直しの印は、いつでも受け入れる。
    /// </summary>
    public bool IsStale(StationSerialNumber station, EmptyPlatesReportNumber number) => number switch
    {
        EmptyPlatesReportNumber.Sequence { Value: var value } => _lastReport.TryGetValue(station, out var last) && value <= last,
        EmptyPlatesReportNumber.RestartMark => false,
        _ => throw new ArgumentOutOfRangeException(nameof(number), number, "知らない番号の種類です。"),
    };

    /// <summary>受け入れた知らせの番号を覚える。振り直しの印なら、覚えていた番号を忘れる（次は何番でも受け入れる）。</summary>
    private void NoteReport(StationSerialNumber station, EmptyPlatesReportNumber number)
    {
        switch (number)
        {
            case EmptyPlatesReportNumber.Sequence { Value: var value }:
                _lastReport[station] = value;
                break;
            case EmptyPlatesReportNumber.RestartMark:
                _lastReport.Remove(station);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(number), number, "知らない番号の種類です。");
        }
    }

    /// <summary>起動したときに、残してあった番号を戻す。</summary>
    public void RestoreReportNumber(StationSerialNumber station, long last) => _lastReport[station] = last;

    /// <summary>そのステーションの、そのプレートの種類の空のプレートの枚数（知らせがなければ 0）。</summary>
    public int Empty(StationSerialNumber station, PlateTypeId plateType) => _empty.GetValueOrDefault((station, plateType));

    /// <summary>そのステーションの空のプレート（プレートの種類の ID の順）。</summary>
    public IReadOnlyList<PlateTypeCount> EmptyAt(StationSerialNumber station) =>
        [.. _empty.Where(e => e.Key.Station == station).OrderBy(e => e.Key.PlateType.Value, StringComparer.Ordinal).Select(e => new PlateTypeCount(e.Key.PlateType, e.Value))];

    /// <summary>そのプレートの種類の空のプレート（ステーションの ID の順）。</summary>
    public IReadOnlyList<EmptyPlateCount> EmptyOf(PlateTypeId plateType) =>
        [.. _empty.Where(e => e.Key.PlateType == plateType).OrderBy(e => e.Key.Station.Value, StringComparer.Ordinal).Select(e => new EmptyPlateCount(e.Key.Station, e.Value))];

    /// <summary>
    /// ステーションが、空のプレートの枚数を知らせてきた。知らせを正とする。増えたら、そのステーションにまた頼めるようにする。
    /// </summary>
    /// <returns>作れないと応答したステーションに、また頼めるようになったか。</returns>
    /// <exception cref="InvalidOperationException">古い知らせのとき（先に <see cref="IsStale"/> で確かめる）。</exception>
    public bool ReportEmpty(StationSerialNumber station, PlateTypeId plateType, int count, EmptyPlatesReportNumber number)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        if (IsStale(station, number))
        {
            throw new InvalidOperationException($"{station} の空のプレートの知らせ {number} は、古い知らせです。");
        }

        NoteReport(station, number);
        var cleared = false;
        if (count > Empty(station, plateType))
        {
            cleared = _refused.Remove(station);
        }

        _empty[(station, plateType)] = count;
        return cleared;
    }

    /// <summary>起動したときに、残してあった枚数を戻す。</summary>
    public void Restore(StationSerialNumber station, PlateTypeId plateType, int count) => _empty[(station, plateType)] = count;

    /// <summary>プレートの種類を消した。その空のプレートの枚数を消す。</summary>
    public void ForgetPlateType(PlateTypeId plateType)
    {
        foreach (var key in _empty.Keys.Where(k => k.PlateType == plateType).ToArray())
        {
            _empty.Remove(key);
        }
    }

    /// <summary>ステーションを消した。その空のプレートの枚数を消す。</summary>
    public void ForgetStation(StationSerialNumber station)
    {
        _lastReport.Remove(station);
        foreach (var key in _empty.Keys.Where(k => k.Station == station).ToArray())
        {
            _empty.Remove(key);
        }
    }

    /// <summary>ステーションが、作れないと応答した（起動したときに戻すのも同じ）。在庫か空のプレートが増えるまで、頼まない。</summary>
    /// <returns>新しく覚えたか。</returns>
    public bool NoteRefused(StationSerialNumber station) => _refused.Add(station);

    /// <summary>ステーションに消耗品が入庫した。在庫が増えたので、また頼める。</summary>
    /// <returns>作れないと応答したステーションに、また頼めるようになったか。</returns>
    public bool NoteStockArrived(StationSerialNumber station) => _refused.Remove(station);

    public bool IsRefused(StationSerialNumber station) => _refused.Contains(station);
    /// <summary>今の中身の写しを取り、写しに戻す処理を返す（保存に失敗したときに戻すため。2026-12-21）。</summary>
    public Action Snapshot()
    {
        var empty = new Dictionary<(StationSerialNumber Station, PlateTypeId PlateType), int>(_empty, _empty.Comparer);
        var refused = new HashSet<StationSerialNumber>(_refused, _refused.Comparer);
        var lastReport = new Dictionary<StationSerialNumber, long>(_lastReport, _lastReport.Comparer);
        return () =>
        {
            StateCopies.Refill(_empty, empty);
            StateCopies.Refill(_refused, refused);
            StateCopies.Refill(_lastReport, lastReport);
        };
    }

}

/// <summary>
/// 装置のプレートの置き場所の様子（docs/domain/consumables.md「装置のストッカー」）。置いてあるプレート、プレートが要るようになった時刻、
/// 作れないことを知らせた置き場所を持つ。
/// </summary>
internal sealed class PlatePlaceBook
{
    /// <summary>置き場所にあるプレート（プレートの種類）。回収するまで、その置き場所はふさがっている。</summary>
    private readonly Dictionary<(DeviceSerialNumber Device, int Place), PlateTypeId> _placed = [];

    /// <summary>置き場所ごとの、プレートが要るようになった時刻（空いた時刻と、設定した時刻の遅いほう）。</summary>
    private readonly Dictionary<(DeviceSerialNumber Device, int Place), DateTimeOffset> _since = [];

    /// <summary>作れないことを知らせた置き場所（その置き場所のプレートを頼むまで、もう知らせない）。</summary>
    private readonly HashSet<(DeviceSerialNumber Device, int Place)> _shortageNoticed = [];

    /// <summary>搬送を頼めずに待っていることを知らせた置き場所とわけ（待たなくなるまで、もう知らせない）。</summary>
    private readonly HashSet<(DeviceSerialNumber Device, int Place, PlateWaitReason Reason)> _waitNoticed = [];

    /// <summary>その置き場所のプレートの搬送を頼めずに、待っていることを知らせる。</summary>
    /// <returns>まだ知らせていなかったか（知らせるのは、置き場所とわけごとに、待たなくなるまでに1回）。</returns>
    public bool NoteWaiting(DeviceSerialNumber device, int place, PlateWaitReason reason) => _waitNoticed.Add((device, place, reason));

    /// <summary>その置き場所は、もう待っていない（搬送を頼めた、プレートを置いた、頼みを終えた）。また待つことになったら、知らせられるようにする。</summary>
    public void ClearWaiting(DeviceSerialNumber device, int place) => _waitNoticed.RemoveWhere(w => w.Device == device && w.Place == place);

    public bool IsPlaced(DeviceSerialNumber device, int place) => _placed.ContainsKey((device, place));

    /// <summary>その装置に、置いてあるプレートがあるか。</summary>
    public bool HasPlacedAt(DeviceSerialNumber device) => _placed.Keys.Any(k => k.Device == device);

    /// <summary>置き場所にプレートを置いた（起動したときに戻すのも同じ）。</summary>
    public void Place(DeviceSerialNumber device, int place, PlateTypeId plateType)
    {
        _placed[(device, place)] = plateType;
        ClearWaiting(device, place);
    }

    /// <summary>置き場所の設定を決めたか変えた。プレートが要るようになった時刻を、その時刻にする。</summary>
    public void NoteSettingChanged(DeviceSerialNumber device, int place, DateTimeOffset now) => _since[(device, place)] = now;

    /// <summary>置き場所の設定がなくなった。</summary>
    public void NoteSettingRemoved(DeviceSerialNumber device, int place) => _since.Remove((device, place));

    /// <summary>プレートが要るようになった時刻。覚えていなければ、今の時刻。</summary>
    public DateTimeOffset NeededSince(DeviceSerialNumber device, int place, DateTimeOffset now) => _since.GetValueOrDefault((device, place), now);

    /// <summary>その置き場所のプレートを、どのステーションでも作れないことを知らせる。</summary>
    /// <returns>まだ知らせていなかったか（知らせるのは、その置き場所のプレートを頼むまでに1回）。</returns>
    public bool NoteShortage(DeviceSerialNumber device, int place) => _shortageNoticed.Add((device, place));

    /// <summary>その置き場所のプレートを頼んだ。また足りなくなったら、知らせられるようにする。</summary>
    public void NoteRequested(DeviceSerialNumber device, int place) => _shortageNoticed.Remove((device, place));

    // ---- 回収 ----

    /// <summary>回収すると決めたプレート（置き場所ごと）。搬送を頼んだら、その搬送を覚える。</summary>
    private readonly Dictionary<(DeviceSerialNumber Device, int Place), RecoveryMark> _recoveries = [];

    private sealed record RecoveryMark(DateTimeOffset DecidedAt, PlateRecoveryReason Reason, TransportId? Transport);

    /// <summary>
    /// 置き場所のプレートを回収すると決める。プレートがないか、もう決めていれば、何も変えない（回収すると決めた時刻も変えない）。
    /// </summary>
    /// <returns>決めたか。</returns>
    public bool DecideRecovery(DeviceSerialNumber device, int place, DateTimeOffset now, PlateRecoveryReason reason) =>
        IsPlaced(device, place) && _recoveries.TryAdd((device, place), new RecoveryMark(now, reason, Transport: null));

    /// <summary>起動したときに、回収すると決めたことを戻す（搬送は残していないので、まだ頼んでいないものとして）。</summary>
    /// <exception cref="InvalidOperationException">その置き場所にプレートがないとき。</exception>
    public void RestoreRecovery(DeviceSerialNumber device, int place, DateTimeOffset decidedAt, PlateRecoveryReason reason)
    {
        if (!DecideRecovery(device, place, decidedAt, reason))
        {
            throw new InvalidOperationException($"装置 {device} の置き場所 {place} には、回収するプレートがありません。");
        }
    }

    public bool IsRecoveryDecided(DeviceSerialNumber device, int place) => _recoveries.ContainsKey((device, place));

    /// <summary>置き場所のプレートの回収の様子。</summary>
    /// <param name="waitingForProcessing">加工部に取り込んでいるものが戻るのを待っているか（回収すると決めて、まだ頼んでいないときに使う）。</param>
    public PlateRecoveryStatus RecoveryStatusOf(DeviceSerialNumber device, int place, bool waitingForProcessing) =>
        !_recoveries.TryGetValue((device, place), out var mark) ? PlateRecoveryStatus.None
        : mark.Transport is { } transport ? new PlateRecoveryRequested(mark.Reason, transport)
        : new PlateRecoveryDecided(mark.Reason, waitingForProcessing);

    /// <summary>回収すると決めて、まだ搬送を頼んでいないプレート（装置の ID と置き場所の番号の順）。</summary>
    public IReadOnlyList<(DeviceSerialNumber Device, int Place, DateTimeOffset DecidedAt, PlateRecoveryReason Reason)> RecoveriesToRequest() =>
        [.. _recoveries
            .Where(r => r.Value.Transport is null)
            .OrderBy(r => r.Key.Device.Value, StringComparer.Ordinal)
            .ThenBy(r => r.Key.Place)
            .Select(r => (r.Key.Device, r.Key.Place, r.Value.DecidedAt, r.Value.Reason))];

    /// <summary>回収の搬送を頼んだ（回収を決めていなければ、何もしない）。</summary>
    public void NoteRecoveryRequested(DeviceSerialNumber device, int place, TransportId transport)
    {
        if (_recoveries.TryGetValue((device, place), out var mark))
        {
            _recoveries[(device, place)] = mark with { Transport = transport };
            ClearWaiting(device, place);
        }
    }

    /// <summary>回収の搬送が、積む前に取りやめになった。また頼めるようにする。</summary>
    public void NoteRecoveryCanceled(DeviceSerialNumber device, int place)
    {
        if (_recoveries.TryGetValue((device, place), out var mark))
        {
            _recoveries[(device, place)] = mark with { Transport = null };
        }
    }

    /// <summary>
    /// 置き場所のプレートを、AGV が積んだ。置き場所は空き、プレートが要るようになった時刻は、空いた時刻（今）になる。
    /// </summary>
    /// <returns>プレートがあったか。</returns>
    public bool Lift(DeviceSerialNumber device, int place, DateTimeOffset now)
    {
        if (!_placed.Remove((device, place)))
        {
            return false;
        }

        _recoveries.Remove((device, place));
        _since[(device, place)] = now;
        ClearWaiting(device, place);
        return true;
    }

    /// <summary>
    /// 回収すると決めたことを取り消す（回収の搬送を、装置で積んでいる途中で中断したとき。プレートがどうなったかわからないので、
    /// 置き場所はふさがったままにし、システムからは回収に行かず、装置の指示か人の確認を待つ）。
    /// </summary>
    public void ForgetRecovery(DeviceSerialNumber device, int place) => _recoveries.Remove((device, place));

    /// <summary>置き場所にあるプレートの種類。なければ null。</summary>
    public PlateTypeId? PlacedType(DeviceSerialNumber device, int place) => _placed.GetValueOrDefault((device, place));

    // ---- 確かめてください（docs/domain/system.md「外部とのやり取りと、再起動の決まり」。2026-12-11 に決定） ----

    /// <summary>
    /// 「確かめてください」の置き場所（プレートが所在不明になり、置き場所がどうなっているかわからない）。人が確かめて解くまで、プレートを頼まない
    /// （基本の原則2）。プレートを置いても、回収しても、解けない。
    /// </summary>
    private readonly HashSet<(DeviceSerialNumber Device, int Place)> _needsCheck = [];

    /// <summary>置き場所を「確かめてください」にする（起動したときに戻すのも同じ）。</summary>
    /// <returns>新しくそうしたか（もうそうなっていれば false）。</returns>
    public bool MarkNeedsCheck(DeviceSerialNumber device, int place) => _needsCheck.Add((device, place));

    /// <summary>その置き場所が「確かめてください」か。</summary>
    public bool NeedsCheck(DeviceSerialNumber device, int place) => _needsCheck.Contains((device, place));

    /// <summary>その装置に、「確かめてください」の置き場所があるか。</summary>
    public bool HasNeedsCheckAt(DeviceSerialNumber device) => _needsCheck.Any(k => k.Device == device);

    /// <summary>人が確かめて、「確かめてください」を解いた。待っていることを、また知らせられるようにする。</summary>
    /// <returns>解いたか（「確かめてください」でなければ false）。</returns>
    public bool ResolveCheck(DeviceSerialNumber device, int place)
    {
        if (!_needsCheck.Remove((device, place)))
        {
            return false;
        }

        ClearWaiting(device, place);
        return true;
    }
    /// <summary>今の中身の写しを取り、写しに戻す処理を返す（保存に失敗したときに戻すため。2026-12-21）。</summary>
    public Action Snapshot()
    {
        var placed = new Dictionary<(DeviceSerialNumber Device, int Place), PlateTypeId>(_placed, _placed.Comparer);
        var since = new Dictionary<(DeviceSerialNumber Device, int Place), DateTimeOffset>(_since, _since.Comparer);
        var shortageNoticed = new HashSet<(DeviceSerialNumber Device, int Place)>(_shortageNoticed, _shortageNoticed.Comparer);
        var waitNoticed = new HashSet<(DeviceSerialNumber Device, int Place, PlateWaitReason Reason)>(_waitNoticed, _waitNoticed.Comparer);
        var recoveries = new Dictionary<(DeviceSerialNumber Device, int Place), RecoveryMark>(_recoveries, _recoveries.Comparer);
        var needsCheck = new HashSet<(DeviceSerialNumber Device, int Place)>(_needsCheck, _needsCheck.Comparer);
        return () =>
        {
            StateCopies.Refill(_placed, placed);
            StateCopies.Refill(_since, since);
            StateCopies.Refill(_shortageNoticed, shortageNoticed);
            StateCopies.Refill(_waitNoticed, waitNoticed);
            StateCopies.Refill(_recoveries, recoveries);
            StateCopies.Refill(_needsCheck, needsCheck);
        };
    }

}

/// <summary>
/// ステーションでプレートを作れるかの判断（docs/domain/consumables.md「ステーション」「プレート」）。台帳を読むだけで、書き換えない。
/// 頼んでいる途中のプレートのぶんの在庫と空のプレートは、取ってあるものとして数えない。
/// </summary>
internal sealed class PlateMaking(ConsumableLedger ledger, PlateRequestBook requests, StationPlateStock plates)
{
    /// <summary>そのステーションで、そのプレートを作れるか。指名したものがあれば、それがそのステーションにあるときだけ。</summary>
    public bool CanMake(StationSerialNumber station, PlateNeed need)
    {
        ArgumentNullException.ThrowIfNull(need);
        if (FreeEmptyPlates(station, need.PlateType) < 1)
        {
            return false;
        }

        if (need.Designated.Any(id => ledger[id].Location != new AtStation(station)))
        {
            return false;
        }

        return need.Contents.All(c =>
        {
            var designated = need.Designated.Count(id => ledger[id].Variety == c.Variety);
            return AvailableCount(station, c.Variety) >= c.Count - designated;
        });
    }

    /// <summary>そのプレートが、その種類を扱うステーションのどこでも作れないわけ（足りない品種と個数、空のプレートがないステーション）。</summary>
    /// <param name="handling">その種類を扱うステーション（ID の順）。</param>
    public PlateLack LackOf(PlateNeed need, IReadOnlyList<StationSerialNumber> handling)
    {
        ArgumentNullException.ThrowIfNull(need);
        var varieties = need.Contents
            .Select(c => new PlaceCount(c.Variety, c.Count - handling.Sum(station => AvailableCount(station, c.Variety))))
            .Where(c => c.Count > 0)
            .ToArray();
        return new PlateLack(varieties, [.. handling.Where(station => FreeEmptyPlates(station, need.PlateType) < 1)]);
    }

    /// <summary>そのステーションにある、載せる品種のうち一番古いものの入庫した順（なければ、一番あと）。</summary>
    public long OldestArrivalAt(StationSerialNumber station, PlateNeed need)
    {
        ArgumentNullException.ThrowIfNull(need);
        return need.Contents.SelectMany(c => FreeStock(station, c.Variety)).Select(c => ledger.ArrivalOrder(c.Id)).DefaultIfEmpty(long.MaxValue).Min();
    }

    /// <summary>そのステーションの、届けられる（予約も指名もしていない、できたプレートに載せていない）その品種の新品。</summary>
    private ConsumableItem[] FreeStock(StationSerialNumber station, VarietyId variety) =>
        [.. ledger.Items.Where(c => c.Variety == variety && c.Location == new AtStation(station) && ledger.IsFreeStock(c) && !requests.IsOnMadePlate(c.Id))];

    /// <summary>その品種の届けられる新品から、頼んでいてまだできていないプレートに載せるぶんを除いた数。</summary>
    private int AvailableCount(StationSerialNumber station, VarietyId variety) =>
        FreeStock(station, variety).Length - requests.PendingCount(station, variety, id => ledger.Find(id)?.Variety);

    /// <summary>そのステーションの空のプレートのうち、頼んでいてまだできていないプレートに使うぶんを除いた枚数。</summary>
    private int FreeEmptyPlates(StationSerialNumber station, PlateTypeId plateType) => plates.Empty(station, plateType) - requests.PlatesInMaking(station, plateType);
}

/// <summary>
/// プレートの要る置き場所の判断（docs/domain/consumables.md「装置のストッカー」）。構成と台帳を読むだけの、副作用のない計算。
/// </summary>
internal static class PlateNeedFinder
{
    /// <summary>
    /// プレートの要る置き場所（設定の個数の合計が1個以上で、置いてあるプレートも、頼んでいる途中のプレートもなく、「確かめてください」でもない）。
    /// 装置の ID と置き場所の番号の順。
    /// </summary>
    /// <param name="now">プレートが要るようになった時刻を覚えていない置き場所に使う、今の時刻。</param>
    public static IReadOnlyList<PlateNeed> Find(ConsumablesCatalog catalog, ConsumableLedger ledger, PlateRequestBook requests, PlatePlaceBook places, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(ledger);
        ArgumentNullException.ThrowIfNull(requests);
        ArgumentNullException.ThrowIfNull(places);
        var needs = new List<PlateNeed>();
        foreach (var (device, place, placeSetting) in Empty(catalog, requests, places).Where(p => !places.NeedsCheck(p.Device, p.Place)))
        {
            var kind = catalog.VarietyKind(placeSetting.Counts.First(c => c.Value > 0).Key);
            var plate = catalog.KindSettings(kind).Carriage is PlateCarriage carriage ? carriage.Plate : throw new InvalidOperationException($"{kind.Name} はプレート搬送ではありません。");
            var designated = ledger.DesignatedTo(device)
                .Where(c => c.Variety is { } variety && placeSetting.Counts.GetValueOrDefault(variety) > 0)
                .Select(c => c.Id)
                .OrderBy(id => id.Value, StringComparer.Ordinal)
                .ToArray();
            needs.Add(new PlateNeed(device, place, kind, plate, ContentsOf(placeSetting), designated, placeSetting.Priority, places.NeededSince(device, place, now)));
        }

        return needs;
    }

    /// <summary>
    /// 「確かめてください」なので、プレートを頼まずに待っている置き場所（ほかはプレートの要る置き場所と同じ決まり。装置の ID と置き場所の番号の順）。
    /// </summary>
    public static IReadOnlyList<(DeviceSerialNumber Device, int Place)> AwaitingCheck(ConsumablesCatalog catalog, PlateRequestBook requests, PlatePlaceBook places)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(requests);
        ArgumentNullException.ThrowIfNull(places);
        return [.. Empty(catalog, requests, places).Where(p => places.NeedsCheck(p.Device, p.Place)).Select(p => (p.Device, p.Place))];
    }

    /// <summary>設定の個数の合計が1個以上で、置いてあるプレートも、頼んでいる途中のプレートもない置き場所（装置の ID と置き場所の番号の順）。</summary>
    private static IEnumerable<(DeviceSerialNumber Device, int Place, PlatePlaceSetting Setting)> Empty(ConsumablesCatalog catalog, PlateRequestBook requests, PlatePlaceBook places) =>
        from s in catalog.Settings.OrderBy(s => s.Key.Value, StringComparer.Ordinal)
        from p in s.Value.Places.OrderBy(p => p.Key)
        where p.Value.Total > 0 && !places.IsPlaced(s.Key, p.Key) && !requests.HasFor(s.Key, p.Key)
        select (s.Key, p.Key, p.Value);

    /// <summary>
    /// 積んだまま止まったプレートの、届け先にできる置き場所（装置の ID と置き場所の番号の順）。載っている現物の品種ごとの個数が、
    /// 置き場所の設定と同じで、置いてあるプレートも、ほかの頼みもなく、「確かめてください」でもないところ。もとの届け先も、設定が同じままなら入る。
    /// 品種のわからないものが載っていれば、どこにも届けられない。
    /// </summary>
    /// <param name="loaded">プレートに載っている消耗品の品種（わからなければ null）。</param>
    public static IReadOnlyList<PlateDestination> DestinationsFor(
        ConsumablesCatalog catalog, PlateRequestBook requests, PlatePlaceBook places, PlateRequestRecord request, IEnumerable<VarietyId?> loaded, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(requests);
        ArgumentNullException.ThrowIfNull(places);
        ArgumentNullException.ThrowIfNull(request);
        var varieties = loaded.ToArray();
        if (varieties.Length == 0 || varieties.Any(v => v is null))
        {
            return [];
        }

        var actual = varieties.GroupBy(v => v!).OrderBy(g => g.Key.Value, StringComparer.Ordinal).Select(g => new PlaceCount(g.Key, g.Count())).ToArray();
        var destinations = new List<PlateDestination>();
        foreach (var (device, setting) in catalog.Settings.OrderBy(s => s.Key.Value, StringComparer.Ordinal))
        {
            foreach (var (place, placeSetting) in setting.Places.OrderBy(p => p.Key))
            {
                var free = !places.IsPlaced(device, place) && !places.NeedsCheck(device, place) && (requests.For(device, place) is not { } other || other.Id == request.Id);
                if (free && ContentsOf(placeSetting).SequenceEqual(actual))
                {
                    destinations.Add(new PlateDestination(device, place, placeSetting.Priority, places.NeededSince(device, place, now)));
                }
            }
        }

        return destinations;
    }

    /// <summary>頼んだ中身が、今の置き場所の設定のとおりか（設定がなくなっていれば、合わない）。</summary>
    public static bool MatchesSetting(ConsumablesCatalog catalog, PlateRequestRecord request)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(request);
        return catalog.Settings.TryGetValue(request.Device, out var setting)
            && setting.Places.TryGetValue(request.Place, out var place)
            && ContentsOf(place).SequenceEqual(request.Contents);
    }

    /// <summary>置き場所の設定の、載せる品種と個数（1個以上のものを、品種の ID の順）。</summary>
    private static PlaceCount[] ContentsOf(PlatePlaceSetting place) =>
        [.. place.Counts.Where(c => c.Value > 0).OrderBy(c => c.Key.Value, StringComparer.Ordinal).Select(c => new PlaceCount(c.Key, c.Value))];
}
