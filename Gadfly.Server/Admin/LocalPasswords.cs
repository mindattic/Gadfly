using Gadfly.Server.Data;
using Gadfly.Server.Tenancy;
using Microsoft.EntityFrameworkCore;
using MindAttic.Authentication.Services;

namespace Gadfly.Server.Admin;

/// <summary>
/// Sets the password of every local account (or the names after <c>--users</c>, comma-separated) so the owner can sign in
/// (GAD-T801). The password comes from the <c>GADFLY_LOCAL_PASSWORD</c> environment variable, never the command line. Runs in
/// Development, or in Production with <c>Gadfly:Demo:AllowPasswordReset=true</c> (same override shape as PilotSeeder's
/// <c>AllowPilotSeed</c>) and <c>--users</c> given explicitly -- an unscoped run never touches every account on a host.
/// Also clears MustChangePassword and MustEnrollMfa for every account it touches, same as DemoSeeder does for the accounts
/// it creates: this is for getting a named person signed in and working, not for issuing a temporary password they must
/// change themselves.
/// </summary>
public static class LocalPasswords
{
    public const string Argument = "--set-local-passwords";
    public const string PasswordVariable = "GADFLY_LOCAL_PASSWORD";
    public const string AllowSetting = "Gadfly:Demo:AllowPasswordReset";

    public static async Task RunAsync(WebApplication app, string[] args, CancellationToken ct = default)
    {
        var at0 = Array.IndexOf(args, "--users");
        var namedUsers = at0 >= 0 && at0 + 1 < args.Length ? args[at0 + 1] : null;
        if (!app.Environment.IsDevelopment())
        {
            if (app.Configuration[AllowSetting] != "true" || string.IsNullOrWhiteSpace(namedUsers))
            {
                app.Logger.LogError("{Argument} runs only in Development, or in Production with {Setting}=true and --users given explicitly; nothing changed.",
                    Argument, AllowSetting);
                return;
            }
        }
        var password = Environment.GetEnvironmentVariable(PasswordVariable);
        if (string.IsNullOrEmpty(password))
        {
            app.Logger.LogError("Set {Variable} to the new password; nothing changed.", PasswordVariable);
            return;
        }

        var only = namedUsers?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(IUserStore.Normalize).ToHashSet();

        using var scope = app.Services.GetRequiredService<IServiceScopeFactory>().CreateSystemScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<GadflyDbContext>();
        var users = sp.GetRequiredService<IUserAdminService>();

        var accounts = await db.AuthUsers.AsNoTracking().Select(u => new { u.Id, u.UserName, u.NormalizedUserName }).ToListAsync(ct);
        foreach (var a in accounts.Where(a => only is null || only.Contains(a.NormalizedUserName)))
        {
            await users.ResetPasswordAsync(a.Id, password, false, ct);
            await db.AuthUsers.Where(u => u.Id == a.Id).ExecuteUpdateAsync(s => s
                .SetProperty(u => u.MustChangePassword, false)
                .SetProperty(u => u.MustEnrollMfa, false), ct);
            app.Logger.LogInformation("Local password set for {UserName}.", a.UserName);
        }
    }
}
