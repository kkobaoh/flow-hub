using FlowHub.Map.Contracts;

namespace FlowHub.Equipment.Contracts;

/// <summary>
/// 装置の種類（どんな加工ができるか）。自由に入れる文字で、前後の空白は落とす。大文字と小文字は区別する。
/// 装置の種類が同じ装置どうしが、「同じ加工ができる装置」（docs/domain/works.md「シリアルナンバー（装置、ステーション、ローダー、AGV）」）。
/// </summary>
public sealed record DeviceKind
{
    private const int PrefixLength = 2;
    private const int DigitCount = 4;

    /// <exception cref="ArgumentException">空か、空白だけのとき。</exception>
    public DeviceKind(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        Value = value.Trim();
    }

    public string Value { get; }

    /// <summary>
    /// 装置を登録するときの、装置の種類の既定の値。決まった形のシリアルナンバーなら、先頭の2文字。
    /// 形が違えば既定の値はなく、装置の種類を必ず入れてもらう。
    /// </summary>
    public static DeviceKindDefault DefaultFor(DeviceSerialNumber device)
    {
        ArgumentNullException.ThrowIfNull(device);
        return HasStandardForm(device.Value) ? new DefaultDeviceKind(new DeviceKind(device.Value[..PrefixLength])) : new NoDefaultDeviceKind();
    }

    /// <summary>決まった形（大文字のアルファベット2文字と数字4桁）のシリアルナンバーか。</summary>
    private static bool HasStandardForm(string serialNumber) =>
        serialNumber.Length == PrefixLength + DigitCount
        && !serialNumber.AsSpan(0, PrefixLength).ContainsAnyExceptInRange('A', 'Z')
        && !serialNumber.AsSpan(PrefixLength).ContainsAnyExceptInRange('0', '9');

    public override string ToString() => Value;
}

/// <summary>装置の種類の既定の値が、あるか、ないか。</summary>
public abstract record DeviceKindDefault
{
    private protected DeviceKindDefault()
    {
    }
}

/// <summary>既定の値がある（シリアルナンバーの先頭の2文字）。</summary>
public sealed record DefaultDeviceKind : DeviceKindDefault
{
    internal DefaultDeviceKind(DeviceKind kind)
    {
        Kind = kind;
    }

    public DeviceKind Kind { get; }
}

/// <summary>既定の値がない（シリアルナンバーの形が違うので、先頭の2文字を読めない）。</summary>
public sealed record NoDefaultDeviceKind : DeviceKindDefault
{
    internal NoDefaultDeviceKind()
    {
    }
}

/// <summary>装置の登録。</summary>
/// <param name="SerialNumber">装置のシリアルナンバー（変えられない）。</param>
/// <param name="TransferPanel">受け渡しパネル。</param>
/// <param name="Kind">装置の種類。</param>
public sealed record DeviceRegistration(DeviceSerialNumber SerialNumber, PanelId TransferPanel, DeviceKind Kind);

/// <summary>受け渡す相手（装置、ステーション）の登録を、加える・変える・消す頼みの結果。</summary>
public enum RegistrationResult
{
    /// <summary>保存した（消したときも、これを返す）。</summary>
    Saved,

    /// <summary>同じシリアルナンバーの相手が、すでにある。</summary>
    AlreadyRegistered,

    /// <summary>変える・消す相手が、登録にない。</summary>
    NotFound,

    /// <summary>受け渡しパネルが、使えるパネルでないか、ほかの装置かステーションが使っている。</summary>
    PanelUnavailable,

    /// <summary>使っている相手（ワークの管理など）がいるので、消せない。</summary>
    InUse,

    /// <summary>装置の種類を変えると、同じ種類でなければならない装置の組（レシピの同じ工程など）で、種類がずれる。</summary>
    KindConflict,

    /// <summary>その相手との搬送がまだ終わっていない（許可を待っている受け渡しがある）ので、受け渡しパネルを変えられない（走っている AGV の行き先が変わらないように）。</summary>
    TransferInProgress,
}

/// <summary>
/// 同じ装置の種類でなければならない装置の組（例：レシピの1つの工程に並んだ装置）。使っている相手（ワークの管理）が、起動のたびと変えるたびに知らせる（DB には残さない）。
/// </summary>
/// <param name="Label">組の名前（例：レシピ R1 の工程2）。断ったわけに出す。</param>
public sealed record DeviceKindGroup(string Label, IReadOnlySet<DeviceSerialNumber> Devices)
{
    public bool Equals(DeviceKindGroup? other) => other is not null && Label == other.Label && Devices.SetEquals(other.Devices);

