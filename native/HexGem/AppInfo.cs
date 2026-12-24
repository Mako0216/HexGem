using System.Reflection;

namespace HexGem;

/// <summary>
/// Single source of truth for the displayed version: reads &lt;Version&gt; from HexGem.csproj.
/// Bump the version ONLY in HexGem.csproj; all UI/log strings follow automatically.
/// </summary>
public static class AppInfo
{
    public static string Version { get; } = ResolveVersion();

    public static string VersionLabel => $"v{Version}";

    public static string WindowTitle => $"海克斯宝石 · HexGem {VersionLabel}";

    public static string SidebarCaption => $"HexGem · {VersionLabel}";

    private static string ResolveVersion()
    {
        string? info = typeof(AppInfo).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(info))
        {
            int plus = info.IndexOf('+');
            return plus > 0 ? info[..plus] : info;
        }
        return typeof(AppInfo).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
    }
}
