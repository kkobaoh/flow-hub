namespace FlowHub.Map.Contracts;

/// <summary>
/// パネルの ID。
/// </summary>
public sealed record PanelId
{
    public PanelId(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        Value = value;
    }

    public string Value { get; }

    public override string ToString() => Value;
}
