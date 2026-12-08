using System.Reflection;

namespace Gadfly.Server;

/// <summary>
/// The app's deploy version for the browser tab title and the header (GAD-T291, docs/DEPLOY.md "Versions"):
/// "V<N>" on a release build (the deploy passes /p:GadflyVersion=N and tags the commit vN),
/// "V<N> dev" on a local build (N = the highest vN tag in the checkout), or "dev" when there is no tag yet.
/// Baked in at build time as the assembly metadata "GadflyVersion" by Gadfly.Server.csproj.
/// </summary>
public static class AppVersion
{
    public static string Label { get; } =
        typeof(AppVersion).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "GadflyVersion")?.Value is { Length: > 0 } v ? v : "dev";

    /// <summary>When this build was made, in UTC: the last write time of the server's own assembly (GAD-T1072).</summary>
    public static DateTime BuiltUtc { get; } = BuildTime();

    /// <summary>
    /// What ends every browser tab title (GAD-T1072): "Gadfly v13 (2026-12-08 16:18 UTC)", or "Gadfly v13 dev (...)"
    /// on a local build, or "Gadfly dev (...)" before the first version tag.
    /// </summary>
    public static string TitleLabel { get; } =
        $"Gadfly {(Label.StartsWith('V') ? "v" + Label[1..] : Label)} ({BuiltUtc:yyyy-MM-dd HH:mm} UTC)";

    private static DateTime BuildTime()
    {
        try
        {
            return typeof(AppVersion).Assembly.Location is { Length: > 0 } path ? File.GetLastWriteTimeUtc(path) : DateTime.UtcNow;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return DateTime.UtcNow;
        }
    }

    /// <summary>
    /// The full commit hash a deployed build was made from (the deploy passes /p:GadflyCommit=&lt;sha&gt;, GAD-T336),
    /// or empty on a local build. Served by <c>/healthz/version</c> so a deploy can check which build is running.
    /// </summary>
    public static string Commit { get; } =
        typeof(AppVersion).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "GadflyCommit")?.Value ?? "";
}
