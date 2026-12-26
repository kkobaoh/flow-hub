using System.Globalization;
using System.Text;

namespace FlowHub.Api.Observability;

/// <summary>
/// ログのファイル（P3。2026-12-21）。1行ずつ足す。
/// 日ごとにファイルを分け（<c>flowhub-yyyyMMdd.log</c>）、大きさの上限を超えるなら同じ日の次のファイル（<c>-1</c>、<c>-2</c>…）へ移る。
/// 日が変わったとき（起動して初めて書くときも）、残す日数より古いファイルを消す。
/// 1つのスレッドから使う（ログを書く係だけが使う）。
/// </summary>
internal sealed class RollingLogFile(FileLogSettings settings, TimeZoneInfo timeZone) : IDisposable
{
    private const string Prefix = "flowhub-";
    private const string Extension = ".log";
    private const string DateFormat = "yyyyMMdd";
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    private DateOnly? _day;
    private int _sequence;
    private FileStream? _stream;

    /// <summary>
    /// 1行を書く。改行はここで足す。
    /// </summary>
    /// <param name="line">改行を含まない1行。</param>
    /// <param name="now">ログを出した時刻。どの日のファイルに書くかを決める。</param>
    public void Write(string line, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(line);
        var bytes = Utf8.GetBytes(line + "\n");
        var day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, timeZone).DateTime);

        if (_day != day)
        {
            OpenDay(day);
        }
        else if (_stream!.Length > 0 && _stream.Length + bytes.Length > settings.MaxFileSizeBytes)
        {
            // 空のファイルには、上限より大きい1行も書く（書けない行を作らない）
            _sequence++;
            Open();
        }

        _stream!.Write(bytes);
    }

    /// <summary>書きためたものをファイルに書き出す。</summary>
    public void Flush() => _stream?.Flush();

    public void Dispose()
    {
        _stream?.Dispose();
        _stream = null;
    }

    /// <summary>この日からあとの、このシステムのログのファイル。</summary>
    /// <exception cref="DirectoryNotFoundException">フォルダーがないとき。</exception>
    public static IEnumerable<string> FilesSince(string directory, DateOnly day) =>
        LogFiles(directory).Where(file => file.Day >= day).Select(file => file.Path);

    private void OpenDay(DateOnly day)
    {
        _day = day;
        System.IO.Directory.CreateDirectory(settings.Directory);
        DeleteExpired(day);

        // 起動し直したときは、その日の最後のファイルに続けて書く
        _sequence = ExistingSequences(day).DefaultIfEmpty(0).Max();
        Open();
        if (_stream!.Length >= settings.MaxFileSizeBytes)
        {
            _sequence++;
            Open();
        }
    }

    private void Open()
    {
        _stream?.Dispose();
        _stream = new FileStream(PathOf(_day!.Value, _sequence), FileMode.Append, FileAccess.Write, FileShare.Read);
    }

    private string PathOf(DateOnly day, int sequence) => Path.Combine(
        settings.Directory,
        Prefix + day.ToString(DateFormat, CultureInfo.InvariantCulture)
            + (sequence == 0 ? string.Empty : "-" + sequence.ToString(CultureInfo.InvariantCulture))
            + Extension);

    private IEnumerable<int> ExistingSequences(DateOnly day) =>
        LogFiles(settings.Directory).Where(file => file.Day == day).Select(file => file.Sequence);

    private void DeleteExpired(DateOnly today)
    {
        var oldest = today.AddDays(-settings.RetentionDays);
        foreach (var file in LogFiles(settings.Directory).Where(file => file.Day < oldest))
        {
            File.Delete(file.Path);
        }
    }

    /// <summary>フォルダーにある、このシステムのログのファイル。名前の形が違うものは含めない。</summary>
    private static IEnumerable<(string Path, DateOnly Day, int Sequence)> LogFiles(string directory)
    {
        foreach (var path in System.IO.Directory.EnumerateFiles(directory, Prefix + "*" + Extension))
        {
            if (TryParse(Path.GetFileNameWithoutExtension(path), out var day, out var sequence))
            {
                yield return (path, day, sequence);
            }
        }
    }

    private static bool TryParse(string name, out DateOnly day, out int sequence)
    {
        day = default;
        sequence = 0;
        var rest = name[Prefix.Length..];
        var dash = rest.IndexOf('-', StringComparison.Ordinal);
        var datePart = dash < 0 ? rest : rest[..dash];
        if (!DateOnly.TryParseExact(datePart, DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out day))
        {
            return false;
        }

        return dash < 0
            || (int.TryParse(rest[(dash + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out sequence) && sequence > 0);
    }
}
