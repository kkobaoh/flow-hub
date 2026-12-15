using System.Diagnostics.CodeAnalysis;
using FlowHub.Equipment.Contracts;
using FlowHub.HostLink.Contracts;
using FlowHub.Works.Contracts;

namespace FlowHub.HostLink.Domain;

/// <summary>知らせの覚えと、ワークの記録から、装置とローダーの様子（見える化に出す形）を作る（副作用のない計算）。</summary>
internal static class HostEquipmentWatches
{
    /// <param name="devices">ワークの設定のある装置。</param>
    /// <param name="loaders">設定のあるローダー。</param>
    /// <param name="works">ワークの記録（装置の上にあって、「加工が終わった」がまだ来ていないワークを、加工中とする）。</param>
    public static HostEquipmentWatch From(
        HostEquipmentBook book, IReadOnlyList<DeviceSerialNumber> devices, IReadOnlyList<LoaderSerialNumber> loaders, IReadOnlyList<WorkRecord> works)
    {
        ArgumentNullException.ThrowIfNull(book);
        ArgumentNullException.ThrowIfNull(devices);
        ArgumentNullException.ThrowIfNull(loaders);
        ArgumentNullException.ThrowIfNull(works);
        return new HostEquipmentWatch(
            devices.Select(device => new HostDeviceWatch(device, book.TryFind(WorkAcceptor.Device(device), out var heard)
                ? HostDeviceCondition.Heard(
                    heard.Signals,
                    heard.Acceptance is HostAcceptance.Open,
                    works.Where(w => w.Location is OnDevice { Device: var at } && at == device && !heard.Works.Contains(w.Id)).Select(w => w.Id),
                    heard.Works)
                : HostDeviceCondition.NeverHeard)),
            loaders.Select(loader => new HostLoaderWatch(loader, book.TryFind(WorkAcceptor.Loader(loader), out var heard)
                ? HostLoaderCondition.Heard(heard.Acceptance is HostAcceptance.Open, heard.Works)
                : HostLoaderCondition.NeverHeard)));
    }
}

/// <summary>まだ使っていない「受け入れできる」の知らせ（知らせ1回で、ワークを1個。相手ごとに1つまで）。</summary>
internal abstract record HostAcceptance
{
    private HostAcceptance()
    {
    }

    /// <summary>ない（まだ知らせていないか、使い切った）。</summary>
    public static HostAcceptance NotOpen { get; } = new None();

    /// <summary>ある。</summary>
    /// <param name="since">知らせを受けた時刻（重なって届いても変えない）。</param>
    public static HostAcceptance OpenSince(DateTimeOffset since) => new Open(since);

    internal sealed record None : HostAcceptance;

    internal sealed record Open(DateTimeOffset Since) : HostAcceptance;
}

/// <summary>
/// 知らせを受けたことのある相手（装置かローダー）の覚え。ここにない相手は、知らせをまだ一度も受けていない。
/// 受けたことのない種類の知らせを、覚えていることはない（作るときに確かめる）。
/// </summary>
internal sealed record HostHeardEquipment
{
    /// <param name="place">装置かローダー。</param>
    /// <param name="signals">
    /// 受けたことのある知らせの種類。装置では、種類ごとに、待たせるかを決める（送ってくる種類の知らせだけを待つ）。「受けたことがある」を戻す操作はない。
    /// </param>
    /// <param name="acceptance">まだ使っていない「受け入れできる」の知らせ。</param>
    /// <param name="works">
    /// 装置では、「加工が終わった」と知らせてきて、まだ運び出していないワーク。ローダーでは、「入庫した」と知らせてきて、まだ運び出しても取り出されてもいないワーク。知らせの順。
    /// </param>
    /// <exception cref="ArgumentException">受けたことのない種類の知らせを、覚えているとき。</exception>
    public HostHeardEquipment(WorkAcceptor place, HostHeardSignals signals, HostAcceptance acceptance, IReadOnlyList<WorkId> works)
    {
        ArgumentNullException.ThrowIfNull(place);
        ArgumentNullException.ThrowIfNull(acceptance);
        ArgumentNullException.ThrowIfNull(works);
        if (acceptance is HostAcceptance.Open && !signals.IncludesAcceptance())
        {
            throw new ArgumentException("「受け入れできる」を受けたことのない相手が、「受け入れできる」の知らせを持つことはありません。", nameof(acceptance));
        }

        if (works.Count > 0 && !signals.IncludesWork())
        {
            throw new ArgumentException("ワークの知らせを受けたことのない相手が、知らせてきたワークを持つことはありません。", nameof(works));
        }

        Place = place;
        Signals = signals;
        Acceptance = acceptance;
        Works = works;
    }

    public WorkAcceptor Place { get; }

    public HostHeardSignals Signals { get; }

    public HostAcceptance Acceptance { get; }

    public IReadOnlyList<WorkId> Works { get; }
}

/// <summary>覚えを変えた結果。</summary>
/// <param name="Book">変えたあとの覚え。</param>
/// <param name="Result">知らせを受けた結果。</param>
/// <param name="Writes">残すもの（変わった相手の覚え。変わらなければ空）。</param>
internal sealed record HostBookChange(HostEquipmentBook Book, HostSignalResult Result, IReadOnlyList<HostHeardEquipment> Writes);

