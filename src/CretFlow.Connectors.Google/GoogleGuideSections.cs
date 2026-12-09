namespace CretFlow.Connectors.Google;

// The sections of the Google setup guide that the error catalogue points to, by their anchor. The guide (S-018) must
// provide each of them.
public static class GoogleGuideSections
{
    public const string Project = "project";
    public const string ConsentScreen = "consent-screen";
    public const string Client = "client";
    public const string RedirectUri = "redirect-uri";
    public const string CalendarAccess = "calendar-access";
    public const string Troubleshooting = "troubleshooting";

    public static IReadOnlyList<string> All { get; } = [Project, ConsentScreen, Client, RedirectUri, CalendarAccess, Troubleshooting];
}
