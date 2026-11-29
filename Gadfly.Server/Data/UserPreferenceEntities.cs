using Microsoft.EntityFrameworkCore;

namespace Gadfly.Server.Data;

/// <summary>
/// A person's own preferences, kept with their account rather than with any one organization (GAD-T877): today the language the
/// app speaks to them in. One row per user, made the first time they change something in Settings; no row means the defaults
/// (English). Not tenant-owned: a person who belongs to two organizations reads the app in one language in both.
/// </summary>
public sealed class UserPreference
{
    /// <summary>The account (auth.Users.Id).</summary>
    public Guid UserId { get; set; }
    /// <summary>The UI language: "en", "ko" or "es" (<see cref="Gadfly.Server.Localization.UiCatalog.Languages"/>).</summary>
    public string UiLanguage { get; set; } = Gadfly.Server.Localization.UiCatalog.English;
    public DateTimeOffset UpdatedAt { get; set; }
}

public static class UserPreferenceModel
{
    public static void Configure(ModelBuilder b) =>
        b.Entity<UserPreference>(e =>
        {
            e.HasKey(x => x.UserId);
            e.Property(x => x.UiLanguage).HasMaxLength(16).HasDefaultValue(Gadfly.Server.Localization.UiCatalog.English);
        });
}
