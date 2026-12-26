using System.Text.Json.Nodes;
using Npgsql;

namespace FlowHub.Api.Diagnostics;

/// <summary>
/// 今の設定を、社外に渡せる形にする（docs/domain/system.md「診断の材料の持ち出し」）。FlowHub が読む節だけを出し、秘密は値を出さずに、書いてあるかだけを出す。
/// </summary>
internal static class PublicSettings
{
    public const string Written = "（書いてある）";
    public const string Empty = "（空）";
    public const string Unreadable = "（読めない形）";

    /// <summary>出す節。ほかの節（この機械の環境変数など）は、関わりのないものが混ざるので出さない。</summary>
    private static readonly HashSet<string> Sections = new(StringComparer.OrdinalIgnoreCase)
    {
        "AllowedHosts", "Consumables", "Database", "Dispatching", "External", "HostLink", "Identity", "InitialData", "Kestrel",
        "Logging", "Map", "Notifications", "Simulator", "Station", "System", "Traffic", "Urls",
    };

    /// <summary>名前にこれを含む項目は、秘密とみなす（多めに隠す）。</summary>
    private static readonly string[] SecretNames = ["Password", "Pwd", "Key", "Secret", "Token", "Credential"];

    public static JsonObject Describe(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return DescribeChildren(configuration.GetChildren().Where(section => Sections.Contains(section.Key)));
    }

    private static JsonObject DescribeChildren(IEnumerable<IConfigurationSection> sections)
    {
        var described = new JsonObject();
        foreach (var section in sections)
        {
            var children = section.GetChildren().ToArray();
            described[section.Key] = children.Length > 0 ? DescribeChildren(children) : DescribeValue(section.Key, section.Value);
        }

        return described;
    }

    private static string DescribeValue(string name, string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return Empty;
        }

        if (name.Contains("ConnectionString", StringComparison.OrdinalIgnoreCase))
        {
            return DescribeConnection(value);
        }

        return SecretNames.Any(secret => name.Contains(secret, StringComparison.OrdinalIgnoreCase)) ? Written : WithoutUrlSecrets(value);
    }

    /// <summary>接続文字列は、どこへつなぐかだけを出す（出してよい項目だけを選ぶ）。</summary>
    private static string DescribeConnection(string value)
    {
        try
        {
            var connection = new NpgsqlConnectionStringBuilder(value);
            return $"Host={connection.Host};Port={connection.Port};Database={connection.Database};Username={connection.Username};SSL Mode={connection.SslMode};Password={(string.IsNullOrEmpty(connection.Password) ? Empty : Written)}";
        }
        catch (Exception failure) when (failure is ArgumentException or FormatException or InvalidCastException)
        {
            return Unreadable; // 中身に秘密が混ざっているおそれがあるので、そのままは出さない
        }
    }

    /// <summary>URL に書かれた利用者とパスワード、問い合わせの部分は出さない。</summary>
    private static string WithoutUrlSecrets(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var url) && (url.UserInfo.Length > 0 || url.Query.Length > 0)
            ? $"{url.GetComponents(UriComponents.SchemeAndServer | UriComponents.Path, UriFormat.UriEscaped)}{Written}"
            : value;
}
