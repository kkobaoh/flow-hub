using FlowHub.Equipment.Contracts;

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

/// <summary>ワークの形（docs/domain.md「ワークの種類とサイズ」）。</summary>
public enum WorkForm
{
    /// <summary>フレームに載っている。</summary>
    Framed,

    /// <summary>そのまま（フレームに載せない）。</summary>
    Bare,
}

/// <summary>
/// 装置のワークの設定。これを持つ装置が「ワークを扱う装置」になる（docs/domain.md「装置とのやり取り（ワーク）」）。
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

/// <summary>ワークの設定を、加える・変える・消す頼みの結果。</summary>
public enum WorkSettingChangeResult
{
    /// <summary>保存した（消したときも、これを返す）。</summary>
    Saved,

    /// <summary>同じ名前（装置）のものが、すでにある。</summary>
    AlreadyRegistered,

    /// <summary>変える・消す相手がない。装置のワークの設定では、装置が装置の登録にないときも。</summary>
    NotFound,
}

/// <summary>
/// ワークの設定（サイズ、フレームの種類）の窓口。画面で登録する（docs/domain.md「ワークの種類とサイズ」）。
/// </summary>
public interface IWorkSettings
{
    /// <summary>登録してあるサイズ（名前の順）。</summary>
    IReadOnlyList<WorkSizeId> Sizes();

    /// <summary>登録してあるフレームの種類（名前の順）。</summary>
    IReadOnlyList<FrameTypeId> FrameTypes();

    Task<WorkSettingChangeResult> AddSizeAsync(WorkSizeId size, CancellationToken cancellationToken);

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
}
