using System.Globalization;

namespace FlowHub.LayoutSimulator;

/// <summary>上位の役の決まりのうち、変えて比べるもの。</summary>
internal sealed record HostRoleSettings
{
    /// <param name="reactionDelay">反応の遅れ（知らせを受けてから、頼みを出すまでの時間）。0 以上。</param>
    /// <param name="checksVacancy">
    /// 運ぶ先の装置が空いているかを見てから頼むか（賢い上位）。見ない（素朴な上位）なら、装置にワークがあっても頼む。
    /// </param>
    /// <exception cref="ArgumentOutOfRangeException">反応の遅れが負のとき。</exception>
    public HostRoleSettings(TimeSpan reactionDelay, bool checksVacancy)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(reactionDelay, TimeSpan.Zero);
        ReactionDelay = reactionDelay;
        ChecksVacancy = checksVacancy;
    }

    public TimeSpan ReactionDelay { get; }

    public bool ChecksVacancy { get; }

    /// <summary>報告に出す名前（「賢い上位」「素朴な上位」）。</summary>
    public string KindName => ChecksVacancy ? "賢い上位" : "素朴な上位";
}

/// <summary>搬送元・搬送先（装置かローダー）。</summary>
internal abstract record HostSpot
{
    private HostSpot()
    {
    }

    public sealed record Device(string SerialNumber) : HostSpot;

    public sealed record Loader(string SerialNumber) : HostSpot;
}

/// <summary>上位の役が出す、搬送の頼み1つ。</summary>
/// <param name="Command">コマンド ID（H-000001 からの通し番号）。</param>
internal sealed record HostOrder(string Command, string Work, HostSpot Source, HostSpot Destination);

/// <summary>
/// 上位の役（モードを比べるシミュレーションの中の、上位システム＝MES の代わり）。スタンダードとコネクテッドでは、運ぶ先を上位が決めるので、
/// シミュレーションの中に「搬送を頼む決まり」が要る。2つのモードで、まったく同じ決まりで頼む（比べるため）。副作用はなく、決めた頼みを返すだけ。
/// </summary>
/// <remarks>
/// 決まりは、シミュレーションの前提で、製品の仕様ではない（README「上位の役の決まり」）。
/// <list type="bullet">
/// <item>ワークがローダーに入庫したら、レシピの最初の工程の装置へ運ぶ頼みを出す。</item>
/// <item>装置が「加工が終わった」と知らせたら、次の工程の装置（最後の工程なら、入庫したローダー）へ運ぶ頼みを出す。</item>
/// <item>どの頼みも、知らせを受けてから、反応の遅れがたってから出す。</item>
/// <item>
/// 賢い上位：運ぶ先の装置に、自分が向かわせたワークがなく（運び出されたと知ってから、反応の遅れがたっている）、空いているときだけ頼む。
/// 空いている装置が複数あれば、番号の小さい装置。空いていなければ、頼まずに待つ（待っているワークは、知らせの早い順）。
/// </item>
/// <item>素朴な上位：空いているかを見ずに、すぐ頼む。同じ工程の装置が複数あれば、番号の順に、順番に回す。</item>
/// <item>ローダーへ運ぶ頼み（出庫）は、どちらの上位も待たせない。</item>
/// </list>
/// </remarks>
internal sealed class HostRole
{
    private readonly HostRoleSettings _settings;
    private readonly string[][] _steps;
    private readonly Dictionary<string, Tracked> _works = new(StringComparer.Ordinal);
    private readonly List<Want> _wants = [];

    /// <summary>賢い上位が、ワークを向かわせた装置（運び出されるまで）。</summary>
    private readonly HashSet<string> _occupied = new(StringComparer.Ordinal);

    /// <summary>賢い上位が、空いたと知った装置を、使ってよくなる時刻（運び出されたと知った時刻 ＋ 反応の遅れ）。</summary>
    private readonly Dictionary<string, DateTimeOffset> _freeFrom = new(StringComparer.Ordinal);

    /// <summary>素朴な上位が、工程ごとに、次に回す装置。</summary>
    private readonly int[] _next;
    private long _sequence;
    private int _commands;

    /// <param name="steps">レシピの工程ごとの装置（1つ以上の工程、どの工程も1台以上）。装置は、番号の順に並べ直す。</param>
    /// <exception cref="ArgumentException">工程がないか、装置のない工程があるとき。</exception>
    public HostRole(HostRoleSettings settings, IReadOnlyList<IReadOnlyList<string>> steps)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(steps);
        if (steps.Count == 0 || steps.Any(step => step.Count == 0))
        {
            throw new ArgumentException("上位の役のレシピには、工程を1つ以上、どの工程にも装置を1台以上入れます。", nameof(steps));
        }

