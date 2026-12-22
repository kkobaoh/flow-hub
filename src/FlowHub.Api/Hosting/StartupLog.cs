namespace FlowHub.Api.Hosting;

/// <summary>起動のはじめに出すログ。</summary>
internal static partial class StartupLog
{
    [LoggerMessage(Level = LogLevel.Information, Message = "現場ごとの設定のフォルダー：{Place}")]
    public static partial void SettingsPlace(ILogger logger, string place);
}
