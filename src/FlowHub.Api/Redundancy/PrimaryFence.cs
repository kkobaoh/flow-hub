using FlowHub.Api.Database;
using Npgsql;

namespace FlowHub.Api.Redundancy;

/// <summary>主でないか、もう主でないので、DB につながない。</summary>
internal sealed class NotPrimaryServerException(string message) : InvalidOperationException(message);

/// <summary>
/// 主だけが DB を読み書きできるようにする囲い（docs/domain/system.md「2台が同時に主にならない守り」）。
/// </summary>
/// <remarks>
/// DB へ新しくつなぐたびに、DB の世代が自分の世代かを確かめる。新しい主は、世代を進めてから、前の主のつなぎをすべて切る
/// （<see cref="IPrimaryServerStore.CutOffOthersAsync"/>）。世代を進める前に確かめを通ったつなぎは切られ、進めたあとのつなぎは確かめで断られるので、
/// 前の主の書き込みは、切られる前に終わったものを除いて、1つも残らない。書き込みの1つずつに確かめを足さなくてよい。
/// </remarks>
internal sealed class PrimaryFence : IDisposable
{
    /// <summary>主の処理が使うつなぎの名前（前の主のつなぎを見分けて切るため）。</summary>
    public const string ApplicationName = "FlowHub primary";

    private const string ReadGeneration = $"SELECT \"Generation\" FROM {PrimaryServerDbContext.Schema}.primary_server";

    /// <summary>まだ主になっていない。</summary>
    private const long NotYet = 0;

    private readonly NpgsqlDataSource _source;
    private long _generation = NotYet;

    private PrimaryFence(string connectionString)
    {
        var builder = new NpgsqlDataSourceBuilder(Named(connectionString, ApplicationName));
        builder.UsePhysicalConnectionInitializer(Check, CheckAsync);
        _source = builder.Build();
    }

    /// <summary>この設定で開くコンテキストの DB を、すべて囲う。</summary>
    public static PrimaryFence Around(DatabaseOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var fence = new PrimaryFence(options.ConnectionString ?? string.Empty);
        options.Source = fence._source;
        return fence;
    }

    /// <summary>主になったので、この世代でつなげるようにする。</summary>
    public void Open(long generation) => Volatile.Write(ref _generation, generation);

    public void Dispose() => _source.Dispose();

    /// <summary>つなぎに名前を付ける（<c>pg_stat_activity</c> で見分けられる）。</summary>
    public static string Named(string? connectionString, string name)
    {
        return new NpgsqlConnectionStringBuilder(connectionString) { ApplicationName = name }.ConnectionString;
    }

    private void Check(NpgsqlConnection connection)
    {
        using var command = Command(connection);
        Confirm(command.ExecuteScalar());
    }

    private async Task CheckAsync(NpgsqlConnection connection)
    {
        await using var command = Command(connection);
        Confirm(await command.ExecuteScalarAsync().ConfigureAwait(false));
    }

    private static NpgsqlCommand Command(NpgsqlConnection connection) => new(ReadGeneration, connection);

    private void Confirm(object? current)
    {
        var mine = Volatile.Read(ref _generation);
        if (mine == NotYet || current is not long generation || generation != mine)
        {
            throw new NotPrimaryServerException($"このサーバーは主ではないので、DB につなぎません（自分の世代 {mine}、DB の世代 {current}）。");
        }
    }
}
