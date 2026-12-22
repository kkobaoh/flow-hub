using System.Globalization;
using FlowHub.Dispatching.Contracts;

namespace FlowHub.LayoutSimulator;

/// <summary>シミュレーションの中の装置とローダーが、システムと上位へ知らせる先。</summary>
internal interface IFloorLinks
{
    /// <summary>受け渡しを終えた（システムの、受け渡しの窓口へ）。</summary>
    Task TransferCompletedAsync(TransportId transport, TransferSide side, string work, CancellationToken cancellationToken);

    /// <summary>装置が「受け入れできる」と知らせる。</summary>
    Task DeviceAcceptingAsync(string device, CancellationToken cancellationToken);

    /// <summary>装置が「加工が終わった」と知らせる。</summary>
    Task ProcessingFinishedAsync(string device, string work, CancellationToken cancellationToken);

    /// <summary>ローダーが「入庫した」と知らせる。</summary>
    Task EnteredAsync(string loader, string work, CancellationToken cancellationToken);

    /// <summary>出庫したワークが、ローダーから取り出された（ローダーの知らせと、上位の「外へ出た」の知らせ）。</summary>
    Task TakenOutAsync(string loader, string work, CancellationToken cancellationToken);
}

/// <summary>シミュレーションの中の装置とローダーの決まり。</summary>
/// <param name="TransferDelay">受け渡しにかかる時間（許可を受けてから、完了を知らせるまで）。</param>
/// <param name="Works">入庫の間隔、加工の時間、取り出すまでの時間（シナリオの works）。</param>
/// <param name="Seed">乱数の種。</param>
/// <param name="DeviceCapacity">装置ごとの、持てる数。</param>
/// <param name="LoaderCapacity">入庫するローダーごとの、置ける数。</param>
internal sealed record FloorSettings(
    TimeSpan TransferDelay, WorkDemandSettings Works, int Seed, IReadOnlyDictionary<string, int> DeviceCapacity, IReadOnlyDictionary<string, int> LoaderCapacity);

/// <summary>
/// モードを比べるシミュレーションの中の、ワークの装置とローダー（現物の動き）。スタンダードでもコネクテッドでも、まったく同じに動き、同じ知らせを出す
/// （スタンダードでは、システムが装置の知らせを捨てる）。上位の役（<see cref="HostRole"/>）も、同じ知らせを聞く。
/// </summary>
/// <remarks>
/// 決まりは、シミュレーションの前提（README「シミュレーションの中の装置とローダーの動き」）。
/// <list type="bullet">
/// <item>受け渡しの許可を受けたら、受け渡しの時間のあとに、完了を知らせる。</item>
/// <item>
/// 装置は、持てる数までしかワークを受け取らない：いっぱいの装置は、降ろす受け渡しを始めず（AGV は、積んだまま受け渡しパネルで待つ）、
/// ワークが運び出されて空いたら、待たせた順に始める。
/// </item>
/// <item>装置は、ワークを降ろし終えたら加工を始め、加工の時間のあとに「加工が終わった」を知らせる。AGV がワークを積み終えたら「受け入れできる」を知らせる。</item>
/// <item>ローダーは、入庫の間隔がたって、置ける数に空きがあれば（入庫して待っているワーク ＋ 出庫して取り出しを待っているワーク）、入庫する。</item>
/// <item>ローダーに出庫したワークは、取り出すまでの時間のあとに、取り出される。</item>
/// </list>
/// 時間（入庫の間隔、加工、取り出し）は、乱数の種と、ローダーごとの入庫の順番・ワークの通し番号と工程の番号だけで決まる。
/// モードや上位の決まりで搬送の順が変わっても、同じワークの同じ工程の加工の時間は変わらない（同じ仕事量で比べるため）。
/// 知らせる時刻は、呼ぶ側が時刻を進めて <see cref="StepAsync"/> を呼んだときにだけ来る（裏のスレッドで待たないので、同じ種なら同じ結果になる）。
/// </remarks>
internal sealed class WorkFloor
{
    private readonly FloorSettings _settings;
    private readonly HostRole _host;
    private readonly ModeMetrics _metrics;
    private readonly Lock _lock = new();
    private readonly List<Granted> _inbox = [];
    private readonly List<Scheduled> _schedule = [];
    private readonly Dictionary<string, Device> _devices = new(StringComparer.Ordinal);
    private readonly SortedDictionary<string, Loader> _loaders = new(StringComparer.Ordinal);
    private readonly Dictionary<string, WorkState> _works = new(StringComparer.Ordinal);
    private IFloorLinks? _links;
    private long _sequence;

    /// <param name="start">流し始めの時刻（最初の入庫は、ここから間隔が1回たったとき）。</param>
    public WorkFloor(FloorSettings settings, HostRole host, ModeMetrics metrics, DateTimeOffset start)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(metrics);
        _settings = settings;
        _host = host;
        _metrics = metrics;
        foreach (var (device, capacity) in settings.DeviceCapacity)
        {
            _devices[device] = new Device(capacity);
        }

