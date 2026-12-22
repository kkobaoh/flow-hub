using System.Diagnostics;
using System.Globalization;
using Microsoft.Data.Sqlite;

namespace FlowHub.LayoutSimulator;

/// <summary>長時間の負荷試験で、ある時点に測ったもの。</summary>
/// <param name="Simulated">流し始めてからの時間（仮の時刻で）。</param>
/// <param name="Real">前に測ってから、実際にかかった時間（測る時間を除く）。</param>
/// <param name="ManagedBytes">使っているメモリー（片付けられるものを片付けたあとの、管理されたヒープ）。</param>
/// <param name="Rows">DB の表ごとの行の数（「スキーマ.表」）。</param>
internal sealed record GrowthSample(TimeSpan Simulated, TimeSpan Real, long ManagedBytes, IReadOnlyDictionary<string, long> Rows);

/// <summary>
/// 長時間の負荷試験（--load）：決めた間隔（仮の時刻で）ごとに、メモリー、DB の行の数、実際にかかった時間を測る。
/// </summary>
internal sealed class GrowthWatch
{
    private readonly TimeSpan _interval;
    private readonly Action<GrowthSample> _report;
    private readonly List<GrowthSample> _samples = [];
    private readonly Stopwatch _real = new();
    private TimeSpan _next;

    /// <param name="interval">測る間隔（正の値。仮の時刻で）。</param>
    /// <param name="report">測るたびに知らせる（流している途中の様子を出すため）。</param>
    public GrowthWatch(TimeSpan interval, Action<GrowthSample> report)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(interval, TimeSpan.Zero);
        ArgumentNullException.ThrowIfNull(report);
        _interval = interval;
        _report = report;
        _next = interval;
        _real.Start();
    }

    public IReadOnlyList<GrowthSample> Samples => _samples;

    /// <summary>現場が固まったかの見張り。</summary>
    public StallWatch Stall { get; } = new();

    /// <summary>次に測る時刻が来ていれば、測る。</summary>
    /// <param name="simulated">流し始めてからの時間。</param>
    /// <param name="databaseDirectory">DB のファイルのあるフォルダ。</param>
    public void Observe(TimeSpan simulated, string databaseDirectory)
    {
        if (simulated < _next)
        {
            return;
        }

        var real = _real.Elapsed;
        var sample = new GrowthSample(simulated, real, GC.GetTotalMemory(forceFullCollection: true), CountRows(databaseDirectory));
        _samples.Add(sample);
        _report(sample);
        while (_next <= simulated)
        {
            _next += _interval;
        }

        _real.Restart(); // 測る時間は、かかった時間に入れない
    }

    /// <summary>フォルダの中の、すべての DB の表の行を数える（コンテキストごとに1つのファイル。ファイルの名前がスキーマ）。</summary>
    internal static IReadOnlyDictionary<string, long> CountRows(string directory)
    {
        var rows = new SortedDictionary<string, long>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(directory, "*.db"))
        {
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
            connection.Open();
            foreach (var table in Tables(connection))
            {
                rows[$"{Path.GetFileNameWithoutExtension(file)}.{table}"] = Count(connection, table);
            }
        }

        return rows;
    }

    private static List<string> Tables(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%'";
        using var reader = command.ExecuteReader();
        var tables = new List<string>();
        while (reader.Read())
        {
            tables.Add(reader.GetString(0));
        }

        return tables;
    }

    /// <summary>表の行の数。表の名前は SQL のパラメーターにできないので、引用符で囲んで埋め込む（名前は、この道具が作った DB から読んだもの）。</summary>
    private static long Count(SqliteConnection connection, string table)
    {
        using var command = connection.CreateCommand();
        command.CommandText = string.Concat("SELECT count(*) FROM \"", table.Replace("\"", "\"\"", StringComparison.Ordinal), "\"");
        return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }
}
