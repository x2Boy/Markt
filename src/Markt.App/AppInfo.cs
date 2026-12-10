using System.Reflection;

namespace Markt.App;

internal static class AppInfo
{
    /// <summary>
    /// The project's page. Set it when the project is published (for example "https://github.com/your-name/Markt");
    /// while it is empty the About page keeps the button switched off.
    /// </summary>
    public const string RepositoryUrl = "https://github.com/x2Boy/Markt";
    public const string TraktProfileUrl = "https://app.trakt.tv/profile/antinous";

    /// <summary>
    /// Markt's own Trakt app (PRODUCTION access, granted by Trakt on 2026-12-11), so a new user only presses Connect and no Trakt app of their
    /// own is needed. A Client ID is public by design; Trakt issues no secret for it (device-code sign-in).
    /// </summary>
    public const string DefaultClientId = "JWZ9HdqWdAOxeSDtzGcJqpWYsC8wsmQLprZ6PLLZlzg";

    /// <summary>
    /// Client IDs of the earlier DEVELOPMENT apps (the author plus invited testers only). If one of them was saved in the settings, it is
    /// ignored and Markt's own Client ID is used instead; the person only has to press Connect once more.
    /// </summary>
    private static readonly string[] RetiredClientIds =
    {
        "ohMboJmPL8G4EeqSomFCtX6iW0KJxX3QMQRZ1BogQCY",
        "SfJQMmScUexXh-nng_gwyZ7DKdHXMEc2VbMuOuhwpmI",
    };

    /// <summary>True when the saved Client ID is the one of Markt itself, or an old test app that is no longer used.</summary>
    public static bool IsBuiltIn(string? id) =>
        string.IsNullOrWhiteSpace(id) || id.Trim() == DefaultClientId || RetiredClientIds.Contains(id.Trim());

    /// <summary>The Client ID Markt connects with: the one the person typed (advanced), otherwise Markt's own.</summary>
    public static string EffectiveClientId(string? typed) => typed is { Length: >= 32 } && !IsBuiltIn(typed) ? typed.Trim() : DefaultClientId;

    /// <summary>The version from Directory.Build.props (for example "0.11.0").</summary>
    public static string Version
    {
        get
        {
            var text = typeof(AppInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0";
            var plus = text.IndexOf('+');                       // drop a build suffix such as "+abc123"
            return plus >= 0 ? text[..plus] : text;
        }
    }
}
