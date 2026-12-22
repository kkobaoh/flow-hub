using System.Globalization;
using FlowHub.Equipment.Contracts;
using FlowHub.Works.Contracts;

namespace FlowHub.LayoutSimulator;

/// <summary>
/// シナリオが、もとの構成と合わない（流してみて初めてわかる誤り。ワークの設定のないローダー、ないレシピなど）。その案を失敗にする。
/// </summary>
internal sealed class ScenarioMismatchException : Exception
{
    public ScenarioMismatchException()
    {
    }

    public ScenarioMismatchException(string message)
        : base(message)
    {
    }

    public ScenarioMismatchException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// ワークの入庫と指定（ローダーと、人の代わり）。ローダーごとに、入庫の間隔がたったら、置ける数に空きがあれば
/// 記録にない通し番号の ID で「入庫した」を知らせ、すぐレシピ・サイズ・優先度を指定する（知らせは、本物のローダーと同じ口で送る）。
/// </summary>
/// <remarks>
/// - 最初の入庫は、流し始めてから間隔が1回たったとき。次の入庫までの間隔は、入庫したときに決める。
/// - 間隔がたっても置ける数に空きがなければ、空くまで待って、空いたらすぐ入庫する（待っている間は、次の間隔を数えない）。
/// - 指定できなかったら（レシピやサイズがない、形が合わない）、シナリオの誤りなので <see cref="ScenarioMismatchException"/> にする（その案は失敗になる）。
/// </remarks>
internal sealed class WorkDemand
{
    private readonly IWorkLedger _ledger;
    private readonly WorkDemandSettings _settings;
    private readonly Random _random;
    private readonly Func<CancellationToken, Task> _afterWork;
    private readonly Dictionary<LoaderSerialNumber, (DateTimeOffset Due, int Capacity)> _loaders = [];
    private int _nextId;

    /// <exception cref="ScenarioMismatchException">入庫するローダーに、ワークの設定がないとき。</exception>
    public WorkDemand(IWorkLedger ledger, IWorkSettings settings, WorkDemandSettings demand, Random random, Func<CancellationToken, Task> afterWork, DateTimeOffset start)
    {
        ArgumentNullException.ThrowIfNull(ledger);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(demand);
        _ledger = ledger;
        _settings = demand;
        _random = random;
        _afterWork = afterWork;

        var configured = settings.Loaders()
            .Where(l => l.Setting is LoaderConfigured)
            .ToDictionary(l => l.Registration.SerialNumber.Value, l => (l.Registration.SerialNumber, ((LoaderConfigured)l.Setting).Setting.Capacity), StringComparer.Ordinal);
        foreach (var name in demand.Loaders ?? [.. configured.Keys.Order(StringComparer.Ordinal)])
        {
            var (loader, capacity) = configured.TryGetValue(name, out var found)
                ? found
                : throw new ScenarioMismatchException($"works.loaders：ワークの設定のあるローダーではありません（{name}）。");
            _loaders[loader] = (start + demand.Entry.Sample(random), capacity);
        }
    }

    /// <summary>入庫したワークの数。</summary>
    public int Entered { get; private set; }

    /// <summary>次に入庫する時刻（今より先のもの）。空きを待っているローダーは、空けば落ち着くまでの間に入庫するので含めない。</summary>
    public DateTimeOffset? NextDue(DateTimeOffset now) =>
        _loaders.Values.Select(l => l.Due).Where(due => due > now).Order().Cast<DateTimeOffset?>().FirstOrDefault();

    /// <summary>入庫の間隔がたったローダーに、置ける数に空きがあれば入庫して指定する。</summary>
    /// <returns>何かしたか。</returns>
    public async Task<bool> StepAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var changed = false;
        foreach (var (loader, (due, capacity)) in _loaders.OrderBy(p => p.Key.Value, StringComparer.Ordinal).ToArray())
        {
            var works = _ledger.Works();
            if (due > now || works.Count(w => w.Location is OnLoader { Loader: var at } && at == loader) >= capacity)
            {
                continue;
            }

            WorkId id;
            do
            {
                id = new WorkId(string.Create(CultureInfo.InvariantCulture, $"W-{++_nextId:D6}"));
            }
            while (works.Any(w => w.Id == id));

            await _ledger.ReportEnteredAsync(loader, ReadWorkId.Of(id), cancellationToken).ConfigureAwait(false);
            await _afterWork(cancellationToken).ConfigureAwait(false);
            var designation = _settings.ChooseDesignation(_random);
            var priority = designation.Priority is { } rank ? WorkPriority.Rank(rank) : WorkPriority.None;
            var result = await _ledger.DesignateAsync(id, new RecipeId(designation.Recipe), new WorkSizeId(designation.Size), priority, cancellationToken).ConfigureAwait(false);
            if (result != DesignationResult.Designated)
            {
                throw new ScenarioMismatchException($"入庫したワーク {id} に、レシピ {designation.Recipe}・サイズ {designation.Size} を指定できませんでした（{result}）。シナリオの works.designations と、もとの構成のレシピ・サイズ・ローダーの形を確かめてください。");
            }

            await _afterWork(cancellationToken).ConfigureAwait(false);
            _loaders[loader] = (now + _settings.Entry.Sample(_random), capacity);
            Entered++;
            changed = true;
        }

        return changed;
    }
}
