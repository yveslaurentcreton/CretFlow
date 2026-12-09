using System.Globalization;
using System.Resources;

namespace CretFlow.Connectors.Microsoft365;

// The texts the owner reads about a Microsoft 365 registration, in Microsoft365Texts.resx.
internal static class Microsoft365Texts
{
    private static readonly ResourceManager Resources = new(typeof(Microsoft365Texts).FullName!, typeof(Microsoft365Texts).Assembly);

    // A missing text is a bug of this project; the connector's tests read every one.
    public static string Get(string name) => Resources.GetString(name, CultureInfo.CurrentUICulture) ?? throw new InvalidOperationException($"The text {name} is missing.");
}
