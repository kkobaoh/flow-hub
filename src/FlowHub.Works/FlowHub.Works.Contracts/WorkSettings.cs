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

/// <summary>ワークの設定を、加える・消す頼みの結果。</summary>
public enum WorkSettingChangeResult
{
    /// <summary>保存した（消したときも、これを返す）。</summary>
    Saved,

    /// <summary>同じ名前のものが、すでにある。</summary>
    AlreadyRegistered,

    /// <summary>消す相手がない。</summary>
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
}