    public override int GetHashCode() => HashCode.Combine(Label, Devices.Count);
}

/// <summary>
/// 装置を使っている相手の名前（例：ワークの管理）。使っている相手がいるあいだは、装置を消せない。
/// 相手が、起動のたびに自分の設定から付け直す（DB には残さない）。
/// </summary>
public sealed record EquipmentHolder
{
    /// <exception cref="ArgumentException">空か、空白だけのとき。</exception>
    public EquipmentHolder(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Name = name.Trim();
    }

    public string Name { get; }

    public override string ToString() => Name;
}

/// <summary>装置を探した結果。</summary>
public abstract record DeviceLookup
{
    private protected DeviceLookup()
    {
    }

    /// <summary>登録していない（または、装置の登録につないでいない）。</summary>
    public static DeviceLookup Unknown { get; } = new UnknownDevice();
}

/// <summary>登録してある装置。</summary>
public sealed record RegisteredDevice : DeviceLookup
{
    internal RegisteredDevice(DeviceRegistration registration, IReadOnlySet<EquipmentHolder> holders)
    {
        Registration = registration;
        Holders = holders;
    }

    public DeviceRegistration Registration { get; }

    /// <summary>その装置を使っている相手（いなければ空。いれば、消せない）。</summary>
    public IReadOnlySet<EquipmentHolder> Holders { get; }
}

/// <summary>登録していない装置。</summary>
public sealed record UnknownDevice : DeviceLookup
{
    internal UnknownDevice()
    {
    }
}

/// <summary>装置の登録を読む窓口（消耗品の管理とワークの管理が、装置の受け渡しパネルや種類を知るために使う）。</summary>
public interface IDeviceDirectory
{
    /// <summary>登録してある装置（シリアルナンバーの順）。</summary>
    IReadOnlyList<DeviceRegistration> ListDevices();

    DeviceLookup Find(DeviceSerialNumber device);
}

/// <summary>
/// 装置の登録を、動いている間に加える・変える・消す窓口。その装置が使われているか（消耗品がある、搬送がある、など）は、ここでは確かめない。
/// 呼ぶ側（組み立て）が、消耗品の管理やワークの管理に確かめてから呼ぶ。
/// </summary>
public interface IDeviceRegistry : IDeviceDirectory
{
    /// <summary>装置を加える。</summary>
    /// <param name="availablePanels">
    /// 使ってよい受け渡しパネル（公開中のマップの受け渡しパネル。呼ぶ側が渡す）。ほかの装置とステーションが使っているかは、ここで確かめる。
    /// </param>
    Task<RegistrationResult> AddAsync(DeviceRegistration device, IReadOnlySet<PanelId> availablePanels, CancellationToken cancellationToken);

    /// <summary>
    /// 受け渡しパネルと装置の種類を変える。受け渡しパネルは、変えるときだけ確かめる（変えなければ、使えるパネルの一覧になくても、ほかの項目を変えられる）。
    /// </summary>
    Task<RegistrationResult> UpdateAsync(DeviceRegistration device, IReadOnlySet<PanelId> availablePanels, CancellationToken cancellationToken);

    /// <summary>装置を消す。使っている相手がいれば断る（<see cref="RegistrationResult.InUse"/>）。</summary>
    Task<RegistrationResult> RemoveAsync(DeviceSerialNumber device, CancellationToken cancellationToken);

    /// <summary>装置を使っている相手として加わる（登録にない装置は <see cref="RegistrationResult.NotFound"/>）。何度呼んでもよい。</summary>
    Task<RegistrationResult> HoldAsync(DeviceSerialNumber device, EquipmentHolder holder, CancellationToken cancellationToken);

    /// <summary>装置を使っている相手から外れる。何度呼んでもよい（いつも <see cref="RegistrationResult.Saved"/>）。</summary>
    Task<RegistrationResult> ReleaseAsync(DeviceSerialNumber device, EquipmentHolder holder, CancellationToken cancellationToken);

    /// <summary>
    /// その相手の、同じ種類でなければならない装置の組を、まるごと置き換える。装置の種類を変えるとき（<see cref="UpdateAsync"/>）、組の中で種類がずれるなら断る。
    /// </summary>
    Task SetKindGroupsAsync(EquipmentHolder holder, IReadOnlyList<DeviceKindGroup> groups, CancellationToken cancellationToken);

    /// <summary>装置の種類をそう変えたら、種類がずれる組の名前（ずれなければ空）。断ったわけを出すのに使う。</summary>
    IReadOnlyList<string> KindConflicts(DeviceSerialNumber device, DeviceKind kind);
}
