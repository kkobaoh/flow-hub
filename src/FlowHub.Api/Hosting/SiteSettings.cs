using Microsoft.Extensions.Configuration.Json;

namespace FlowHub.Api.Hosting;

/// <summary>現場ごとの設定のフォルダー。</summary>
internal abstract record SiteSettingsPlace
{
    private SiteSettingsPlace()
    {
    }

    /// <summary>引数か環境変数で決めた。なければ、起動を断る。</summary>
    public sealed record Chosen(string Directory) : SiteSettingsPlace;

    /// <summary>決めていないので、既定の場所を使う。まだなければ、読まない。</summary>
    public sealed record Default(string Directory) : SiteSettingsPlace;

    /// <summary>読まない（開発のとき、Windows でないとき）。</summary>
    public sealed record None : SiteSettingsPlace;
}

/// <summary>
/// 現場ごとの設定（<c>appsettings.json</c>）と秘密（<c>secrets.json</c>）を、プログラムとは別のフォルダーから読む
/// （製品化の P6。docs/domain/system.md「Windows サービスと、設定の置き場所」）。
/// </summary>
internal static class SiteSettings
{
    /// <summary>フォルダーを決める起動の引数（次の引数がフォルダー）。</summary>
    public const string Argument = "--settings";

    /// <summary>フォルダーを決める環境変数。引数があれば、引数を使う。</summary>
    public const string EnvironmentVariable = "FLOWHUB_SETTINGS_DIRECTORY";

    /// <summary>読むファイル。あとのものほど優先する。</summary>
    private static readonly string[] Files = ["appsettings.json", "secrets.json"];

    /// <param name="defaultDirectory">既定の場所。使わないなら null。</param>
    /// <exception cref="ArgumentException">引数にフォルダーが書かれていないとき。</exception>
    public static SiteSettingsPlace PlaceOf(string[] args, string? fromEnvironment, string? defaultDirectory)
    {
        ArgumentNullException.ThrowIfNull(args);
        var index = Array.IndexOf(args, Argument);
        if (index >= 0)
        {
            var value = index + 1 < args.Length ? args[index + 1] : string.Empty;
            return string.IsNullOrWhiteSpace(value) || value.StartsWith("--", StringComparison.Ordinal)
                ? throw new ArgumentException($"{Argument} のあとに、設定のフォルダーを書いてください。", nameof(args))
                : new SiteSettingsPlace.Chosen(value);
        }

        return !string.IsNullOrWhiteSpace(fromEnvironment) ? new SiteSettingsPlace.Chosen(fromEnvironment)
            : defaultDirectory is not null ? new SiteSettingsPlace.Default(defaultDirectory)
            : new SiteSettingsPlace.None();
    }

    /// <summary>フォルダーの引数を除いた残り（設定の上書きとして読む引数）。</summary>
    public static string[] WithoutPlace(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        var index = Array.IndexOf(args, Argument);
        return index < 0 ? args : [.. args[..index], .. args[(index + 2)..]];
    }

    /// <summary>
    /// プログラムの設定のすぐあとに足す。環境変数と引数の上書きは、今までどおり、いちばん優先する。
    /// </summary>
    /// <exception cref="InvalidOperationException">決めたフォルダーがないとき（別の設定で動かないように）。</exception>
    public static void AddTo(ConfigurationManager configuration, SiteSettingsPlace place)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        string directory;
        switch (place)
        {
            case SiteSettingsPlace.None:
                return;
            case SiteSettingsPlace.Default { Directory: var usual }:
                if (!Directory.Exists(usual))
                {
                    return;
                }
                directory = usual;
                break;
            case SiteSettingsPlace.Chosen { Directory: var chosen }:
                directory = Directory.Exists(chosen)
                    ? chosen
                    : throw new InvalidOperationException($"設定のフォルダー {chosen} がありません。{Argument} か環境変数 {EnvironmentVariable} を確かめてください。");
                break;
            default:
                throw new InvalidOperationException($"知らない、設定の場所です（{place}）。");
        }

        IList<IConfigurationSource> sources = configuration.Sources;
        var programFile = sources.LastOrDefault(source => source is JsonConfigurationSource);
        var position = programFile is null ? 0 : sources.IndexOf(programFile) + 1;
        foreach (var file in Files)
        {
            var source = new JsonConfigurationSource { Path = Path.GetFullPath(Path.Combine(directory, file)), Optional = true };
            source.ResolveFileProvider();
            sources.Insert(position++, source);
        }
    }

    /// <summary>ログに出す、読んだ場所の説明。</summary>
    public static string Describe(SiteSettingsPlace place) => place switch
    {
        SiteSettingsPlace.Chosen { Directory: var directory } => directory,
        SiteSettingsPlace.Default { Directory: var directory } => Directory.Exists(directory) ? directory : $"なし（既定の {directory} がない）",
        SiteSettingsPlace.None => "なし（プログラムの設定だけ）",
        _ => throw new InvalidOperationException($"知らない、設定の場所です（{place}）。"),
    };
}
