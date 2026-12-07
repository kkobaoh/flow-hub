using FlowHub.Map.Contracts;

namespace FlowHub.Equipment.Contracts;

/// <summary>
/// 装置の種類（どんな加工ができるか）。自由に入れる文字で、前後の空白は落とす。大文字と小文字は区別する。
/// 装置の種類が同じ装置どうしが、「同じ加工ができる装置」（docs/domain.md「シリアルナンバー（装置、ステーション、ローダー、AGV）」）。
/// </summary>
public sealed record DeviceKind
{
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
        return device.Serial.Form switch
        {
            StandardSerialForm standard => new DefaultDeviceKind(new DeviceKind(standard.Prefix)),
            NonStandardSerialForm => new NoDefaultDeviceKind(),
            _ => throw new InvalidOperationException($"想定していないシリアルナンバーの形です：{device.Serial.Form}"),
        };
    }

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

/// <summary>装置の登録を、加える・変える・消す頼みの結果。</summary>
public enum DeviceRegistrationResult
{
    /// <summary>保存した（消したときも、これを返す）。</summary>
    Saved,

    /// <summary>同じシリアルナンバーの装置が、すでにある。</summary>
    AlreadyRegistered,

    /// <summary>変える・消す相手の装置がない。</summary>
    NotFound,

    /// <summary>受け渡しパネルが、使えるパネルでないか、ほかの装置が使っている。</summary>
    PanelUnavailable,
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
    internal RegisteredDevice(DeviceRegistration registration)
    {
        Registration = registration;
    }

    public DeviceRegistration Registration { get; }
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
    IReadOnlyList<DeviceRegistration> List();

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
    /// 使ってよい受け渡しパネル（公開中のマップの受け渡しパネルから、ステーションなど、装置のほかの相手が使っているものを除いたもの。呼ぶ側が渡す）。
    /// ほかの装置が使っているかは、ここで確かめる。
    /// </param>
    Task<DeviceRegistrationResult> AddAsync(DeviceRegistration device, IReadOnlySet<PanelId> availablePanels, CancellationToken cancellationToken);

    /// <summary>
    /// 受け渡しパネルと装置の種類を変える。受け渡しパネルは、変えるときだけ確かめる（変えなければ、使えるパネルの一覧になくても、ほかの項目を変えられる）。
    /// </summary>
    Task<DeviceRegistrationResult> UpdateAsync(DeviceRegistration device, IReadOnlySet<PanelId> availablePanels, CancellationToken cancellationToken);

    /// <summary>装置を消す。</summary>
    Task<DeviceRegistrationResult> RemoveAsync(DeviceSerialNumber device, CancellationToken cancellationToken);
}
