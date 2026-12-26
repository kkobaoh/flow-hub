using System.Globalization;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using FlowHub.Api.Database;
using FlowHub.Api.Hosting;
using FlowHub.Api.Observability;

namespace FlowHub.Api.Diagnostics;

/// <summary>
/// 診断の材料（版と機械の様子、設定、DB の様子、ログ）を、1つの ZIP にまとめる（製品化の P10。docs/domain/system.md「診断の材料の持ち出し」）。
/// 動いている FlowHub を止めずに、別のプロセスで流せる。何も変えない。
/// </summary>
/// <remarks>困っているときに使うので、集められないものがあっても、わけを書いて、残りを集める。</remarks>
internal static class DiagnosticsBundle
{
    /// <summary>まとめるだけをして終える、起動の引数（次の引数が、ZIP を置くフォルダー）。</summary>
    public const string Argument = "--diagnostics";

    /// <summary>今日を含めて、何日ぶんのログを入れるか（推奨で決定。2026-12-26。覆せます）。</summary>
    public const int LogDays = 7;

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, // 日本語を読めるまま残す（HTML には入れない）
    };

    /// <summary>ZIP を置くフォルダー。引数がなければ null。</summary>
    /// <exception cref="ArgumentException">引数にフォルダーが書かれていないとき。</exception>
    public static string? FolderOf(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        var index = Array.IndexOf(args, Argument);
        if (index < 0)
        {
            return null;
        }

        var value = index + 1 < args.Length ? args[index + 1] : string.Empty;
        return string.IsNullOrWhiteSpace(value) || value.StartsWith("--", StringComparison.Ordinal)
            ? throw new ArgumentException($"{Argument} のあとに、ZIP を置くフォルダーを書いてください。", nameof(args))
            : value;
    }

    /// <summary>まとめて、できた ZIP の場所を返す。同じ名前のものがあれば、上書きせずに例外にする。</summary>
    public static async Task<string> WriteAsync(
        string folder, IConfiguration configuration, SiteSettingsPlace place, string contentRoot, TimeProvider time, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(time);
        var now = time.GetLocalNow();
        Directory.CreateDirectory(folder);
        var path = Path.GetFullPath(Path.Combine(
            folder, $"flowhub-diagnostics-{Environment.MachineName}-{now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}.zip"));
        var file = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite);
        try
        {
            await using (file.ConfigureAwait(false))
            {
                await using var zip = new ZipArchive(file, ZipArchiveMode.Create);
                await FillAsync(new Collector(zip), configuration, place, contentRoot, now, cancellationToken).ConfigureAwait(false);
            }
        }
        catch
        {
            File.Delete(path); // 途中までのものを、できたものと取り違えないように
            throw;
        }

        return path;
    }

    private static async Task FillAsync(
        Collector collector, IConfiguration configuration, SiteSettingsPlace place, string contentRoot, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await collector.AddJsonAsync("settings.json", () => Task.FromResult<object>(PublicSettings.Describe(configuration)), cancellationToken).ConfigureAwait(false);
        await collector.AddJsonAsync("database.json", () => DescribeDatabaseAsync(configuration, contentRoot, cancellationToken), cancellationToken).ConfigureAwait(false);
        await collector.TryAsync("logs", async () =>
        {
            var directory = FileLogSettings.Read(configuration.GetSection("Logging:File"), contentRoot).Directory;
            foreach (var log in RollingLogFile.FilesSince(directory, DateOnly.FromDateTime(now.DateTime).AddDays(1 - LogDays)).Order(StringComparer.Ordinal))
            {
                await collector.TryAsync(Path.GetFileName(log), () => collector.CopyAsync($"logs/{Path.GetFileName(log)}", log, cancellationToken), cancellationToken).ConfigureAwait(false);
            }
        }, cancellationToken).ConfigureAwait(false);
        await collector.AddJsonAsync("machine.json", () => Task.FromResult<object>(new
        {
            CollectedAt = now,
            Version = typeof(DiagnosticsBundle).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "（わからない）",
            Machine = Environment.MachineName,
            OperatingSystem = RuntimeInformation.OSDescription,
            Runtime = RuntimeInformation.FrameworkDescription,
            Environment.ProcessorCount,
            MemoryBytes = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes,
            TimeZone = TimeZoneInfo.Local.Id,
            Program = contentRoot,
            Settings = SiteSettings.Describe(place),
            Drives = DescribeDrives(),
        }), cancellationToken).ConfigureAwait(false);
        await collector.AddFailuresAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task<object> DescribeDatabaseAsync(IConfiguration configuration, string contentRoot, CancellationToken cancellationToken)
    {
        var options = configuration.GetSection("Database").Get<DatabaseOptions>() ?? new DatabaseOptions();
        if (options.Provider == DatabaseProvider.PostgreSql)
        {
            return await DatabaseDescription.ReadPostgresAsync(options, cancellationToken).ConfigureAwait(false);
        }

        var directory = new DirectoryInfo(Path.Combine(contentRoot, options.SqliteDirectory));
        return new { Provider = "SQLite", Files = directory.EnumerateFiles("*.db").Select(file => new { file.Name, Bytes = file.Length }).ToArray() };
    }

    private static object[] DescribeDrives() =>
        [.. DriveInfo.GetDrives()
            .Where(drive => drive is { IsReady: true, DriveType: DriveType.Fixed })
            .Select(drive => new { drive.Name, FreeBytes = drive.AvailableFreeSpace, TotalBytes = drive.TotalSize })];

    /// <summary>ZIP に足す係。集められなかったものは、わけを覚えて続ける。</summary>
    private sealed class Collector(ZipArchive zip)
    {
        private readonly List<string> _failures = [];

        public async Task TryAsync(string name, Func<Task> add, CancellationToken cancellationToken)
        {
            try
            {
                await add().ConfigureAwait(false);
            }
            catch (Exception failure) when (failure is not OutOfMemoryException && !cancellationToken.IsCancellationRequested)
            {
                // 例外の文には、設定の値（接続文字列など）が入ることがあるので、種類と、DB の答えの番号だけを書く
                _failures.Add($"{name}：{DescribeFailure(failure)}");
            }
        }

        public Task AddJsonAsync(string name, Func<Task<object>> read, CancellationToken cancellationToken) => TryAsync(name, async () =>
        {
            var content = JsonSerializer.Serialize(await read().ConfigureAwait(false), Json); // 読み終えてから足す（途中までの項目を作らない）
            await AddTextAsync(name, content, cancellationToken).ConfigureAwait(false);
        }, cancellationToken);

        public async Task CopyAsync(string name, string path, CancellationToken cancellationToken)
        {
            // 動いている FlowHub が書いている途中でも読め、書くのを邪魔しない
            await using var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            await using var target = await zip.CreateEntry(name).OpenAsync(cancellationToken).ConfigureAwait(false);
            await source.CopyToAsync(target, cancellationToken).ConfigureAwait(false);
        }

        public Task AddFailuresAsync(CancellationToken cancellationToken) =>
            _failures.Count == 0 ? Task.CompletedTask : AddTextAsync("failures.txt", string.Join('\n', ["集められなかったもの：", .. _failures]) + "\n", cancellationToken);

        private async Task AddTextAsync(string name, string content, CancellationToken cancellationToken)
        {
            await using var target = await zip.CreateEntry(name).OpenAsync(cancellationToken).ConfigureAwait(false);
            await target.WriteAsync(Encoding.UTF8.GetBytes(content), cancellationToken).ConfigureAwait(false);
        }

        private static string DescribeFailure(Exception failure)
        {
            var kinds = new List<string>();
            for (var cause = failure; cause is not null; cause = cause.InnerException)
            {
                kinds.Add(cause switch
                {
                    System.Data.Common.DbException { SqlState: { } state } => $"{cause.GetType().Name}（SQLSTATE {state}）",
                    System.Net.Sockets.SocketException socket => $"{cause.GetType().Name}（{socket.SocketErrorCode}）",
                    _ => cause.GetType().Name,
                });
            }

            return string.Join(" ← ", kinds);
        }
    }
}
