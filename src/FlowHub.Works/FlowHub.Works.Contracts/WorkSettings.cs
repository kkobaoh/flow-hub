using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.Map.Contracts;

namespace FlowHub.Works.Contracts;

/// <summary>ワークのサイズ（例：12インチ、8インチ）。画面で登録する名前。前後の空白は落とす。</summary>
public sealed record WorkSizeId
{
    /// <exception cref="ArgumentException">空か、空白だけのとき。</exception>
    public WorkSizeId(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        Value = value.Trim();
    }

    public string Value { get; }

    public override string ToString() => Value;
}

/// <summary>フレームの種類。画面で登録する名前。前後の空白は落とす。</summary>
public sealed record FrameTypeId
{
    /// <exception cref="ArgumentException">空か、空白だけのとき。</exception>
    public FrameTypeId(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        Value = value.Trim();
    }

    public string Value { get; }

    public override string ToString() => Value;
}

/// <summary>ワークの形（docs/domain/works.md「ワークの種類とサイズ」）。</summary>
public enum WorkForm
{
    /// <summary>フレームに載っている。</summary>
    Framed,

    /// <summary>そのまま（フレームに載せない）。</summary>
    Bare,
}

/// <summary>
/// 装置のワークの設定。これを持つ装置が「ワークを扱う装置」になる（docs/domain/works.md「装置とのやり取り（ワーク）」）。
/// </summary>
public sealed record DeviceWorkSetting
{
    /// <param name="device">装置のシリアルナンバー。</param>
    /// <param name="input">受け取るワークの形。</param>
    /// <param name="output">出すワークの形。</param>
    /// <param name="capacity">同時に持てるワークの数（1 以上）。装置にあるワークすべてと、届ける途中のワークを数える。</param>
    /// <exception cref="ArgumentOutOfRangeException">形が決めた値でないか、持てる数が 1 未満のとき。</exception>
    public DeviceWorkSetting(DeviceSerialNumber device, WorkForm input, WorkForm output, int capacity)
    {
        ArgumentNullException.ThrowIfNull(device);
        if (!Enum.IsDefined(input))
        {
            throw new ArgumentOutOfRangeException(nameof(input), input, "知らないワークの形です。");
        }

        if (!Enum.IsDefined(output))
        {
            throw new ArgumentOutOfRangeException(nameof(output), output, "知らないワークの形です。");
        }

        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        Device = device;
        Input = input;
        Output = output;
        Capacity = capacity;
    }

    public DeviceSerialNumber Device { get; }

    public WorkForm Input { get; }

    public WorkForm Output { get; }

    public int Capacity { get; }
}

/// <summary>
/// ローダーのワークの設定（入庫する形、出庫する形、置ける数）。ローダーの登録（シリアルナンバー、受け渡しパネル）は Equipment が持つ
/// （docs/domain/works.md「ローダーと入出庫」）。
/// </summary>
public sealed record LoaderWorkSetting
{
    /// <param name="input">入庫する形。</param>
    /// <param name="output">出庫する形。</param>
    /// <param name="capacity">置けるワークの数（1 以上）。</param>
    /// <exception cref="ArgumentOutOfRangeException">形が決めた値でないか、置ける数が 1 未満のとき。</exception>
    public LoaderWorkSetting(WorkForm input, WorkForm output, int capacity)
    {
        if (!Enum.IsDefined(input))
        {
            throw new ArgumentOutOfRangeException(nameof(input), input, "知らないワークの形です。");
        }

        if (!Enum.IsDefined(output))
        {
            throw new ArgumentOutOfRangeException(nameof(output), output, "知らないワークの形です。");
        }

        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        Input = input;
        Output = output;
        Capacity = capacity;
    }

    public WorkForm Input { get; }

    public WorkForm Output { get; }

    public int Capacity { get; }
}

/// <summary>ローダーのワークの設定が、あるか、ないか。</summary>
public abstract record LoaderSettingState
{
    private protected LoaderSettingState()
    {
    }
}

/// <summary>設定がある。</summary>
public sealed record LoaderConfigured : LoaderSettingState
{
    internal LoaderConfigured(LoaderWorkSetting setting)
    {
        Setting = setting;
    }

    public LoaderWorkSetting Setting { get; }
}

/// <summary>登録にはあるが、設定がない（登録を戻せなかったときに残る。設定し直すか消してもらう）。</summary>
public sealed record LoaderNotConfigured : LoaderSettingState
{
    internal LoaderNotConfigured()
    {
    }
}

/// <summary>ローダーの一覧の1行（登録と、ワークの設定）。</summary>
public sealed record LoaderEntry(LoaderRegistration Registration, LoaderSettingState Setting);