        _settings = settings;
        _steps = [.. steps.Select(step => step.Order(StringComparer.Ordinal).ToArray())];
        _next = new int[_steps.Length];
    }

    /// <summary>出した頼みの数。</summary>
    public int Ordered => _commands;

    /// <summary>ワークが、ローダーに入庫した。</summary>
    /// <exception cref="InvalidOperationException">もう知っているワークのとき。</exception>
    public void Entered(DateTimeOffset now, string work, string loader)
    {
        if (!_works.TryAdd(work, new Tracked(loader, new HostSpot.Loader(loader), 0)))
        {
            throw new InvalidOperationException($"上位の役は、ワーク {work} を、もう知っています。");
        }

        AddWant(now, work);
    }

    /// <summary>装置が「加工が終わった」と知らせた。</summary>
    /// <exception cref="InvalidOperationException">知らないワークのとき。</exception>
    public void Finished(DateTimeOffset now, string device, string work)
    {
        var tracked = _works.TryGetValue(work, out var found) ? found : throw new InvalidOperationException($"上位の役は、ワーク {work} を知りません。");
        _works[work] = tracked with { At = new HostSpot.Device(device), Done = tracked.Done + 1 };
        AddWant(now, work);
    }

    /// <summary>AGV が、装置からワークを積み終えた（装置が空いた）。</summary>
    public void PickedUp(DateTimeOffset now, string device)
    {
        _occupied.Remove(device);
        _freeFrom[device] = now + _settings.ReactionDelay;
    }

    /// <summary>今、出す頼み（出したものは、もう返さない）。</summary>
    public IReadOnlyList<HostOrder> Take(DateTimeOffset now)
    {
        var orders = new List<HostOrder>();
        foreach (var want in _wants.Where(w => w.ReadyAt <= now).OrderBy(w => w.ReadyAt).ThenBy(w => w.Sequence).ToArray())
        {
            var tracked = _works[want.Work];
            if (Destination(tracked, now) is not { } destination)
            {
                continue; // 賢い上位：空いている装置がないので、待つ
            }

            _wants.Remove(want);
            if (tracked.Done >= _steps.Length)
            {
                _works.Remove(want.Work); // 出庫を頼んだら、もう追わない
            }

            orders.Add(new HostOrder(string.Create(CultureInfo.InvariantCulture, $"H-{++_commands:D6}"), want.Work, tracked.At, destination));
        }

        return orders;
    }

    /// <summary>次に、頼みを出せるようになる時刻（今より先のもの）。なければ null。</summary>
    public DateTimeOffset? NextDue(DateTimeOffset now)
    {
        var due = _wants.Select(w => w.ReadyAt);
        if (_wants.Count > 0)
        {
            due = due.Concat(_freeFrom.Values); // 待っているワークは、装置を使ってよくなる時刻にも、頼める
        }

        return due.Where(at => at > now).Order().Cast<DateTimeOffset?>().FirstOrDefault();
    }

    private void AddWant(DateTimeOffset now, string work) => _wants.Add(new Want(work, now + _settings.ReactionDelay, _sequence++));

    /// <summary>運ぶ先を決める。賢い上位で、空いている装置がなければ null（待つことを、この中だけで表す）。</summary>
    private HostSpot? Destination(Tracked tracked, DateTimeOffset now)
    {
        if (tracked.Done >= _steps.Length)
        {
            return new HostSpot.Loader(tracked.EntryLoader);
        }

        var candidates = _steps[tracked.Done];
        if (!_settings.ChecksVacancy)
        {
            return new HostSpot.Device(candidates[_next[tracked.Done]++ % candidates.Length]);
        }

        var free = candidates.FirstOrDefault(device => !_occupied.Contains(device) && _freeFrom.GetValueOrDefault(device, DateTimeOffset.MinValue) <= now);
        if (free is null)
        {
            return null;
        }

        _occupied.Add(free);
        return new HostSpot.Device(free);
    }

    /// <param name="EntryLoader">入庫したローダー（出庫で戻す先）。</param>
    /// <param name="At">今いるところ。</param>
    /// <param name="Done">終わった工程の数。</param>
    private sealed record Tracked(string EntryLoader, HostSpot At, int Done);

    private sealed record Want(string Work, DateTimeOffset ReadyAt, long Sequence);
}
