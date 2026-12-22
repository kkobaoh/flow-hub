using Microsoft.Extensions.Configuration;

namespace FlowHub.Api.Observability;

/// <summary>
/// ログのファイルの設定（P3。2026-12-21）。
/// </summary>
/// <param name="Directory">ログのファイルを置くフォルダー。</param>
/// <param name="RetentionDays">残す日数。今日からこの日数より前の日のファイルを消す（ちょうどの日は残す）。</param>
/// <param name="MaxFileSizeBytes">1つのファイルの大きさの上限。超えるなら、同じ日の次のファイルへ移る。</param>
internal sealed record FileLogSettings(string Directory, int RetentionDays, long MaxFileSizeBytes)
{
    /// <summary>残す日数の既定値（2026-12-21 に決定）。</summary>
    public const int DefaultRetentionDays = 90;

    /// <summary>1つのファイルの大きさの上限の既定値（推奨で決定。2026-12-21。覆せます）。</summary>
    public const int DefaultMaxFileSizeMegabytes = 100;

    public string Directory { get; } = string.IsNullOrWhiteSpace(Directory)
        ? throw new ArgumentException("ログのフォルダーが空です。", nameof(Directory))
        : Directory;

    public int RetentionDays { get; } = RetentionDays >= 1
        ? RetentionDays
        : throw new ArgumentOutOfRangeException(nameof(RetentionDays), RetentionDays, "残す日数は1以上です。");

    public long MaxFileSizeBytes { get; } = MaxFileSizeBytes >= 1
        ? MaxFileSizeBytes
        : throw new ArgumentOutOfRangeException(nameof(MaxFileSizeBytes), MaxFileSizeBytes, "大きさの上限は1以上です。");

    /// <summary>
    /// 設定の <c>Logging:File</c> を読む。書いていない値は既定値にする。
    /// </summary>
    /// <param name="section"><c>Logging:File</c> の節。</param>
    /// <param name="contentRoot">アプリのフォルダー。フォルダーの指定が相対なら、ここからの場所として読む。</param>
    public static FileLogSettings Read(IConfiguration section, string contentRoot)
    {
        ArgumentNullException.ThrowIfNull(section);
        var directory = section["Directory"];
        var megabytes = section.GetValue("MaxFileSizeMegabytes", DefaultMaxFileSizeMegabytes);
        return new FileLogSettings(
            Path.Combine(contentRoot, string.IsNullOrWhiteSpace(directory) ? "logs" : directory),
            section.GetValue("RetentionDays", DefaultRetentionDays),
            megabytes * 1024L * 1024L);
    }
}
