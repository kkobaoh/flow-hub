using System.Security.Claims;
using FlowHub.Identity.Contracts;
using Microsoft.AspNetCore.Antiforgery;

namespace FlowHub.Api.Composition;

/// <summary>画面の窓口の守り方：ログインとパーミッションの確かめ、CSRF トークンの確かめ、ログインしている人の読み方。</summary>
internal static class ScreenAuthorization
{
    /// <summary>ログインしていて、仮パスワードを変え終えた利用者だけを通すポリシー。</summary>
    internal const string Ready = "UserPasswordChanged";

    /// <summary>画面を見るパーミッションを持つ利用者にだけ答える。</summary>
    internal static RouteGroupBuilder RequirePage(this RouteGroupBuilder group, string permission)
    {
        group.RequireAuthorization(Ready);
        return group.AddEndpointFilter(async (invocation, next) =>
        {
            var http = invocation.HttpContext;
            var store = http.RequestServices.GetRequiredService<IUserLogins>();
            var account = await store.GetCurrentAccountAsync(ReadTicket(http.User)!, http.RequestAborted).ConfigureAwait(false);
            if (account is null) return Results.Unauthorized();
            if (!account.Permissions.Contains(permission)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            http.Features.Set(account);
            return await next(invocation).ConfigureAwait(false);
        });
    }

    /// <summary>操作のパーミッション（どちらか片方でよいときは <paramref name="alternative"/> も）を持つ利用者の、CSRF トークンの正しい頼みだけを受ける。</summary>
    internal static RouteGroupBuilder RequireScreenCommand(this RouteGroupBuilder group, string permission, string? alternative = null)
    {
        group.RequireAuthorization(Ready);
        return group.AddEndpointFilter(async (invocation, next) =>
        {
            var http = invocation.HttpContext;
            var store = http.RequestServices.GetRequiredService<IUserLogins>();
            var account = http.Features.Get<CurrentAccount>() ?? await store.GetCurrentAccountAsync(ReadTicket(http.User)!, http.RequestAborted).ConfigureAwait(false);
            if (account is null) return Results.Unauthorized();
            if (!account.Permissions.Contains(permission) && (alternative is null || !account.Permissions.Contains(alternative)))
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            if (alternative is not null) http.Features.Set(account);
            return await next(invocation).ConfigureAwait(false);
        }).RequireCsrfToken();
    }

    /// <summary>CSRF トークンが正しくない頼みを、中身を見ずに 400 で断る（JSON の本文なので、ASP.NET Core の自動の確かめは効かない）。</summary>
    internal static TBuilder RequireCsrfToken<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder =>
        builder.AddEndpointFilter(async (invocation, next) =>
        {
            var http = invocation.HttpContext;
            var csrf = http.RequestServices.GetRequiredService<IAntiforgery>();
            return await csrf.IsRequestValidAsync(http).ConfigureAwait(false) ? await next(invocation).ConfigureAwait(false) : Results.BadRequest();
        });

    /// <summary>ログインしている人の ID（認可を通ったあとの窓口からだけ呼ぶ）。</summary>
    /// <exception cref="InvalidOperationException">ログインの Cookie を読めないとき。</exception>
    internal static string SignedInUserId(ClaimsPrincipal user) =>
        ReadTicket(user)?.UserId ?? throw new InvalidOperationException("ログインしている人を読めません。");

    internal static UserSession? ReadTicket(ClaimsPrincipal? principal)
    {
        var id = principal?.FindFirstValue(ClaimTypes.NameIdentifier);
        var stamp = principal?.FindFirstValue("credential");
        var stage = principal?.FindFirstValue("stage");
        return id is null || stamp is null || stage is not ("ready" or "temporary") ? null : new(id, stamp, stage == "temporary");
    }
}
