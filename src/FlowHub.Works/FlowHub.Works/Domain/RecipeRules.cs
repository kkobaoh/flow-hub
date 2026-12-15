using FlowHub.Equipment.Contracts;
using FlowHub.Works.Contracts;

namespace FlowHub.Works.Domain;

/// <summary>レシピの決まり（副作用のない計算）。docs/domain/works.md「レシピ」。</summary>
internal static class RecipeRules
{
    /// <summary>
    /// 同じ装置の種類でなければならない装置の組：レシピの工程のうち、装置が2台以上並んだもの（名前は「レシピ R1 の工程2」）。
    /// </summary>
    public static IReadOnlyList<DeviceKindGroup> KindGroups(IEnumerable<Recipe> recipes)
    {
        ArgumentNullException.ThrowIfNull(recipes);
        return [.. recipes.SelectMany(r => r.Steps
            .Select((step, i) => (Step: i + 1, Devices: step.Devices.Select(d => d.Device).ToHashSet()))
            .Where(s => s.Devices.Count >= 2)
            .Select(s => new DeviceKindGroup($"レシピ {r.Id} の工程{s.Step}", s.Devices)))];
    }

    /// <summary>
    /// レシピの合わないところを、工程の順に返す（なければ空）。工程ごとに、ワークを扱わない装置、装置の種類のずれ、前の工程との形のつながりの順。
    /// </summary>
    /// <param name="settings">装置のワークの設定（ない装置は、ワークを扱わない）。</param>
    /// <param name="kinds">装置の種類（装置の登録にある装置）。</param>
    public static IReadOnlyList<RecipeProblem> Problems(
        Recipe recipe,
        IReadOnlyDictionary<DeviceSerialNumber, DeviceWorkSetting> settings,
        IReadOnlyDictionary<DeviceSerialNumber, DeviceKind> kinds)
    {
        ArgumentNullException.ThrowIfNull(recipe);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(kinds);

        List<RecipeProblem> problems = [];
        for (var i = 0; i < recipe.Steps.Count; i++)
        {
            var step = i + 1;
            var devices = recipe.Steps[i].Devices.Select(d => d.Device).ToArray();
            problems.AddRange(devices.Where(d => !settings.ContainsKey(d)).Select(d => new DeviceNotHandlingWorks(step, d)));

            var stepKinds = devices.Select(d => kinds.TryGetValue(d, out var kind) ? kind.Value : null).Distinct().ToArray();
            if (stepKinds.Length > 1)
            {
                problems.Add(new DeviceKindsDiffer(step));
            }

            if (i == 0)
            {
                continue;
            }

            // 前の工程のどの装置から、この工程のどの装置へ運んでもよいように、組み合わせをすべて確かめる（ワークの設定のない装置は、上で知らせたので飛ばす）
            foreach (var from in recipe.Steps[i - 1].Devices.Select(d => d.Device))
            {
                foreach (var to in devices)
                {
                    if (settings.TryGetValue(from, out var before) && settings.TryGetValue(to, out var after) && before.Output != after.Input)
                    {
                        problems.Add(new FormsDisconnected(step, from, to));
                    }
                }
            }
        }

        return problems;
    }
}
