namespace FlowHub.Dispatching.Contracts;

/// <summary>
/// 搬送の ID。頼まれた順に 1 から付ける。
/// </summary>
public sealed record TransportId
{
    /// <param name="value">番号（1 以上）。</param>
    public TransportId(long value)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
        Value = value;
    }

    public long Value { get; }

    public override string ToString() => Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
}
