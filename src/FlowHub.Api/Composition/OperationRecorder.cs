using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using FlowHub.Identity.Contracts;
using FlowHub.Notifications.Contracts;

namespace FlowHub.Api.Composition;

/// <summary>
/// 画面からの操作を、1か所でまとめて記録する（だれが、いつ、何を、何に対して、どんな中身で、できたか。docs/domain/system.md「操作の記録」）。
/// 窓口ごとに書き足す形にすると漏れるので、HTTP の要求が通る所で記録する。答えを返し終える前に残す。
/// </summary>
/// <remarks>
/// - ログインしていない要求は、だれの操作かわからないので残さない。ログインと初期設定のログインだけは、失敗も残す（入れられたユーザー ID で）。
/// - パスワードなどの秘密は、中身から除く。
/// - 記録できなくても、操作は取り消さない（もう済んでいるため）。ログに残し、管理者に知らせる。
/// </remarks>
internal sealed partial class OperationRecorder(IOperationLog log, INoticeBoard notices, TimeProvider timeProvider, ILogger logger)
{
    /// <summary>残す中身の長さの上限（マップの下書きのように大きいものは、頭だけを残す）。</summary>
    public const int MaxDetail = 4000;

    private const int MaxTarget = 200;
    private const int MaxResponseRead = 4096;

    /// <summary>この大きさを超える中身は、読まずに大きさだけを残す。</summary>
    private const long MaxBodyRead = 4 * 1024 * 1024;

    /// <summary>記録を待つ時間の上限（DB が答えないときに、操作の答えを止めたままにしない）。</summary>
    private static readonly TimeSpan WriteTimeout = TimeSpan.FromSeconds(5);

    private static readonly TimeSpan FailureNoticeInterval = TimeSpan.FromHours(1);

    /// <summary>名前にこれを含む項目は、残さない。</summary>
    private static readonly string[] Secrets = ["password", "token"];

    /// <summary>道に相手が書かれていないとき、相手とみなす項目（はじめに見つかったもの）。</summary>
    private static readonly string[] TargetNames = ["userId", "roleId", "id", "serialNumber", "commandId", "name"];

    private static readonly JsonSerializerOptions Readable = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly Lock _failure = new();
    private DateTimeOffset? _failureNoticedAt;

    public async Task RunAsync(HttpContext context, RequestDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);
        if (context.GetEndpoint() is not RouteEndpoint { RoutePattern.RawText: { } pattern } || !RecordedOperations.IsRecorded(context.Request.Method, pattern))
        {
            await next(context).ConfigureAwait(false);
            return;
        }

