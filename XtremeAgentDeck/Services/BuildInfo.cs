using System.Reflection;

namespace XtremeAgentDeck.Services;

/// <summary>What the build wrote into the app about itself.</summary>
public static class BuildInfo
{
    /// <summary>The app's version.</summary>
    public static string Version => Read("AppVersion") ?? "unknown";

    /// <summary>Where an installed copy looks for new versions.</summary>
    public static string UpdateFeed => Read("UpdateFeed") ?? "";

    private static string? Read(string key) =>
        typeof(BuildInfo).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == key)?.Value;
}
