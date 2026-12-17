using FlowHub.Equipment.Contracts;
using FlowHub.Works.Contracts;
using FlowHub.Works.Domain;

namespace FlowHub.Works.Application;

/// <summary>レシピ（作る・直す・消す）。合わないところは、ドメインの決まり（<see cref="RecipeRules"/>）で確かめる。</summary>
internal sealed partial class WorkSettingsService
{
    public IReadOnlyList<Recipe> Recipes() => _settings.Recipes;

    public Task<RecipeSaveResult> AddRecipeAsync(Recipe recipe, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(recipe);
        return ChangeRecipeAsync(
            async current =>
            {
                if (current.Recipes.Any(r => r.Id == recipe.Id))
                {
                    return (RecipeSaveResult.Of(RecipeChange.AlreadyRegistered), current);
                }

                if (ProblemsOf(recipe, current) is { Count: > 0 } problems)
                {
                    return (new RecipeSaveResult(RecipeChange.Invalid, problems), current);
                }

                var next = current with { Recipes = [.. current.Recipes, recipe] };
                await WithKindGroupsAsync(current, next, () => repository.SaveRecipeAsync(recipe, cancellationToken), cancellationToken).ConfigureAwait(false);
                return (RecipeSaveResult.Of(RecipeChange.Saved), next);
            },
            cancellationToken);
    }

    public Task<RecipeSaveResult> UpdateRecipeAsync(Recipe recipe, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(recipe);
        return ChangeRecipeAsync(
            async current =>
            {
                if (!current.Recipes.Any(r => r.Id == recipe.Id))
                {
                    return (RecipeSaveResult.Of(RecipeChange.NotFound), current);
                }

                if (ProblemsOf(recipe, current) is { Count: > 0 } problems)
                {
                    return (new RecipeSaveResult(RecipeChange.Invalid, problems), current);
                }

                var next = current with { Recipes = [.. current.Recipes.Where(r => r.Id != recipe.Id), recipe] };
                await WithKindGroupsAsync(current, next, () => repository.SaveRecipeAsync(recipe, cancellationToken), cancellationToken).ConfigureAwait(false);
                return (RecipeSaveResult.Of(RecipeChange.Saved), next);
            },
            cancellationToken);
    }

    /// <summary>レシピを消す（いつでも消せる。加工の途中のワークは、入庫したときに写したレシピで続ける）。</summary>
    public Task<WorkSettingChangeResult> RemoveRecipeAsync(RecipeId recipe, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(recipe);
        return ChangeAsync(
            async current =>
            {
                if (!current.Recipes.Any(r => r.Id == recipe))
                {
                    return (WorkSettingChangeResult.NotFound, current);
                }

                var next = current with { Recipes = [.. current.Recipes.Where(r => r.Id != recipe)] };
                await WithKindGroupsAsync(current, next, () => repository.DeleteRecipeAsync(recipe, cancellationToken), cancellationToken).ConfigureAwait(false);
                return (WorkSettingChangeResult.Saved, next);
            },
            cancellationToken);
    }

    /// <summary>
    /// レシピで同じ工程に並んだ装置の組を、同じ種類でなければならない組として装置の登録（Equipment）に知らせる（ロックの順は、ワークの管理 → Equipment）。
    /// 種類がずれる変え方は、装置の登録が断る（未決事項 #17。2026-12-09 に決定）。
    /// 組を次のレシピのものに置き換えてから、レシピを残す（<paramref name="save"/>）。組を置き換えられなければ、何も残さない。
    /// レシピを残せなければ、組を前のレシピのものに戻してから、失敗を伝える（docs/domain/system.md「状態を変える処理の順番」）。
    /// </summary>
    private async Task WithKindGroupsAsync(WorkSettingsSnapshot current, WorkSettingsSnapshot next, Func<Task> save, CancellationToken cancellationToken)
    {
        await devices.SetKindGroupsAsync(Holder, RecipeRules.KindGroups(next.Recipes), cancellationToken).ConfigureAwait(false);
        try
        {
            await save().ConfigureAwait(false);
        }
        catch
        {
            // 残せなかった：組を前に戻す（戻せなければ、その失敗を伝える。組は起動のたびに置き換えるので、再起動で戻る）
            await devices.SetKindGroupsAsync(Holder, RecipeRules.KindGroups(current.Recipes), CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>レシピの合わないところ（今の装置のワークの設定と、装置の登録の種類で確かめる）。</summary>
    private IReadOnlyList<RecipeProblem> ProblemsOf(Recipe recipe, WorkSettingsSnapshot settings) =>
        RecipeRules.Problems(recipe, settings.Devices.ToDictionary(d => d.Device), KindsOf(recipe));

    /// <summary>レシピで使っている装置の、装置の種類（装置の登録にあるもの）。</summary>
    private Dictionary<DeviceSerialNumber, DeviceKind> KindsOf(Recipe recipe) =>
        recipe.Steps.SelectMany(s => s.Devices).Select(d => d.Device).Distinct()
            .Select(d => devices.Find(d))
            .OfType<RegisteredDevice>()
            .ToDictionary(r => r.Registration.SerialNumber, r => r.Registration.Kind);

    /// <summary>
    /// 装置のワークの設定を変えたら、使っているレシピの形がつながらなくなるか（つながらなくなるなら、変えるのを断る）。
    /// </summary>
    private bool BreaksRecipes(DeviceWorkSetting changed, WorkSettingsSnapshot current)
    {
        var settings = current.Devices.Where(d => d.Device != changed.Device).Append(changed).ToDictionary(d => d.Device);
        return current.Recipes.Where(r => r.Uses(changed.Device)).Any(r => RecipeRules.Problems(r, settings, KindsOf(r)).Count > 0);
    }

    /// <summary>レシピを変える。1つずつ順に行い、保存できたときだけメモリを入れ替える。</summary>
    private async Task<RecipeSaveResult> ChangeRecipeAsync(
        Func<WorkSettingsSnapshot, Task<(RecipeSaveResult Result, WorkSettingsSnapshot Next)>> change,
        CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var (result, next) = await change(_settings).ConfigureAwait(false);
            _settings = next.Sorted();
            return result;
        }
        finally
        {
            _gate.Release();
        }
    }
}
