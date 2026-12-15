using FlowHub.Equipment.Contracts;
using FlowHub.Works.Contracts;

namespace FlowHub.Works.Domain;

/// <summary>入庫したワークへの指定の決まり（副作用のない計算）。docs/domain/works.md「ローダーと入出庫」。</summary>
internal static class WorkDesignations
{
    /// <summary>
    /// レシピの形が、ワークの形とローダーの出庫する形に合うか。合わなければ断るわけ、合えば <see cref="DesignationResult.Designated"/>。
    /// 最初の工程のどの装置も、ワークの形を受け取り、最後の工程のどの装置も、出庫する形で出すこと。
    /// </summary>
    public static DesignationResult FormsFit(WorkForm workForm, WorkForm exitForm, Recipe recipe, IReadOnlyDictionary<DeviceSerialNumber, DeviceWorkSetting> settings)
    {
        ArgumentNullException.ThrowIfNull(recipe);
        ArgumentNullException.ThrowIfNull(settings);
        if (recipe.Steps[0].Devices.Any(d => !settings.TryGetValue(d.Device, out var s) || s.Input != workForm))
        {
            return DesignationResult.InputFormMismatch;
        }

        return recipe.Steps[^1].Devices.Any(d => !settings.TryGetValue(d.Device, out var s) || s.Output != exitForm)
            ? DesignationResult.OutputFormMismatch
            : DesignationResult.Designated;
    }

    /// <summary>仮の ID（決まった頭に、6桁の通し番号）。</summary>
    public static WorkId TemporaryId(int number) => new($"TMP-{number.ToString("D6", System.Globalization.CultureInfo.InvariantCulture)}");

    /// <summary>
    /// 入庫したワークに、レシピ・サイズ・優先度を指定する。断るわけは、ないワーク、もう指定した、上位システムが指定する現場、ないレシピ、ないサイズ、
    /// 入庫のもとがローダーでない、形が合わない（<see cref="FormsFit"/>）の順に確かめる。レシピは写して持ち、待ち始めた時刻は指定した時刻（今）にする。
    /// </summary>
    /// <exception cref="InvalidOperationException">ワークを入庫したローダーの設定がないとき。</exception>
    public static LedgerDecision<DesignationResult> Designate(
        WorkLedgerSnapshot current, WorkId work, RecipeId recipe, WorkSizeId size, WorkPriority priority, WorkSettingsView settings, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(settings);
        if (current.Find(work) is not { } record)
        {
            return LedgerDecision.Unchanged(DesignationResult.WorkNotFound, current);
        }

        if (record.Stage is not AwaitingDesignation)
        {
            return LedgerDecision.Unchanged(DesignationResult.AlreadyDesignated, current);
        }

        // 上位システムが指定する現場では、画面からは指定しない（ぶつからないように。docs/domain/works.md「レシピ」）
        if (settings.Source == DesignationSource.Upstream)
        {
            return LedgerDecision.Unchanged(DesignationResult.DesignatedByUpstream, current);
        }

        if (settings.Recipes.FirstOrDefault(r => r.Id == recipe) is not { } found)
        {
            return LedgerDecision.Unchanged(DesignationResult.RecipeNotFound, current);
        }

        if (!settings.Sizes.Contains(size))
        {
            return LedgerDecision.Unchanged(DesignationResult.SizeNotFound, current);
        }

        // 出庫は、入庫したローダーへ戻す。入庫のもとが装置のワーク（上位が知らせた）は、出庫先が決まっていないので、推測で決めずに断る
        LoaderSerialNumber entryLoader;
        switch (record.EntrySource)
        {
            case EnteredAtLoader { SerialNumber: var loader }:
                entryLoader = loader;
                break;
            case ReportedOnDevice:
                return LedgerDecision.Unchanged(DesignationResult.EntrySourceNotLoader, current);
            default:
                throw new InvalidOperationException($"知らない、入庫のもとです（{record.EntrySource}）。");
        }

        if (!settings.Loaders.TryGetValue(entryLoader, out var loaderSetting))
        {
            throw new InvalidOperationException($"ワーク {work} を入庫したローダー {entryLoader} の設定がありません。");
        }

        var fit = FormsFit(record.Form, loaderSetting.Output, found, settings.Devices);
        if (fit != DesignationResult.Designated)
        {
            return LedgerDecision.Unchanged(fit, current);
        }

        // レシピは写して持つ（Recipe は変えられない型なので、そのまま持てば写しになる）
        var designated = record with { Stage = new WorkDesignated(found, size, priority, 0), WaitingSince = now };
        return Saving(current.Replace(designated).Sorted(), designated, DesignationResult.Designated, $"work:{work}");
    }

    /// <summary>指定が済んだワークの優先度を変える（これから頼む搬送から効く）。</summary>
    public static LedgerDecision<WorkChangeResult> ChangePriority(WorkLedgerSnapshot current, WorkId work, WorkPriority priority)
    {
        ArgumentNullException.ThrowIfNull(current);
        if (current.Find(work) is not { } record)
        {
            return LedgerDecision.Unchanged(WorkChangeResult.NotFound, current);
        }

        if (record.Stage is not WorkDesignated designated)
        {
            return LedgerDecision.Unchanged(WorkChangeResult.NotDesignated, current);
        }

        var changed = record with { Stage = designated with { Priority = priority } };
        return Saving(current.Replace(changed).Sorted(), changed, WorkChangeResult.Saved, $"work:{work}");
    }

    /// <summary>仮の ID を、本当の ID に直す（予約も、新しい ID に付け替える）。</summary>
    public static LedgerDecision<WorkChangeResult> ReplaceTemporaryId(WorkLedgerSnapshot current, WorkId temporary, WorkId actual)
    {
        ArgumentNullException.ThrowIfNull(current);
        if (current.Find(temporary) is not { } record)
        {
            return LedgerDecision.Unchanged(WorkChangeResult.NotFound, current);
        }

        if (record.Origin != WorkIdOrigin.Temporary)
        {
            return LedgerDecision.Unchanged(WorkChangeResult.NotTemporary, current);
        }

        if (current.Works.Any(w => w.Id == actual))
        {
            return LedgerDecision.Unchanged(WorkChangeResult.AlreadyRegistered, current);
        }

        // 直す前の ID も覚える（直す前に伝えた ID で、装置やローダーの知らせが届くため）
        var renamed = record with { Id = actual, Origin = WorkIdOrigin.Read, PreviousIds = record.PreviousIds.Adding(temporary) };
        var next = current.Replace(temporary, renamed) with
        {
            Reservations = [.. current.Reservations.Select(r => r.Work == temporary ? r with { Work = actual } : r)],
        };
        return new LedgerDecision<WorkChangeResult>(WorkChangeResult.Saved, next.Sorted())
        {
            Writes = [new LedgerWrite.RenameWork(temporary, renamed)],
            Notices = [new LedgerNotice.WaitingChanged($"work:{actual}")],
        };
    }

    private static LedgerDecision<TResult> Saving<TResult>(WorkLedgerSnapshot next, WorkRecord saved, TResult result, string correlation) =>
        new(result, next)
        {
            Writes = [new LedgerWrite.SaveWork(saved)],
            Notices = [new LedgerNotice.WaitingChanged(correlation)],
        };
}