/// <summary>ワークの設定の読み方。</summary>
public static class WorkSettingsReading
{
    /// <summary>ワークの設定があるローダーと、その設定（登録にだけあって、設定のないローダーは入れない）。</summary>
    public static IReadOnlyDictionary<LoaderSerialNumber, LoaderWorkSetting> ConfiguredLoaders(this IWorkSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings.Loaders()
            .Where(loader => loader.Setting is LoaderConfigured)
            .ToDictionary(loader => loader.Registration.SerialNumber, loader => ((LoaderConfigured)loader.Setting).Setting);
    }
}

/// <summary>入庫したワークに、レシピ・サイズ・優先度を指定するのはだれか（現場ごとに1つだけ。docs/domain/works.md「レシピ」）。</summary>
public enum DesignationSource
{
    /// <summary>画面で人が指定する。</summary>
    Screen,

    /// <summary>上位システムが指定する（画面では指定しない）。</summary>
    Upstream,
}

/// <summary>その形のワークを運ぶキャリアの種類。決めていなければ、その形のワークは運ばない（基本の原則2）。</summary>
public abstract record WorkCarrier
{
    private protected WorkCarrier()
    {
    }

    /// <summary>まだ決めていない。</summary>
    public static WorkCarrier NotSet { get; } = new WorkCarrierNotSet();

    public static WorkCarrier Of(CarrierTypeId carrier) => new WorkCarrierSet(carrier);
}

/// <summary>まだ決めていない。</summary>
public sealed record WorkCarrierNotSet : WorkCarrier
{
    internal WorkCarrierNotSet()
    {
    }
}

/// <summary>決めてある。</summary>
public sealed record WorkCarrierSet : WorkCarrier
{
    internal WorkCarrierSet(CarrierTypeId carrier)
    {
        ArgumentNullException.ThrowIfNull(carrier);
        Carrier = carrier;
    }

    public CarrierTypeId Carrier { get; }
}

/// <summary>ワークの設定を、加える・変える・消す頼みの結果。</summary>
public enum WorkSettingChangeResult
{
    /// <summary>保存した（消したときも、これを返す）。</summary>
    Saved,

    /// <summary>同じ名前（装置）のものが、すでにある。</summary>
    AlreadyRegistered,

    /// <summary>変える・消す相手がない。装置のワークの設定では、装置が装置の登録にないときも。</summary>
    NotFound,

    /// <summary>受け渡しパネルが、使えるパネルでないか、ほかの装置・ステーション・ローダーが使っている。</summary>
    PanelUnavailable,

    /// <summary>使っているので、外せない・消せない（レシピで使っている装置のワークの設定、ワークが使っているサイズ。形を変えると、レシピの形がつながらなくなるときも）。</summary>
    InUse,

    /// <summary>
    /// そのローダーか装置を使うワーク（いる、戻る予定、行く予定）があるので、消せない・形を変えられない・ワークの設定を外せない
    /// （docs/domain/system.md「ワークを使っているローダーと装置の設定」）。
    /// </summary>
    UsedByWorks,

    /// <summary>そのローダーとの搬送がまだ終わっていない（許可を待っている受け渡しがある）ので、受け渡しパネルを変えられない。</summary>
    TransferInProgress,

    /// <summary>ローダーの種類を入れていないが、シリアルナンバーの形が違うので、先頭の2文字を既定の値にできない（種類を入れてもらう）。</summary>
    KindRequired,
}

/// <summary>
/// ワークの設定（サイズ、フレームの種類、装置のワークの設定、ローダー、レシピ）の窓口。画面で登録する（docs/domain/works.md「ワーク搬送」）。
/// </summary>
public interface IWorkSettings
{
    /// <summary>登録してあるサイズ（名前の順）。</summary>
    IReadOnlyList<WorkSizeId> Sizes();

    /// <summary>登録してあるフレームの種類（名前の順）。</summary>
    IReadOnlyList<FrameTypeId> FrameTypes();

    Task<WorkSettingChangeResult> AddSizeAsync(WorkSizeId size, CancellationToken cancellationToken);

    /// <summary>サイズを消す。ワークが使っているサイズは消せない（<see cref="WorkSettingChangeResult.InUse"/>）。</summary>
    Task<WorkSettingChangeResult> DeleteSizeAsync(WorkSizeId size, CancellationToken cancellationToken);

    Task<WorkSettingChangeResult> AddFrameTypeAsync(FrameTypeId frameType, CancellationToken cancellationToken);

    Task<WorkSettingChangeResult> DeleteFrameTypeAsync(FrameTypeId frameType, CancellationToken cancellationToken);

