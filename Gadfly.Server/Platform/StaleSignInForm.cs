namespace Gadfly.Server.Platform;

/// <summary>
/// A stale sign-in form goes back to the sign-in page instead of a blank error (GAD-T1044). MindAttic.Authentication's
/// <c>/_ma-auth/login</c> and <c>/_ma-auth/mfa-challenge</c> answer a form whose antiforgery token no longer validates (a sign-in tab
/// left open from an earlier visit, or one rendered under another sign-in) with a bare 400 and no log line, so the student saw the
/// browser's "HTTP ERROR 400" page and only a reload (a fresh form) let them in. This middleware turns that 400, while nothing has
/// been written yet, into a redirect to <c>/login?expired=1</c> (keeping a local return URL), which asks them to sign in again, and
/// logs it so the next one shows up.
/// </summary>
public static class StaleSignInForm
{
    /// <summary>The library's form posts this applies to.</summary>
    public static readonly string[] Paths = ["/_ma-auth/login", "/_ma-auth/mfa-challenge"];

    /// <summary>
    /// Where a rejected post to <paramref name="path"/> goes: <c>/login?expired=1</c>, with <paramref name="returnUrl"/> kept when it
    /// is a local path; null for any other status or path (the response is left alone).
    /// </summary>
    public static string? RedirectFor(string method, string? path, int status, string? returnUrl)
    {
        if (!HttpMethods.IsPost(method) || status != StatusCodes.Status400BadRequest) return null;
        if (path is null || !Paths.Any(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase))) return null;
        return IsLocal(returnUrl) && returnUrl != "/"
            ? $"/login?expired=1&returnUrl={Uri.EscapeDataString(returnUrl!)}"
            : "/login?expired=1";
    }

    /// <summary>A path on this site: starts with one slash, not "//" or "/\" (which a browser reads as another host).</summary>
    public static bool IsLocal(string? url) =>
        !string.IsNullOrEmpty(url) && url[0] == '/' && (url.Length == 1 || (url[1] != '/' && url[1] != '\\'));

    public static IApplicationBuilder UseStaleSignInFormRedirect(this IApplicationBuilder app) =>
        app.Use(async (http, next) =>
        {
            await next();
            if (http.Response.HasStarted || http.Response.StatusCode != StatusCodes.Status400BadRequest) return;
            string? returnUrl = null;
            if (http.Request.HasFormContentType)
            {
                try { returnUrl = (await http.Request.ReadFormAsync(http.RequestAborted))["returnUrl"].ToString(); }
                catch (Exception ex) when (ex is InvalidDataException or IOException or BadHttpRequestException) { }
            }
            if (RedirectFor(http.Request.Method, http.Request.Path.Value, http.Response.StatusCode, returnUrl) is not { } target) return;
            http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(StaleSignInForm).FullName!)
                .LogWarning("A sign-in form post to {Path} was rejected (expired or mismatched form token); sent back to sign in.", http.Request.Path.Value);
            http.Response.Redirect(target);
        });
}
