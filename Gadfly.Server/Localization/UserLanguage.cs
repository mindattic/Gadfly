using Gadfly.Server.Data;
using Gadfly.Server.Tenancy;
using MindAttic.Authentication;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Localization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace Gadfly.Server.Localization;

/// <summary>
/// The language a signed-in person reads the app in (GAD-T877): one choice on their account (<see cref="UserPreference"/>), made
/// in Settings, English until they change it. It decides every page they see, help included, in every organization they belong
/// to, whatever language cookie the browser still carries from a public page or another account. Read once per request for
/// signed-in users, so it is cached for a few minutes and dropped the moment Settings saves a new choice.
/// </summary>
public sealed class UserLanguage(IMemoryCache cache)
{
    private static readonly TimeSpan CacheFor = TimeSpan.FromMinutes(10);
    private static string Key(Guid userId) => "gadfly:ui-language:" + userId.ToString("N");

    /// <summary>The cached UI language, when there is one.</summary>
    public bool TryGetCached(Guid userId, out string language)
    {
        if (cache.TryGetValue(Key(userId), out string? cached) && cached is not null) { language = cached; return true; }
        language = UiCatalog.English;
        return false;
    }

    /// <summary>The person's UI language ("en" when they never chose one).</summary>
    public async Task<string> GetAsync(GadflyDbContext db, Guid userId, CancellationToken ct = default)
    {
        if (cache.TryGetValue(Key(userId), out string? cached) && cached is not null) return cached;
        var stored = await db.UserPreferences.AsNoTracking().Where(p => p.UserId == userId).Select(p => p.UiLanguage).FirstOrDefaultAsync(ct);
        var lang = UiCatalog.Normalize(stored);
        cache.Set(Key(userId), lang, CacheFor);
        return lang;
    }

    /// <summary>Saves the person's UI language and drops the cached one, so their next page is in it.</summary>
    public async Task SetAsync(GadflyDbContext db, Guid userId, string language, DateTimeOffset now, CancellationToken ct = default)
    {
        var lang = UiCatalog.Normalize(language);
        var row = await db.UserPreferences.FirstOrDefaultAsync(p => p.UserId == userId, ct);
        if (row is null) db.UserPreferences.Add(row = new UserPreference { UserId = userId });
        row.UiLanguage = lang;
        row.UpdatedAt = now;
        await db.SaveChangesAsync(ct);
        cache.Set(Key(userId), lang, CacheFor);
    }
}

/// <summary>
/// The request culture of a signed-in person is their account's language (GAD-T877), ahead of the language cookie and the query
/// string, which stay for signed-out visitors (the public site's English / 한국어 / Español links). Runs before the authentication
/// middleware, so it authenticates the request itself; the handler keeps that result for the rest of the request.
/// </summary>
public sealed class UserLanguageCultureProvider : RequestCultureProvider
{
    public override async Task<ProviderCultureResult?> DetermineProviderCultureResult(HttpContext http)
    {
        AuthenticateResult auth;
        try { auth = await http.AuthenticateAsync(); }
        catch (InvalidOperationException) { return null; }   // no default scheme (a test host): fall through to the cookie
        if (!auth.Succeeded || !Guid.TryParse(auth.Principal?.FindFirst(MaClaims.UserId)?.Value, out var userId)) return null;
        try
        {
            var languages = http.RequestServices.GetRequiredService<UserLanguage>();
            if (!languages.TryGetCached(userId, out var lang))
            {
                // Its own scope: the request's DbContext is left alone until the tenant is known (the row isn't tenant-owned).
                await using var scope = http.RequestServices.GetRequiredService<IServiceScopeFactory>().CreateAsyncScopeFor(TenantSnapshot.Nobody);
                lang = await languages.GetAsync(scope.ServiceProvider.GetRequiredService<GadflyDbContext>(), userId, http.RequestAborted);
            }
            var culture = UiCatalog.CultureFor(lang).Name;
            return new ProviderCultureResult(culture, culture);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null;   // the database is unreachable: the cookie (or English) still gives the page a language
        }
    }
}
