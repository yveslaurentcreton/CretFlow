using CretFlow.Connectors.Authorization;

namespace CretFlow.Connectors.Google;

// The scopes CretFlow asks Google for, in the form the authorization request sends them. Google answers the email
// scope as its full address, userinfo.email.
public static class GoogleScopes
{
    public const string Prefix = "https://www.googleapis.com/auth/";
    public const string CalendarAppCreated = Prefix + "calendar.app.created";
    public const string CalendarEventsOwned = Prefix + "calendar.events.owned";
    public const string CalendarListReadOnly = Prefix + "calendar.calendarlist.readonly";
    public const string OpenId = "openid";
    public const string Email = "email";
    public const string UserInfoEmail = Prefix + "userinfo.email";

    // The calendar scopes of a calendar access, in the order the authorization request sends them.
    public static IReadOnlyList<string> CalendarScopes(CalendarAccess calendarAccess) => calendarAccess switch
    {
        CalendarAccess.Created => [CalendarAppCreated],
        CalendarAccess.Owned => [CalendarEventsOwned, CalendarListReadOnly],
        _ => throw new System.Diagnostics.UnreachableException(),
    };

    // "calendar.app.created" for "https://www.googleapis.com/auth/calendar.app.created"; any other scope as it is.
    public static string ShortName(string scope) => scope.StartsWith(Prefix, StringComparison.Ordinal) ? scope[Prefix.Length..] : scope;

    public static bool IsCalendarScope(string scope) => scope is CalendarAppCreated or CalendarEventsOwned or CalendarListReadOnly;
}
