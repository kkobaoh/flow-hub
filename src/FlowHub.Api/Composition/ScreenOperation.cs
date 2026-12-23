using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace FlowHub.Api.Composition;

/// <summary>
/// 画面からの操作の、実行のしかたと答え方。実行して、ログに残し、結果を <c>{ "result": "…" }</c> で答える（業務の上の断りも同じ形で 200）。
/// 頼みの形が正しくなければ（名前が空、知らない種類など）、<c>invalid</c> で断る（400）。結果を文字にすることは、窓口ごとに行う。
/// </summary>
internal static partial class ScreenOperation
{
    /// <summary>上位と連携しているときの、上位の役割の操作の結果（断った。何も変えていない）。</summary>
    public const string HostRole = "hostRole";

    /// <summary>操作を実行して答える。</summary>
    /// <param name="operation">操作の名前（ログに出す）。</param>
    /// <param name="target">操作の相手（ID など。ログに出す）。</param>
    /// <param name="action">操作。結果の文字を返す。頼みの形が正しくなければ <see cref="ArgumentException"/>（値を作れないので、何も変えていない）。</param>
    public static Task<IResult> RunAsync(ILogger logger, string operation, string target, Func<Task<string>> action) =>
        RunAsync(logger, operation, target, action, static exception => exception is ArgumentException);

    /// <inheritdoc cref="RunAsync(ILogger, string, string, Func{Task{string}})"/>
    /// <param name="isInvalid">頼みの形が正しくないとする例外。</param>
    public static Task<IResult> RunAsync(ILogger logger, string operation, string target, Func<Task<string>> action, Func<Exception, bool> isInvalid) =>
        RunOutcomeAsync(logger, operation, target, async () => new Response(await action().ConfigureAwait(false)), isInvalid);

    /// <summary>結果のほかにも答える操作（レシピの合わないところ、など）を実行して答える。</summary>
    public static Task<IResult> RunOutcomeAsync<TOutcome>(ILogger logger, string operation, string target, Func<Task<TOutcome>> action)
        where TOutcome : IOperationOutcome =>
        RunOutcomeAsync(logger, operation, target, action, static exception => exception is ArgumentException);

    /// <summary>上位の役割の操作。上位と連携していれば、頼みの中身を見ずに断る（docs/domain/host-link.md「上位と連携するときの画面」）。</summary>
    /// <param name="hostRoleOnScreen">上位の役割の操作を、画面から受けるか。</param>
    public static Task<IResult> RunHostRoleAsync(bool hostRoleOnScreen, ILogger logger, string operation, string target, Func<Task<string>> action) =>
        hostRoleOnScreen ? RunAsync(logger, operation, target, action) : Refuse(logger, operation, target, HostRole);

    /// <summary>実行せずに、業務の上で断る（何も変えていない）。</summary>
    public static Task<IResult> Refuse(ILogger logger, string operation, string target, string result)
    {
        LogDone(logger, operation, target, result);
        return Task.FromResult(Results.Json(new Response(result)));
    }

    /// <summary>なくてはならない文字の項目。空なら、頼みの形の誤り（400）。</summary>
    /// <param name="name">項目の名前（人が読むもの。ログに出す）。</param>
    /// <exception cref="ArgumentException">空か、空白だけのとき。</exception>
    public static string Required(string? value, string name) =>
        string.IsNullOrWhiteSpace(value) ? throw new ArgumentException($"{name}を指定してください。", nameof(value)) : value;

    private static async Task<IResult> RunOutcomeAsync<TOutcome>(ILogger logger, string operation, string target, Func<Task<TOutcome>> action, Func<Exception, bool> isInvalid)
        where TOutcome : IOperationOutcome
    {
        try
        {
            var outcome = await action().ConfigureAwait(false);
            LogDone(logger, operation, target, outcome.Result);
            return Results.Json(outcome);
        }
        catch (Exception exception) when (isInvalid(exception))
        {
            LogRefused(logger, operation, target, exception.Message);
            return Results.BadRequest(new Response("invalid"));
        }
    }

    private sealed record Response(string Result) : IOperationOutcome;

    [LoggerMessage(Level = LogLevel.Information, Message = "画面からの {Operation}（{Target}）の結果：{Result}")]
    private static partial void LogDone(ILogger logger, string operation, string target, string result);

    [LoggerMessage(Level = LogLevel.Information, Message = "画面からの {Operation}（{Target}）を受け付けませんでした：{Reason}")]
    private static partial void LogRefused(ILogger logger, string operation, string target, string reason);
}
