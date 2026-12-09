using System.Globalization;
using System.Resources;

namespace CretFlow.Connectors.Google;

// The texts the owner reads about a Google OAuth client, in GoogleTexts.resx.
internal static class GoogleTexts
{
    private static readonly ResourceManager Resources = new(typeof(GoogleTexts).FullName!, typeof(GoogleTexts).Assembly);

    // A missing text is a bug of this project; the connector's tests read every one.
    public static string Get(string name) => Resources.GetString(name, CultureInfo.CurrentUICulture) ?? throw new InvalidOperationException($"The text {name} is missing.");

    public static string Format(string name, params object[] arguments) => string.Format(CultureInfo.CurrentCulture, Get(name), arguments);
}
