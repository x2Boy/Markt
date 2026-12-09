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
    /// Markt's own Trakt app, so a new user only presses Connect (no Trakt app of their own to create). A Client ID is public by design;
    /// Trakt issues no secret for it. Today this is the DEVELOPMENT app (the author plus up to 16 invited people); replace it with the
    /// PRODUCTION Client ID once Trakt has approved "Production access", before a public release.
    /// </summary>
    public const string DefaultClientId = "SfJQMmScUexXh-nng_gwyZ7DKdHXMEc2VbMuOuhwpmI";

    /// <summary>The Client ID Markt connects with: the one the person typed (advanced), otherwise Markt's own.</summary>
    public static string EffectiveClientId(string? typed) => typed is { Length: >= 32 } ? typed.Trim() : DefaultClientId;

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
