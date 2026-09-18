using System.Reflection;

namespace TeachingStudio.App.Services;

/// <summary>Name and version of the program, from the build.</summary>
public static class AppInfo
{
    public const string Name = "Teaching Studio";

    /// <summary>"2.0.0", or "2.0.0-beta" of a test version.</summary>
    public static string Version { get; } =
        (Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "")
        .Split('+')[0];

    public static string Copyright { get; } = Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyCopyrightAttribute>()?.Copyright ?? "";
}
