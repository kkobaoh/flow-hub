using FlowHub.Equipment.Contracts;

namespace FlowHub.Works.Contracts;

/// <summary>レシピの名前（レシピを、これで見分ける）。前後の空白は落とす。</summary>
public sealed record RecipeId
{
    /// <exception cref="ArgumentException">空か、空白だけのとき。</exception>
    public RecipeId(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        Value = value.Trim();
    }

    public string Value { get; }

    public override string ToString() => Value;
}

/// <summary>デバイスデータ（装置ごとに作る加工条件）の名前。中身は装置が持つ。前後の空白は落とす。</summary>
public sealed record DeviceDataName
{
    /// <exception cref="ArgumentException">空か、空白だけのとき。</exception>
    public DeviceDataName(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        Value = value.Trim();
    }

    public string Value { get; }

    public override string ToString() => Value;
}

/// <summary>工程に指定した装置と、その装置で使うデバイスデータの名前。</summary>
public sealed record RecipeStepDevice(DeviceSerialNumber Device, DeviceDataName Data);

/// <summary>レシピの工程。装置とデバイスデータの名前の組を、1つ以上並べたもの（同じ装置は2回並べない）。</summary>
public sealed class RecipeStep : IEquatable<RecipeStep>
{
    /// <exception cref="ArgumentException">装置がないか、同じ装置が2回あるとき。</exception>
    public RecipeStep(IReadOnlyList<RecipeStepDevice> devices)
    {
        ArgumentNullException.ThrowIfNull(devices);
        if (devices.Count == 0)
        {
            throw new ArgumentException("工程には、装置を1台以上指定してください。", nameof(devices));
        }

        if (devices.Select(d => d.Device).Distinct().Count() != devices.Count)
        {
            throw new ArgumentException("1つの工程に、同じ装置を2回は並べられません。", nameof(devices));
        }

        Devices = [.. devices];
    }

    public IReadOnlyList<RecipeStepDevice> Devices { get; }

    public bool Equals(RecipeStep? other) => other is not null && Devices.SequenceEqual(other.Devices);

    public override bool Equals(object? obj) => Equals(obj as RecipeStep);

    public override int GetHashCode() => Devices.Count;
}

/// <summary>レシピ。ワークをどの装置にどの順番で運び、どのデバイスデータで加工をリクエストするか（docs/domain/works.md「レシピ」）。</summary>
public sealed class Recipe : IEquatable<Recipe>
{
    /// <exception cref="ArgumentException">工程がないとき。</exception>
    public Recipe(RecipeId id, IReadOnlyList<RecipeStep> steps)
    {
        ArgumentNullException.ThrowIfNull(id);
        ArgumentNullException.ThrowIfNull(steps);
        if (steps.Count == 0)
        {
            throw new ArgumentException("レシピには、工程を1つ以上入れてください。", nameof(steps));
        }

        Id = id;
        Steps = [.. steps];
    }

    public RecipeId Id { get; }

    /// <summary>工程（運ぶ順）。</summary>
    public IReadOnlyList<RecipeStep> Steps { get; }

    /// <summary>このレシピで使っている装置か。</summary>
    public bool Uses(DeviceSerialNumber device) => Steps.Any(s => s.Devices.Any(d => d.Device == device));

    public bool Equals(Recipe? other) => other is not null && Id == other.Id && Steps.SequenceEqual(other.Steps);

    public override bool Equals(object? obj) => Equals(obj as Recipe);

    public override int GetHashCode() => Id.GetHashCode();

    public override string ToString() => Id.Value;
}

/// <summary>レシピの合わないところ。工程は 1 から数える。</summary>
public abstract record RecipeProblem(int Step);

/// <summary>その工程の装置が、ワークを扱う装置でない（ワークの設定がない）。</summary>
public sealed record DeviceNotHandlingWorks(int Step, DeviceSerialNumber Device) : RecipeProblem(Step);

/// <summary>その工程の装置の、装置の種類がそろっていない（同じ加工ができる装置どうしでない）。</summary>
public sealed record DeviceKindsDiffer(int Step) : RecipeProblem(Step);

/// <summary>前の工程の装置 <paramref name="From"/> が出す形と、この工程の装置 <paramref name="To"/> が受け取る形が合わない。</summary>
public sealed record FormsDisconnected(int Step, DeviceSerialNumber From, DeviceSerialNumber To) : RecipeProblem(Step);

/// <summary>レシピを加える・変える頼みの結果の種類。</summary>
public enum RecipeChange
{
    Saved,

    /// <summary>同じ名前のレシピが、すでにある。</summary>
    AlreadyRegistered,

    /// <summary>変える相手のレシピがない。</summary>
    NotFound,

    /// <summary>合わないところがある（<see cref="RecipeSaveResult.Problems"/>）。何も変えていない。</summary>
    Invalid,
}

/// <summary>レシピを加える・変える頼みの結果。</summary>
public sealed record RecipeSaveResult(RecipeChange Change, IReadOnlyList<RecipeProblem> Problems)
{
    public static RecipeSaveResult Of(RecipeChange change) => new(change, []);

    public bool Equals(RecipeSaveResult? other) => other is not null && Change == other.Change && Problems.SequenceEqual(other.Problems);

    public override int GetHashCode() => HashCode.Combine(Change, Problems.Count);
}