    /// <summary>装置のワークの設定（装置のシリアルナンバーの順）。</summary>
    IReadOnlyList<DeviceWorkSetting> DeviceSettings();

    /// <summary>装置のワークの設定を決める（その装置が、ワークを扱う装置になる。装置は消せなくなる）。</summary>
    Task<WorkSettingChangeResult> AddDeviceSettingAsync(DeviceWorkSetting setting, CancellationToken cancellationToken);

    Task<WorkSettingChangeResult> UpdateDeviceSettingAsync(DeviceWorkSetting setting, CancellationToken cancellationToken);

    /// <summary>装置のワークの設定を外す（その装置は、ワークを扱わなくなり、消せるようになる）。</summary>
    Task<WorkSettingChangeResult> RemoveDeviceSettingAsync(DeviceSerialNumber device, CancellationToken cancellationToken);

    /// <summary>ローダー（登録にあるもの。シリアルナンバーの順）と、そのワークの設定。</summary>
    IReadOnlyList<LoaderEntry> Loaders();

    /// <summary>ローダーを加える。先に Equipment の登録へ書き、設定を保存できなければ登録を取り消す。</summary>
    /// <param name="availablePanels">使ってよい受け渡しパネル（公開中のマップの受け渡しパネル）。</param>
    Task<WorkSettingChangeResult> AddLoaderAsync(LoaderRegistration loader, LoaderWorkSetting setting, IReadOnlySet<PanelId> availablePanels, CancellationToken cancellationToken);

    /// <summary>
    /// ローダーを、ローダーの種類を入れずに加える（シリアルナンバーの先頭の2文字にする。形が違って読めなければ <see cref="WorkSettingChangeResult.KindRequired"/> で断る）。
    /// </summary>
    Task<WorkSettingChangeResult> AddLoaderAsync(LoaderSerialNumber loader, PanelId transferPanel, LoaderWorkSetting setting, IReadOnlySet<PanelId> availablePanels, CancellationToken cancellationToken);

    /// <summary>ローダーの受け渡しパネルと種類と設定を変える（設定のないローダーには、設定する）。受け渡しパネルは、変えるときだけ確かめる。</summary>
    Task<WorkSettingChangeResult> UpdateLoaderAsync(LoaderRegistration loader, LoaderWorkSetting setting, IReadOnlySet<PanelId> availablePanels, CancellationToken cancellationToken);

    /// <summary>ローダーの受け渡しパネルと設定を変える。ローダーの種類は、今のままにする。</summary>
    Task<WorkSettingChangeResult> UpdateLoaderAsync(LoaderSerialNumber loader, PanelId transferPanel, LoaderWorkSetting setting, IReadOnlySet<PanelId> availablePanels, CancellationToken cancellationToken);

    /// <summary>ローダーを消す。設定を先に消し、そのあと登録から消す。</summary>
    Task<WorkSettingChangeResult> RemoveLoaderAsync(LoaderSerialNumber loader, CancellationToken cancellationToken);

    /// <summary>レシピ（名前の順）。</summary>
    IReadOnlyList<Recipe> Recipes();

    /// <summary>レシピを加える。合わないところがあれば断り、どこが合わないかを返す。</summary>
    Task<RecipeSaveResult> AddRecipeAsync(Recipe recipe, CancellationToken cancellationToken);

    /// <summary>レシピを直す（名前は変えない）。合わないところがあれば断る。</summary>
    Task<RecipeSaveResult> UpdateRecipeAsync(Recipe recipe, CancellationToken cancellationToken);

    /// <summary>レシピを消す（いつでも消せる）。</summary>
    Task<WorkSettingChangeResult> RemoveRecipeAsync(RecipeId recipe, CancellationToken cancellationToken);

    /// <summary>その形のワークを運ぶキャリアの種類（決めていなければ <see cref="WorkCarrier.NotSet"/>）。</summary>
    /// <exception cref="ArgumentOutOfRangeException">形が決めた値でないとき。</exception>
    WorkCarrier CarrierFor(WorkForm form);

    /// <summary>その形のワークを運ぶキャリアの種類を決める（変えるときも）。</summary>
    Task<WorkSettingChangeResult> SetCarrierAsync(WorkForm form, CarrierTypeId carrier, CancellationToken cancellationToken);

    /// <summary>入庫したワークに指定するのはだれか（決めていなければ画面）。</summary>
    DesignationSource DesignationSource();

    /// <summary>入庫したワークに指定するのはだれかを決める。</summary>
    /// <exception cref="ArgumentOutOfRangeException">決めた値でないとき。</exception>
    Task<WorkSettingChangeResult> SetDesignationSourceAsync(DesignationSource source, CancellationToken cancellationToken);
}