        var at = timeProvider.GetUtcNow();
        context.Request.EnableBuffering();
        var original = context.Response.Body;
        await using var answer = new HeadCopyingStream(original, MaxResponseRead);
        context.Response.Body = answer;
        var status = StatusCodes.Status500InternalServerError; // 例外で抜けたとき
        try
        {
            await next(context).ConfigureAwait(false);
            await context.Response.BodyWriter.FlushAsync(CancellationToken.None).ConfigureAwait(false);
            status = context.Response.StatusCode;
        }
        finally
        {
            context.Response.Body = original;
            await RecordAsync(context, pattern, at, status, ResultOf(answer.Head)).ConfigureAwait(false);
        }
    }

    private async Task RecordAsync(HttpContext context, string pattern, DateTimeOffset at, int status, string result)
    {
        if (IsLogin(pattern) && status == StatusCodes.Status400BadRequest)
        {
            return; // 画面から来ていないログインの頼みは、だれでも送れるので残さない（記録をあふれさせないため）
        }

        var operation = RecordedOperations.NameOf(pattern);
        try
        {
            var body = await ReadBodyAsync(context.Request).ConfigureAwait(false);
            if (UserOf(context, pattern, body.Json) is not { } user)
            {
                return;
            }

            using var timeout = new CancellationTokenSource(WriteTimeout);
            await log.AddAsync(
                new OperationRecord(
                    at,
                    Shorten(user, MaxTarget),
                    operation,
                    Shorten(TargetOf(context.Request, body.Json), MaxTarget),
                    Shorten(body.Text, MaxDetail),
                    RecordedOperations.Succeeded(pattern, status, result),
                    result.Length > 0 ? result : status.ToString(CultureInfo.InvariantCulture)),
                timeout.Token).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is not OutOfMemoryException)
        {
            LogNotRecorded(logger, failure, operation);
            await NoticeFailureAsync(operation).ConfigureAwait(false);
        }
    }

    private async Task NoticeFailureAsync(string operation)
    {
        lock (_failure)
        {
            var now = timeProvider.GetUtcNow();
            if (_failureNoticedAt is { } last && now - last < FailureNoticeInterval)
            {
                return;
            }

            _failureNoticedAt = now;
        }

        try
        {
            await notices.PostAsync(
                new("操作の記録を残せませんでした", "Operation record could not be saved"),
                new($"画面の操作（{operation}）は受け付けましたが、だれが何をしたかの記録を残せませんでした。DB の様子とログを確かめてください。続いても、知らせるのは1時間に1回です。", $"The screen operation ({RecordedOperations.Translate(operation).English}) was accepted, but the record of who did what could not be saved. Check the database and the server log. Even if this continues, it is reported only once an hour."),
                NoticeAudience.Administrators, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is not OutOfMemoryException)
        {
            LogNoticeFailed(logger, failure); // 知らせも DB に残すので、DB が止まっていれば、これも失敗する
        }
    }

    private static bool IsLogin(string pattern) => pattern is "/identity/user/login" or "/identity/setup/login";

    /// <summary>だれの操作か。ログインしていなければ null（ログインの窓口では、入れられた ID）。</summary>
    private static string? UserOf(HttpContext context, string pattern, JsonNode? body) => pattern switch
    {
        "/identity/user/login" => body is JsonObject input && TextOf(input, "userId") is { Length: > 0 } entered ? entered : "（空）",
        _ when pattern.StartsWith("/identity/setup/", StringComparison.Ordinal) => "setup",
        _ => ScreenAuthorization.ReadTicket(context.User)?.UserId,
    };

    /// <summary>何に対する操作か。道に書かれた相手か、なければ中身の ID や名前。</summary>
    private static string TargetOf(HttpRequest request, JsonNode? body)
    {
        var inPath = string.Join(" / ", request.RouteValues.Values.Select(value => Convert.ToString(value, CultureInfo.InvariantCulture)));
        return inPath.Length > 0 ? inPath
            : body is JsonObject input ? TargetNames.Select(name => TextOf(input, name)).FirstOrDefault(text => text.Length > 0) ?? string.Empty
            : string.Empty;
    }

    private static string TextOf(JsonObject input, string name) =>
        input.FirstOrDefault(property => string.Equals(property.Key, name, StringComparison.OrdinalIgnoreCase)).Value is JsonValue value
            ? value.ToString()
            : string.Empty;

    private static async Task<(JsonNode? Json, string Text)> ReadBodyAsync(HttpRequest request)
    {
        if (request.ContentLength is 0 || !request.Body.CanSeek)
        {
            return (null, string.Empty);
        }

        if (request.ContentLength > MaxBodyRead)
        {
            return (null, $"（大きいので省きました。{request.ContentLength} バイト）");
        }

        request.Body.Position = 0;
        try
        {
            var json = await JsonNode.ParseAsync(request.Body).ConfigureAwait(false);
            RemoveSecrets(json);
            return (json, json?.ToJsonString(Readable) ?? string.Empty);
        }
        catch (JsonException)
        {
            return (null, string.Empty); // 中身がないか、読めない頼み。秘密が混ざっているかもしれないので、そのままは残さない
        }
    }

    private static void RemoveSecrets(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject properties:
                foreach (var name in properties.Select(property => property.Key).Where(IsSecret).ToArray())
                {
                    properties.Remove(name);
                }

                foreach (var (_, value) in properties)
                {
                    RemoveSecrets(value);
                }

                break;
            case JsonArray items:
                foreach (var item in items)
                {
                    RemoveSecrets(item);
                }

                break;
            default:
                break; // 値だけ
        }
    }

    private static bool IsSecret(string name) => Secrets.Any(secret => name.Contains(secret, StringComparison.OrdinalIgnoreCase));

    /// <summary>答えの中の結果の符号（<c>result</c>。入力の誤りでは <c>reason</c>）。ほかの項目（仮のパスワードなど）は読まない。</summary>
    private static string ResultOf(ReadOnlyMemory<byte> answer)
    {
        try
        {
            return JsonNode.Parse(answer.Span) is not JsonObject body ? string.Empty
                : TextOf(body, "result") is { Length: > 0 } result ? result
                : TextOf(body, "reason");
        }
        catch (JsonException)
        {
            return string.Empty; // 中身がないか、JSON でない
        }
    }

    /// <summary>DB に残せる形にする：長すぎれば頭だけにし（文字の途中では切らない）、PostgreSQL が受け付けない文字（NUL、片割れの文字）を除く。</summary>
    private static string Shorten(string text, int max)
    {
        var head = text.Length > max ? $"{text[..max]}…（{text.Length}文字）" : text;
        return string.Concat(head.EnumerateRunes().Where(rune => rune != new System.Text.Rune('\0') && rune != System.Text.Rune.ReplacementChar));
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "画面の操作（{Operation}）の記録を残せませんでした。操作は受け付けています。")]
    private static partial void LogNotRecorded(ILogger logger, Exception exception, string operation);

    [LoggerMessage(Level = LogLevel.Error, Message = "操作の記録を残せなかったことを、画面で知らせられませんでした。")]
    private static partial void LogNoticeFailed(ILogger logger, Exception exception);

    /// <summary>書いたものをそのまま渡しながら、頭だけを覚えておく。</summary>
    private sealed class HeadCopyingStream(Stream inner, int max) : Stream
    {
        private readonly MemoryStream _head = new();

        public ReadOnlyMemory<byte> Head => _head.GetBuffer().AsMemory(0, (int)_head.Length);

        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush() => inner.Flush();

        public override Task FlushAsync(CancellationToken cancellationToken) => inner.FlushAsync(cancellationToken);

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count)
        {
            Remember(buffer.AsSpan(offset, count));
            inner.Write(buffer, offset, count);
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Remember(buffer.Span);
            return inner.WriteAsync(buffer, cancellationToken);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _head.Dispose();
            }

            base.Dispose(disposing);
        }

        private void Remember(ReadOnlySpan<byte> written) => _head.Write(written[..(int)Math.Min(written.Length, max - _head.Length)]);
    }
}
