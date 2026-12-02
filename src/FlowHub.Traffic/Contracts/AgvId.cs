namespace FlowHub.Traffic.Contracts;

/// <summary>
/// AGV の ID。
/// </summary>
public sealed record AgvId
{
    public AgvId(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        Value = value;
    }

    public string Value { get; }

    public override string ToString() => Value;
}
