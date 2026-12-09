namespace CretFlow.Connectors.Microsoft365;

// The delegated permissions CretFlow asks Microsoft for, in the form the authorization request sends them. Microsoft
// answers Graph permissions with or without their resource address, in any case.
public static class Microsoft365Scopes
{
    public const string GraphPrefix = "https://graph.microsoft.com/";
    public const string OfflineAccess = "offline_access";
    public const string OpenId = "openid";
    public const string Profile = "profile";
    public const string CalendarsReadBasic = GraphPrefix + "Calendars.ReadBasic";
    public const string CalendarsRead = GraphPrefix + "Calendars.Read";

    // "Calendars.ReadBasic" for "https://graph.microsoft.com/Calendars.ReadBasic"; any other scope as it is.
    public static string ShortName(string scope) =>
        scope.StartsWith(GraphPrefix, StringComparison.OrdinalIgnoreCase) ? scope[GraphPrefix.Length..] : scope;

    public static bool AreSame(string left, string right) =>
        string.Equals(ShortName(left), ShortName(right), StringComparison.OrdinalIgnoreCase);

    public static bool IsCalendarScope(string scope) => AreSame(scope, CalendarsReadBasic) || AreSame(scope, CalendarsRead);
}
