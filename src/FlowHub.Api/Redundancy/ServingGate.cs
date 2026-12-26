namespace FlowHub.Api.Redundancy;

/// <summary>
/// 控えのあいだと、主であることを確かめられないあいだは、死活監視の <c>/health/live</c> のほかを、すべて 503 で断る
/// （docs/domain/system.md「2台が同時に主にならない守り」）。
/// </summary>
internal static class ServingGate
{
    private const string Refusal =
        "このサーバーは、いま受け付けていません（控えとして待っているか、主であることを確かめています）。\n"
        + "This server is not accepting requests now (it is on standby, or it is confirming that it is the primary).\n";

    /// <summary>ほかの処理より前に置く。</summary>
    /// <param name="isServing">受け付けてよいか。要求が来るたびに聞く。</param>
    public static void Use(IApplicationBuilder app, Func<bool> isServing)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(isServing);
        app.Use((context, next) => isServing() ? next(context) : AnswerAsync(context));
    }

    /// <summary>受け付けていないときの答え。</summary>
    public static Task AnswerAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.Response.Headers.CacheControl = "no-store";
        context.Response.ContentType = "text/plain; charset=utf-8";
        if (context.Request.Path.Equals("/health/live", StringComparison.Ordinal))
        {
            return context.Response.WriteAsync("Healthy", context.RequestAborted);
        }

        context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        return context.Response.WriteAsync(
            context.Request.Path.Equals("/health/ready", StringComparison.Ordinal) ? "Unhealthy" : Refusal, context.RequestAborted);
    }
}
