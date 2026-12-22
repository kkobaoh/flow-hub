using Microsoft.Net.Http.Headers;

namespace FlowHub.Api.Hosting;

/// <summary>
/// ビルドした画面（<c>wwwroot</c>。<c>scripts/publish.ps1</c> が置く）を配る（製品化の P6）。ログインの前でも配る（ログインの画面も、この中にあるため）。
/// 画面のファイルがなければ（開発のときは Vite が配る）、何もしない。
/// </summary>
internal static class ScreenFiles
{
    /// <summary>画面の道（frontend/src/main.tsx の振り分け）。中の移り変わりは # のあとなので、サーバーには来ない。</summary>
    private static readonly string[] ScreenPaths = ["/", "/login", "/setup"];

    private const string Page = "/index.html";

    public static void Use(WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);
        if (!app.Environment.WebRootFileProvider.GetFileInfo(Page).Exists)
        {
            return;
        }

        app.Use((context, next) =>
        {
            if ((HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method))
                && ScreenPaths.Contains(context.Request.Path.Value, StringComparer.Ordinal))
            {
                context.Request.Path = Page;
            }

            return next(context);
        });
        app.UseStaticFiles(new StaticFileOptions
        {
            OnPrepareResponse = context =>
            {
                // assets の中は、名前に中身の印（ハッシュ）が付いているので、長く覚えさせてよい。ほかは、版を入れ替えたらすぐ替わるように、毎回確かめさせる
                context.Context.Response.Headers[HeaderNames.CacheControl] =
                    context.Context.Request.Path.StartsWithSegments("/assets", StringComparison.Ordinal) ? "public, max-age=31536000, immutable" : "no-cache";
            },
        });
    }
}