        foreach (var (index, (loader, capacity)) in settings.LoaderCapacity.OrderBy(p => p.Key, StringComparer.Ordinal).Index())
        {
            var random = new Random(unchecked(settings.Seed + 1 + index)); // ローダーごとに、入庫の間隔の並びを決める
            _loaders[loader] = new Loader(capacity, random) { Due = start + settings.Works.Entry.Sample(random) };
        }
    }

    /// <summary>入庫したワークの数（ならしの時間も含む）。</summary>
    public int Entered { get; private set; }

    /// <summary>知らせる先をつなぐ（システムを組み立てたあとに決まるので、あとからつなぐ）。</summary>
    public void Connect(IFloorLinks links)
    {
        ArgumentNullException.ThrowIfNull(links);
        _links = links;
    }

    /// <summary>受け渡しの許可を受けた（システムから。ほかのスレッドから呼んでよい。受け渡しは、次の <see cref="StepAsync"/> で始める）。</summary>
    public void Grant(HostSpot partner, TransportId transport, TransferSide side, string work)
    {
        lock (_lock)
        {
            _inbox.Add(new Granted(partner, transport, side, work));
        }
    }

    /// <summary>次に何かが起きる時刻（今より先のもの）。空きを待っているローダーは、空けば落ち着くまでの間に入庫するので含めない。</summary>
    public DateTimeOffset? NextDue(DateTimeOffset now) =>
        _schedule.Select(s => s.Due).Concat(_loaders.Values.Select(l => l.Due)).Where(due => due > now && due != DateTimeOffset.MaxValue).Order().Cast<DateTimeOffset?>().FirstOrDefault();

    /// <summary>届いた許可の受け渡しを始め、時刻が来た知らせを出し、入庫の間隔がたったローダーに入庫する。</summary>
    /// <returns>何かしたか。</returns>
    public async Task<bool> StepAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var links = _links ?? throw new InvalidOperationException("シミュレーションの中の装置とローダーの、知らせる先がつながっていません。");
        var changed = false;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Granted[] grants;
            lock (_lock)
            {
                grants = [.. _inbox];
                _inbox.Clear();
            }

            foreach (var grant in grants)
            {
                Accept(grant, now);
                changed = true;
            }

            if (_schedule.Where(s => s.Due <= now).OrderBy(s => s.Due).ThenBy(s => s.Sequence).FirstOrDefault() is not { } due)
            {
                break;
            }

            _schedule.Remove(due);
            await due.Run(links, now, cancellationToken).ConfigureAwait(false);
            changed = true;
        }

        foreach (var (serial, loader) in _loaders)
        {
            if (loader.Due > now || loader.Waiting.Count + loader.Shipped.Count >= loader.Capacity)
            {
                continue;
            }

            var ordinal = _works.Count + 1;
            var work = string.Create(CultureInfo.InvariantCulture, $"W-{ordinal:D6}");
            _works[work] = new WorkState(ordinal);
            loader.Waiting.Add(work);
            loader.Due = now + _settings.Works.Entry.Sample(loader.Random);
            Entered++;
            await links.EnteredAsync(serial, work, cancellationToken).ConfigureAwait(false);
            _metrics.Entered(work, now);
            _host.Entered(now, work, serial);
            changed = true;
        }

        return changed;
    }

    /// <summary>
    /// そのワークの、その工程（0 から）の加工の時間：装置の決まり（平均 ± 幅）の中で、乱数の種・ワークの通し番号・工程の番号から決める。
    /// </summary>
    public TimeSpan ProcessingTime(string device, int workOrdinal, int step)
    {
        var rule = _settings.Works.ProcessingOverrides.FirstOrDefault(o => o.Device == device) is { } special
            ? new TimeSpread { Minutes = special.Minutes, SpreadMinutes = special.SpreadMinutes }
            : _settings.Works.Processing;
        return rule.Sample(new Random(unchecked((((_settings.Seed * 31) + workOrdinal) * 31) + step)));
    }

    private void Accept(Granted grant, DateTimeOffset now)
    {
        if (grant is { Partner: HostSpot.Device { SerialNumber: var serial }, Side: TransferSide.Unload })
        {
            var device = DeviceOf(serial);
            if (device.Held.Count + device.Incoming >= device.Capacity)
            {
                device.Blocked.Enqueue(grant); // いっぱい：空くまで、降ろす受け渡しを始めない
                return;
            }

            device.Incoming++;
        }

        Schedule(now + _settings.TransferDelay, (links, at, token) => CompleteAsync(grant, links, at, token));
    }

    private async Task CompleteAsync(Granted grant, IFloorLinks links, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await links.TransferCompletedAsync(grant.Transport, grant.Side, grant.Work, cancellationToken).ConfigureAwait(false);
        switch (grant.Partner, grant.Side)
        {
            case (HostSpot.Device { SerialNumber: var serial }, TransferSide.Unload):
            {
                // 降ろし終えた：加工を始める
                var device = DeviceOf(serial);
                device.Incoming--;
                device.Held.Add(grant.Work);
                var work = WorkOf(grant.Work);
                _metrics.Arrived(serial, grant.Work, now);
                Schedule(now + ProcessingTime(serial, work.Ordinal, work.StepsDone), (l, at, token) => FinishAsync(serial, grant.Work, l, at, token));
                break;
            }

            case (HostSpot.Device { SerialNumber: var serial }, TransferSide.Load):
            {
                // 運び出された：次のワークを受け入れられる。待たせていた降ろす受け渡しがあれば、始める
                var device = DeviceOf(serial);
                device.Held.Remove(grant.Work);
                _metrics.PickedUp(serial, grant.Work, now);
                await links.DeviceAcceptingAsync(serial, cancellationToken).ConfigureAwait(false);
                _host.PickedUp(now, serial);
                while (device.Blocked.Count > 0 && device.Held.Count + device.Incoming < device.Capacity)
                {
                    var waiting = device.Blocked.Dequeue();
                    device.Incoming++;
                    Schedule(now + _settings.TransferDelay, (l, at, token) => CompleteAsync(waiting, l, at, token));
                }

                break;
            }

            case (HostSpot.Loader { SerialNumber: var serial }, TransferSide.Load):
                LoaderOf(serial).Waiting.Remove(grant.Work);
                break;

            case (HostSpot.Loader { SerialNumber: var serial }, TransferSide.Unload):
            {
                // 出庫した：人が、あとで取り出す
                var loader = LoaderOf(serial);
                loader.Shipped.Add(grant.Work);
                _metrics.Shipped(grant.Work, now);
                var takeOut = _settings.Works.TakeOut.Sample(new Random(unchecked((((_settings.Seed * 31) + WorkOf(grant.Work).Ordinal) * 31) + 1000)));
                Schedule(now + takeOut, async (l, _, token) =>
                {
                    loader.Shipped.Remove(grant.Work);
                    await l.TakenOutAsync(serial, grant.Work, token).ConfigureAwait(false);
                });
                break;
            }

            default:
                throw new InvalidOperationException($"想定していない受け渡しです（{grant.Partner}、{grant.Side}）。");
        }
    }

    private async Task FinishAsync(string device, string work, IFloorLinks links, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var state = WorkOf(work);
        _works[work] = state with { StepsDone = state.StepsDone + 1 };
        await links.ProcessingFinishedAsync(device, work, cancellationToken).ConfigureAwait(false);
        _metrics.Finished(device, work, now);
        _host.Finished(now, device, work);
    }

    private void Schedule(DateTimeOffset due, Func<IFloorLinks, DateTimeOffset, CancellationToken, Task> run) => _schedule.Add(new Scheduled(due, _sequence++, run));

    private Device DeviceOf(string serial) =>
        _devices.TryGetValue(serial, out var device) ? device : throw new InvalidOperationException($"ワークの設定のない装置への受け渡しです（{serial}）。");

    private Loader LoaderOf(string serial)
    {
        if (!_loaders.TryGetValue(serial, out var loader))
        {
            // 入庫しないローダー（出庫だけ）：置ける数は見ない
            loader = new Loader(int.MaxValue, new Random(_settings.Seed)) { Due = DateTimeOffset.MaxValue };
            _loaders[serial] = loader;
        }

        return loader;
    }

    private WorkState WorkOf(string work) =>
        _works.TryGetValue(work, out var state) ? state : throw new InvalidOperationException($"シミュレーションの中のローダーが入庫していないワークです（{work}）。");

    private sealed record Granted(HostSpot Partner, TransportId Transport, TransferSide Side, string Work);

    private sealed record Scheduled(DateTimeOffset Due, long Sequence, Func<IFloorLinks, DateTimeOffset, CancellationToken, Task> Run);

    /// <param name="Ordinal">入庫した順の通し番号（1 から）。</param>
    /// <param name="StepsDone">加工を終えた工程の数。</param>
    private sealed record WorkState(int Ordinal, int StepsDone = 0);

    private sealed class Device(int capacity)
    {
        public int Capacity => capacity;

        /// <summary>装置の上のワーク。</summary>
        public HashSet<string> Held { get; } = new(StringComparer.Ordinal);

        /// <summary>降ろす受け渡しを始めて、まだ終えていない数。</summary>
        public int Incoming { get; set; }

        /// <summary>いっぱいなので、始めずに待たせている、降ろす受け渡し。</summary>
        public Queue<Granted> Blocked { get; } = new();
    }

    private sealed class Loader(int capacity, Random random)
    {
        public int Capacity => capacity;

        public Random Random => random;

        /// <summary>次に入庫する時刻。</summary>
        public DateTimeOffset Due { get; set; }

        /// <summary>入庫して、運ばれるのを待っているワーク。</summary>
        public HashSet<string> Waiting { get; } = new(StringComparer.Ordinal);

        /// <summary>出庫して、取り出されるのを待っているワーク。</summary>
        public HashSet<string> Shipped { get; } = new(StringComparer.Ordinal);
    }
}