/// <summary>
/// 装置とローダーの知らせの覚え（ワークのコネクテッド。副作用のない計算。docs/domain/host-link.md「コネクテッドの中身」）。
/// 変えるたびに、新しい覚えを返す（もとの覚えは変わらない）。「受けたことがある」は、相手ごと・知らせの種類ごとに覚える。
/// </summary>
internal sealed class HostEquipmentBook
{
    private readonly Dictionary<WorkAcceptor, HostHeardEquipment> _heard;

    private HostEquipmentBook(Dictionary<WorkAcceptor, HostHeardEquipment> heard)
    {
        _heard = heard;
    }

    /// <summary>どの相手からも、知らせを受けていない。</summary>
    public static HostEquipmentBook Empty { get; } = new([]);

    /// <summary>残してあった覚えから作る。</summary>
    /// <exception cref="ArgumentException">同じ相手の覚えが2つあるとき。</exception>
    public static HostEquipmentBook Of(IEnumerable<HostHeardEquipment> heard)
    {
        ArgumentNullException.ThrowIfNull(heard);
        return new(heard.ToDictionary(h => h.Place));
    }

    /// <summary>知らせを受けたことのある相手。</summary>
    public IReadOnlyCollection<HostHeardEquipment> Heard => _heard.Values;

    /// <summary>その相手から、知らせを受けたことがあるか。あれば、その覚え。</summary>
    public bool TryFind(WorkAcceptor place, [NotNullWhen(true)] out HostHeardEquipment? heard)
    {
        ArgumentNullException.ThrowIfNull(place);
        return _heard.TryGetValue(place, out heard);
    }

    /// <summary>
    /// ワークの知らせを送る相手だということだけを覚える（中身を覚えないワークの知らせを受けたとき：記録ではほかのところにあるワークの「加工が終わった」、
    /// 読めなかった ID の「入庫した」、「取り出された」）。もう覚えてあれば、変えない。
    /// </summary>
    public HostBookChange HearWork(WorkAcceptor place)
    {
        if (!TryFind(place, out var heard))
        {
            return With(new(place, HostHeardSignals.WorkOnly, HostAcceptance.NotOpen, []), HostSignalResult.Recorded);
        }

        return heard.Signals.IncludesWork()
            ? Unchanged(HostSignalResult.AlreadyRecorded)
            : With(new(place, heard.Signals.WithWork(), heard.Acceptance, heard.Works), HostSignalResult.Recorded);
    }

    /// <summary>「受け入れできる」を覚える。まだ使っていない同じ知らせがあれば、1回とみなす（時刻も変えない）。</summary>
    public HostBookChange RecordAccepting(WorkAcceptor place, DateTimeOffset now)
    {
        if (!TryFind(place, out var heard))
        {
            return With(new(place, HostHeardSignals.AcceptanceOnly, HostAcceptance.OpenSince(now), []), HostSignalResult.Recorded);
        }

        return heard.Acceptance switch
        {
            HostAcceptance.Open => Unchanged(HostSignalResult.AlreadyRecorded),
            HostAcceptance.None => With(new(place, heard.Signals.WithAcceptance(), HostAcceptance.OpenSince(now), heard.Works), HostSignalResult.Recorded),
            var other => throw new InvalidOperationException($"知らない、受け入れできるの知らせです（{other}）。"),
        };
    }

    /// <summary>「受け入れできる」の知らせを使い切る（その相手に降ろし終えた）。知らせがなければ、変えない。</summary>
    public HostBookChange UseAcceptance(WorkAcceptor place) =>
        TryFind(place, out var heard) && heard.Acceptance is HostAcceptance.Open
            ? With(new(place, heard.Signals, HostAcceptance.NotOpen, heard.Works), HostSignalResult.Recorded)
            : Unchanged(HostSignalResult.AlreadyRecorded);

    /// <summary>ワークの知らせ（装置の「加工が終わった」、ローダーの「入庫した」）を覚える。重なって届いたら、変えない。</summary>
    public HostBookChange RecordWork(WorkAcceptor place, WorkId work)
    {
        ArgumentNullException.ThrowIfNull(work);
        if (!TryFind(place, out var heard))
        {
            return With(new(place, HostHeardSignals.WorkOnly, HostAcceptance.NotOpen, [work]), HostSignalResult.Recorded);
        }

        return heard.Works.Contains(work)
            ? Unchanged(HostSignalResult.AlreadyRecorded)
            : With(new(place, heard.Signals.WithWork(), heard.Acceptance, [.. heard.Works, work]), HostSignalResult.Recorded);
    }

    /// <summary>
    /// ワークの知らせを忘れる（運び出した、取り出された、記録から外した）。覚えていなければ、変えない。受けたことのある知らせの種類は、変えない。
    /// </summary>
    public HostBookChange ForgetWork(WorkAcceptor place, WorkId work)
    {
        ArgumentNullException.ThrowIfNull(work);
        return TryFind(place, out var heard) && heard.Works.Contains(work)
            ? With(new(place, heard.Signals, heard.Acceptance, [.. heard.Works.Where(w => w != work)]), HostSignalResult.Recorded)
            : Unchanged(HostSignalResult.AlreadyRecorded);
    }

    private HostBookChange Unchanged(HostSignalResult result) => new(this, result, []);

    private HostBookChange With(HostHeardEquipment changed, HostSignalResult result) =>
        new(new HostEquipmentBook(new Dictionary<WorkAcceptor, HostHeardEquipment>(_heard) { [changed.Place] = changed }), result, [changed]);
}
